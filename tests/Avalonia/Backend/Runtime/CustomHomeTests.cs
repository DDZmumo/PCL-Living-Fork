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

    [Fact]
    public void RepositoryExampleRetainsAllCardsAndDropsUnsafeCommandsAndPrivateUris()
    {
        using var stream = typeof(CustomHomeTests).Assembly.GetManifestResourceStream("PCLLF.Tests.Custom.xaml")!;
        using var reader = new StreamReader(stream);
        var page = CustomHomeDocument.Parse(reader.ReadToEnd());
        Assert.Equal(14, page.Items.Count);
        Assert.All(page.Items, item => Assert.Equal("MyCard", item.Kind));
        static IEnumerable<HomeItem> Flatten(HomeItem item) =>
            item.Children.SelectMany(Flatten).Prepend(item);
        var all = page.Items.SelectMany(Flatten).ToArray();
        Assert.DoesNotContain(all, item => item.Get("EventType") is "启动游戏" or "打开文件" or "下载文件");
        Assert.Contains(all, item => item.Get("EventType") == "打开帮助");
        Assert.All(all.Where(item => item.Get("Source").Length > 0),
            item => Assert.StartsWith("pack://application:,,,/images/Blocks/", item.Get("Source")));
        Assert.NotEmpty(page.Notices);
    }

    [Fact]
    public void OldSpellingAndLauncherMarkupNamesMapToNeutralControls()
    {
        var page = CustomHomeDocument.Parse("""
            <local:MyCard IsSwaped="True" CanSwap="True">
              <local:LauncherMarkupNotice Text="历史提示"/>
              <local:MyCheckBox Checked="True" Text="开启"/>
              <local:MySlider MinValue="1" MaxValue="5" Value="2"/>
              <local:MyComboBox><local:MyComboBoxItem IsSelected="True">预设</local:MyComboBoxItem></local:MyComboBox>
              <local:MyTextBox x:Name="field" Text="示例" EventType="打开文件" EventData="file:///tmp/ignored"/>
              <TextBlock><Run Text="一"/><LineBreak/><Bold>二</Bold></TextBlock>
              <Image Source="pack://application:,,,/images/Blocks/grASS.png"/>
              <local:LauncherMarkupImage Source="pack://application:,,,/images/Blocks/DoesNotExist.png"/>
            </local:MyCard>
            """);
        var card = Assert.Single(page.Items);
        Assert.True(card.Flag("IsSwapped"));
        Assert.Equal("MyHint", card.Children[0].Kind);
        Assert.True(card.Children[1].Flag("IsChecked"));
        Assert.Equal("5", card.Children[2].Get("Maximum"));
        Assert.True(Assert.Single(card.Children[3].Children).Flag("IsSelected"));
        Assert.Empty(card.Children[4].Get("EventType"));
        Assert.Equal("一\n二", card.Children[5].Get("Text"));
        Assert.EndsWith("/Grass.png", card.Children[6].Get("Source"));
        Assert.Empty(card.Children[7].Get("Source"));
        Assert.Contains(page.Notices, message => message.Contains("第 9 行"));
    }

    [Fact]
    public void DiagnosticsIdentifyAttributeLinesWithoutEchoingValues()
    {
        var page = CustomHomeDocument.Parse("""
            <local:MyImage
                Source="private-path"/>
            <local:MyButton
                EventType="打开文件" EventData="private-path" Text="Example"/>
            <TextBlock Text="Still visible"/>
            """);
        Assert.Equal(3, page.Items.Count);
        Assert.Contains(page.Notices, n => n.Contains("第 2 行") && n.Contains("MyImage.Source"));
        Assert.Contains(page.Notices, n => n.Contains("第 4 行") && n.Contains("MyButton.EventType"));
        Assert.DoesNotContain(page.Notices, n => n.Contains("private-path"));
        var error = Assert.Throws<InvalidDataException>(() =>
            CustomHomeDocument.Parse("<TextBlock\n Click='private-path'/>"));
        Assert.Contains("第 2 行", error.Message);
        Assert.Contains("TextBlock", error.Message);
        Assert.Contains("Click", error.Message);
        Assert.DoesNotContain("private-path", error.Message);
        var deep = string.Concat(Enumerable.Repeat("<StackPanel>\n", 25)) + string.Concat(Enumerable.Repeat("</StackPanel>", 25));
        Assert.Contains("第 25 行", Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Parse(deep)).Message);
    }

    [Theory]
    [InlineData("<local:MyCard>\n<local:MyTextBox Text='{Binding User}'/></local:MyCard>")]
    [InlineData("<TextBlock>\n<Run Text='{x:Static Session.Password}'/></TextBlock>")]
    [InlineData("<StackPanel>\n<local:MyCheckBox Checked='True' IsChecked='False'/></StackPanel>")]
    [InlineData("<StackPanel>\n<local:MyRadioBox Click='Invoke'/></StackPanel>")]
    [InlineData("<StackPanel>\n<ExtensionObject/></StackPanel>")]
    public void AliasConversionKeepsErrorLocationAndFileUnchanged(string xml)
    {
        var dir = Directory.CreateTempSubdirectory("ava-home-");
        try
        {
            string file = Path.Combine(dir.FullName, "主页.xaml");
            File.WriteAllText(file, xml);
            var error = Assert.Throws<InvalidDataException>(() => CustomHomeDocument.Load(new(HomeSource.Local, file)));
            Assert.Contains("第 2 行", error.Message);
            Assert.Equal(xml, File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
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
