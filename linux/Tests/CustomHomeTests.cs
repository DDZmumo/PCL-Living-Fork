// SPDX-License-Identifier: MPL-2.0
using System.Xml;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class CustomHomeTests
{
    [Fact]
    public void PreviewWorkspaceDoesNotAdoptANearbyCustomFile()
    {
        var root = Directory.CreateTempSubdirectory("pcllf-home-");
        try
        {
            string file = Path.Combine(root.FullName, "Custom.xaml");
            File.WriteAllText(file, "<TextBlock Text='第一次'/>");
            string workspace = Path.Combine(root.FullName, "workspace.json");
            File.WriteAllText(workspace, """{"WindowTitle":"保留"}""");
            var data = WorkspaceData.Load(workspace);
            Assert.Null(CustomHomeDocument.Load(data.Home));
            var local = new HomeSettings(HomeSource.Local, file);
            Assert.Equal("第一次", Assert.Single(CustomHomeDocument.Load(local)!.Items).Get("Text"));
            Assert.Equal(HomeSource.Blank, data.Home.Source);
            data.Home = local;
            data.Save();
            var next = WorkspaceData.Load(workspace);
            Assert.Equal(local, next.Home);
            Assert.Equal("保留", next.WindowTitle);
            File.WriteAllText(file, "<TextBlock>第二次</TextBlock>");
            Assert.Equal("第二次", Assert.Single(CustomHomeDocument.Load(next.Home)!.Items).Get("Text"));
            File.Delete(file);
            Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Load(next.Home));
            Assert.Null(CustomHomeDocument.Load(local with { Source = HomeSource.Blank }));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void PresetIsOfflineAndRefreshesWithoutReadingTheFile()
    {
        var page = CustomHomeDocument.Load(new(HomeSource.Tips, "absent.xaml"))!;
        Assert.Empty(page.Notices);
        var card = Assert.Single(page.Items);
        Assert.Equal("你知道吗？", card.Get("Title"));
        Assert.DoesNotContain("{hint}", card.Children[0].Get("Text"));
        Assert.Equal("刷新主页", card.Children[1].Children.Last().Get("EventType"));
    }

    [Fact]
    public void ReadsWpfFragmentsAsDataWithInertFallbacks()
    {
        var page = CustomHomeDocument.Parse("""
            <local:MyCard Title="测试 &amp; 栅格" CanSwap="True" IsSwapped="{variable:Open:False}">
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="1.6*" MinWidth="200"/>
                  <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <TextBlock FontSize="13.5" Foreground="{DynamicResource ColorBrush2}" Text="第一行&#xA;第二行"/>
                <local:MyImage Source="pack://application:,,,/images/Blocks/Cobblestone.png" Grid.Column="1"/>
              </Grid>
            </local:MyCard>
            <local:MyButton Text="说明" EventType="打开帮助" EventData="个性化/替换标记.json"/>
            <local:MyButton Text="网站" EventType="打开网页" EventData="https://example.org/"/>
            <local:MyImage Source="https://example.org/not-requested.png"/>
            <local:MyButton Text="多事件"><local:CustomEventService.Events>
              <local:CustomEventCollection><local:CustomEvent Type="打开文件" Data="ignored"/></local:CustomEventCollection>
            </local:CustomEventService.Events></local:MyButton>
            """);
        var card = page.Items[0];
        Assert.True(card.Flag("CanSwap"));
        Assert.False(card.Flag("IsSwapped", true));
        Assert.Equal("测试 & 栅格", card.Get("Title"));
        var grid = Assert.Single(card.Children);
        Assert.Equal("1.6*", grid.Children[0].Children[0].Get("Width"));
        Assert.Equal(13.5, grid.Children[1].Number("FontSize", 0));
        Assert.Equal("第一行\n第二行", grid.Children[1].Get("Text"));
        Assert.EndsWith("/CobbleStone.png", grid.Children[2].Get("Source"));
        Assert.Equal("打开帮助", page.Items[1].Get("EventType"));
        Assert.Equal("打开网页", page.Items[2].Get("EventType"));
        Assert.Empty(page.Items[3].Get("Source"));
        Assert.Empty(page.Items[4].Children);
        Assert.NotEmpty(page.Notices);
    }

    [Theory]
    [InlineData("启动游戏", "1.21")]
    [InlineData("打开文件", "notepad")]
    [InlineData("下载文件", "https://example.org/")]
    [InlineData("打开网页", "https://user@example.org/")]
    [InlineData("打开网页", "file:///tmp/test")]
    [InlineData("打开帮助", "../outside.json")]
    public void UnsupportedActionsAreStripped(string action, string data)
    {
        var page = CustomHomeDocument.Parse($"<local:MyButton EventType='{action}' EventData='{data}' Text='测试'/>");
        var button = Assert.Single(page.Items);
        Assert.Empty(button.Get("EventType"));
        Assert.Empty(button.Get("EventData"));
        Assert.NotEmpty(page.Notices);
    }

    [Theory]
    [InlineData("<ObjectDataProvider/>")]
    [InlineData("<local:MyButton Click='Run'/>")]
    [InlineData("<Button Command='{Binding Launch}'/>")]
    [InlineData("<TextBlock Text='{Binding Data}'/>")]
    [InlineData("<TextBlock x:Class='UserControl'/>")]
    [InlineData("<TextBlock xmlns='clr-namespace:Other'/>")]
    [InlineData("<Grid.RowDefinitions/>")]
    [InlineData("<TextBlock Foreground='{DynamicResource PrivateKey}'/>")]
    [InlineData("<?xml-stylesheet href='https://example.org/'?>")]
    public void UnsupportedMarkupFailsBeforeRendering(string xml) =>
        Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Parse(xml));

    [Fact]
    public void BoundedLocalFilesAndXmlOnly()
    {
        foreach (string file in new[] { @"\\example.org\share\Custom.xaml", "https://example.org/Custom.xaml",
            "Custom.xaml", "file:///tmp/Custom.xaml" })
            Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Load(new(HomeSource.Local, file)));
        Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Load(new((HomeSource)2, "https://example.org/")));
        Assert.Throws<XmlException>(() => CustomHomeDocument.Parse("<!DOCTYPE t [ <!ENTITY e SYSTEM 'file:///etc/hostname'> ]><TextBlock>&e;</TextBlock>"));
        Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Parse(new string('x', LauncherContentDownload.MarkupBytes + 1)));
        Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Parse(string.Concat(Enumerable.Repeat("<TextBlock/>", 800))));
        Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Parse(string.Concat(Enumerable.Repeat("<StackPanel>", 32)) +
            string.Concat(Enumerable.Repeat("</StackPanel>", 32))));
        Assert.Throws<OperationCanceledException>(() => CustomHomeDocument.Load(new(HomeSource.Tips), new(true)));
    }
}
