// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckCustomHome(Window window, Workbench vm)
    {
        var original = vm.Data.Home;
        var dark = vm.Dark;
        var motion = vm.Data.Motion;
        var file = Path.Combine(vm.Root, $"Custom-{Guid.NewGuid():N}.xaml");
        var outlet = window.FindControl<ContentControl>("HomeContent")!;
        Check(outlet.Content == null && original.Source == HomeSource.Blank, "home is blank by default");
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static Button? FindButton(Control root, string name) => root.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Content as string == PCLCS.LauncherText.Get(name));
        try
        {
            vm.Data.Motion = false;
            File.WriteAllText(file, """
                <local:MyCard Title="我的世界">
                  <TextBlock Text="Hello, Minecraft!" FontSize="18"/>
                  <local:MyImage Source="pack://application:,,,/images/Blocks/Grass.png"/>
                  <local:MyImage Source="pack://application:,,,/images/Blocks/Absent.png"/>
                  <DockPanel>
                    <local:MyCheckBox Text="旧版选项" Checked="True" DockPanel.Dock="Left"/>
                    <local:MyComboBox><local:MyComboBoxItem IsSelected="True">一</local:MyComboBoxItem></local:MyComboBox>
                  </DockPanel>
                  <UniformGrid Columns="2">
                    <local:MyTextBox Text="只在页面内"/>
                    <local:MySlider MinValue="5" Value="7" MaxValue="15"/>
                  </UniformGrid>
                  <local:MyButton Text="刷新本地内容" EventType="刷新主页"/>
                  <local:MyButton Text="禁止执行" EventType="打开文件" EventData="ignored"/>
                </local:MyCard>
                """);
            // Simulate a previously picked file without opening an OS file chooser in CI.
            vm.Data.Home = new(HomeSource.Blank, file);
            var pages = window.GetVisualDescendants().OfType<WorkspaceHost>().Single().Pages;
            void OpenSettings(bool focus = false)
            {
                vm.Go(Route.Appearance);
                window.UpdateLayout();
                if (focus)
                    Check(pages.Surface.Body.GetVisualDescendants().OfType<ComboBox>().First().Focus(),
                        "keyboard navigation into appearance");
                else pages.Surface.Viewer.ScrollToEnd();
            }
            OpenSettings();
            ComboBox? Picker() => window.GetVisualDescendants().OfType<ComboBox>()
                .FirstOrDefault(box => AutomationProperties.GetName(box) == "主页内容");
            await Until(() => Picker() != null, "appearance home picker");
            var picker = Picker()!;
            var apply = FindButton(window, "应用主页")!;
            picker.SelectedIndex = 1;
            await Until(() => apply.IsEnabled, "preset preview");
            Check(outlet.Content == null && vm.Data.Home.Source == HomeSource.Blank, "preview does not apply changes");
            Click(apply);
            Check(vm.Data.Home.Source == HomeSource.Tips && outlet.Content is ScrollViewer, "apply offline preset");
            picker.SelectedIndex = 2;
            await Until(() => apply.IsEnabled && FindButton(window, "刷新本地内容") is { IsEnabled: false }, "inert local preview");
            Click(apply);
            vm.Home();
            await Until(() => FindButton(outlet, "刷新本地内容") is { IsEffectivelyEnabled: true }, "open local home");
            Check(FindButton(outlet, "禁止执行") is { IsEnabled: false }, "unsupported action unavailable");
            Check(outlet.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null), "embedded block icon");
            var controls = outlet.GetVisualDescendants().ToList();
            Check(controls.OfType<CheckBox>().Any(b => b.IsChecked == true && b.Content as string == "旧版选项") &&
                controls.OfType<ComboBox>().Any(b => b.SelectedItem as string == "一") &&
                controls.OfType<Slider>().Any(s => s.Minimum == 5 && s.Value == 7 && s.Maximum == 15) &&
                controls.OfType<TextBox>().Any(t => t.Text == "只在页面内" && !t.IsReadOnly), "legacy home controls");
            window.UpdateLayout();
            Snapshot(window, "windows-home-content");
            Check(controls.OfType<TextBlock>().Any(t => t.Text?.Contains("MyImage.Source") == true) &&
                controls.OfType<TextBlock>().Any(t => t.Text == PCLCS.LauncherText.Get("图片不可用")),
                "missing image has a placeholder and source location");
            for (int i = 0; i < 2; ++i)
            {
                vm.ThemeCommand.Execute(null);
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,
                    Avalonia.Threading.DispatcherPriority.Background);
                Snapshot(window, vm.Dark ? "windows-home-missing-dark" : "windows-home-missing-light");
            }
            File.WriteAllText(file, "<Button Click='Unsupported'/>");
            Click(FindButton(outlet, "刷新本地内容")!);
            await Until(() => FindButton(outlet, "重试") != null, "rejected untrusted markup");
            File.WriteAllText(file, "<TextBlock Text='recovered'/>");
            Click(FindButton(outlet, "重试")!);
            await Until(() => outlet.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "recovered"), "reload corrected home");
            OpenSettings(focus: true);
            await Until(() => Picker() != null, "restore appearance picker");
            Picker()!.SelectedIndex = 0;
            Click(FindButton(window, "应用主页")!);
            Check(outlet.Content == null && vm.Data.Home.Source == HomeSource.Blank, "return to blank home");
            Console.WriteLine("PASS offline and local home, inert preview, blocked action, retry and blank mode");
        }
        finally
        {
            vm.Home();
            if (vm.Dark != dark) vm.ThemeCommand.Execute(null);
            vm.Data.Home = original;
            vm.Data.Motion = motion;
            vm.Save();
            File.Delete(file);
        }
    }
}
