// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Only the disposable desktop fixture and the launcher's packaged texture.
    private static async Task CheckAccountLayout(Window window, Workbench vm)
    {
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var caption = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "WindowTools");
        var options = vm.Data.For(vm.Selected!);
        var original = (options.LoginMethod, options.Profile, options.LoginServer, vm.Data.ProfileName, vm.Data.Profiles);
        var size = (window.Width, window.Height, vm.Expanded);
        var first = new Profile("FixtureOne");
        var second = new Profile("FixtureTwo");
        var store = new SkinLibraryStore(Path.Combine(DesktopPaths.Data, "skins"), _ => { });
        var wardrobe = new PlayerWardrobe(vm.Data, store);
        IEnumerable<T> Visible<T>() where T : Control =>
            host.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
        T Part<T>(string id) where T : Control => Visible<T>().Single(c =>
            AutomationProperties.GetAutomationId(c) == id && c.IsEffectivelyEnabled);
        Button Named(string name) => Visible<Button>().Single(b => AutomationProperties.GetName(b) == name);
        Rect Box(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
        void Inside(Control inner, Control owner)
        {
            var a = Box(inner);
            var b = Box(owner);
            Check(a.Width > 0 && a.Height > 0 && a.Left >= b.Left - 1 && a.Right <= b.Right + 1 &&
                a.Top >= b.Top - 1 && a.Bottom <= b.Bottom + 1, $"{vm.Page}: {inner} {a} outside {b}");
        }
        async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        async Task Click(Button button)
        {
            Check(button.IsEffectivelyEnabled, "account action disabled " + AutomationProperties.GetName(button));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout();
        }
        async Task Resize(int width, int height, bool expanded)
        {
            vm.Expanded = expanded;
            var requested = SetTestViewport(window, width, height);
            await Layout();
            Check(Math.Abs(window.Bounds.Width - requested.Width) <= 1.5 &&
                Math.Abs(window.Bounds.Height - requested.Height) <= 1.5, "account viewport " + requested);
        }
        void CheckDeck(string label)
        {
            var copy = Part<Button>("Account.CopyUuid");
            var edit = Part<Button>("Account.EditUuid");
            var face = copy.GetVisualAncestors().OfType<Border>().First(b => b.ClipToBounds && b.Height >= 200);
            var glass = face.GetVisualDescendants().OfType<GlassPanel>().Single(c =>
                AutomationProperties.GetAutomationId(c) == "Account.CardFrost");
            var title = Part<GlassPanel>("Account.TitleFrost");
            Check(!glass.IsHitTestVisible && glass.Bounds.Width >= face.Bounds.Width - 3 &&
                glass.Bounds.Height >= face.Bounds.Height - 3 && glass.CornerRadius.TopLeft == 18 && glass.Edge &&
                face.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 }, $"account card lost backdrop or target: {label}, {glass.Bounds} in {face.Bounds}, {face.Background}");
            Check(title.Backdrop == GlassBackdrop.Heading && title.Child == null && !title.IsHitTestVisible &&
                (vm.Data.VisualMode == 2 || title.Effect is Avalonia.Media.BlurEffect), "account title should only feather its backdrop");
            Inside(copy, face);
            Inside(edit, face);
            Check(Box(copy).Right <= Box(edit).Left && Box(Named("上一个")).Right <= Box(face).Left + 1 &&
                Box(face).Right <= Box(Named("下一个")).Left + 1, "account card, arrows or UUID commands overlap");
            Inside(Part<Button>("Account.Provider.Offline"), host);
            CheckWindowLabels(window);
            Snapshot(window, "windows-accounts-" + label);
        }
        void CheckGalleryLayout(string label)
        {
            var tools = Part<StackPanel>("Skin.Tools");
            var preview = Part<Control>("Skin.Preview");
            Inside(tools, host);
            Inside(preview, host);
            Check(preview.Bounds.Height >= 96, "skin preview collapsed in short window");
            Check(!Box(tools).Intersects(Box(caption)), "skin tools under caption");
            foreach (var tab in new[] { "Skin.Tab.Skin", "Skin.Tab.Cape" })
            {
                var pill = Part<Button>(tab);
                Inside(pill, host);
                Check(!Box(pill).Intersects(Box(tools)) && !Box(pill).Intersects(Box(caption)), "skin tab overlap");
            }
            foreach (var action in tools.Children.OfType<Button>()) Inside(action, tools);
            Inside(Part<Button>("Skin.Role"), host);
            Snapshot(window, "windows-skins-" + label);
        }
        try
        {
            vm.Data.Profiles = [first, second, .. Enumerable.Range(3, 9).Select(i => new Profile("Fixture" + i))];
            vm.Data.ProfileName = first.Name;
            options.LoginMethod = LoginMethod.Follow;
            options.Profile = options.LoginServer = null;
            using var input = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/Steve.png"));
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            var a = store.ImportTexture("Explorer", bytes.ToArray());
            var b = store.ImportTexture("Navigator", bytes.ToArray(), model: SkinModel.Slim);
            wardrobe.Apply(first.Name, SkinTextureKind.Skin, a.Id);
            wardrobe.Apply(second.Name, SkinTextureKind.Skin, b.Id);
            vm.ApplyGamePreferences();
            vm.Redraw();
            await Layout();
            Part<RadioButton>("Instance.Login.Legacy").IsChecked = true;
            await Click(Part<Button>("Instance.Login.Confirm"));
            Check(vm.Page == Route.Accounts, "open instance role selector");
            await Click(Named("下一个"));
            await Click(Part<Button>("Account.Use"));
            Check(vm.Page == Route.GameAccount && options.Profile == second.Name && vm.Player == second.Name &&
                vm.Data.ProfileName == first.Name, "role picker lost instance or changed the default");
            Part<RadioButton>("Instance.Login.Default").IsChecked = true;
            await Click(Part<Button>("Instance.Login.Confirm"));
            Check(vm.Player == first.Name && options.LoginMethod == LoginMethod.Follow, "return to default role");
            vm.Go(Route.Accounts);
            await Resize(1360, 840, false);
            CheckDeck("wide");
            await Resize(760, 540, true);
            CheckDeck("compact");
            await Click(Part<Button>("Account.EditUuid"));
            Check(host.ConsumeBack(true) && vm.Page == Route.Accounts, "escape should dismiss UUID editing first");
            await Layout();
            await Click(Named("皮肤库"));
            await Until(() => Visible<Button>().Any(c => AutomationProperties.GetAutomationId(c) == "Skin.Role") &&
                Visible<Control>().Count(c => c.GetType().Name == "SkinView") >= 3, "render local skin thumbnails");
            await Layout();
            Check(Part<TextBlock>("Skin.Name").Text == a.Name, "initial worn skin");
            CheckGalleryLayout("compact");
            var menu = Part<Button>("Skin.Role").ContextMenu!;
            menu.Items.OfType<MenuItem>().ElementAt(1).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => Part<TextBlock>("Skin.Name").Text == b.Name, "follow the second role's own skin");
            await Resize(980, 620, false);
            CheckGalleryLayout("980");
            await Resize(1360, 840, false);
            CheckGalleryLayout("wide");
            await Click(Part<Button>("Skin.Tab.Cape"));
            await Until(() => Part<TextBlock>("Skin.Name").Text == PCLCS.LauncherText.Get("还没有披风"), "empty cape tab");
            Check(host.ConsumeBack(true) && vm.Page == Route.Accounts && vm.Player == first.Name,
                "previewing another role must not switch the launch identity");
            await Layout();
            await Click(Part<Button>("Account.Provider.Site"));
            await Resize(760, 540, true);
            var provider = Part<Button>("Account.Provider.Site");
            Inside(provider, provider.GetVisualAncestors().OfType<ScrollViewer>().First());
            await Click(Part<Button>("Account.AddServer"));
            Check(!Visible<Button>().Any(button => AutomationProperties.GetName(button) == "皮肤库"),
                "an unsigned server form must not expose another role's wardrobe");
            Snapshot(window, "windows-accounts-server-compact");
            Check(host.ConsumeBack(true) && vm.Page == Route.Accounts, "escape should close the blank server form");
            await Layout();
            Inside(Part<Button>("Account.AddServer"), host);
            vm.Back();
            Check(vm.Page == Route.GameAccount, "account navigation should return to instance login");
            Console.WriteLine("PASS offline instance picker, deck, UUID, role skin, cape, caption and minimum expanded window");
        }
        finally
        {
            (options.LoginMethod, options.Profile, options.LoginServer, vm.Data.ProfileName, vm.Data.Profiles) = original;
            (window.Width, window.Height, vm.Expanded) = size;
            vm.ApplyGamePreferences();
            vm.Go(Route.GameAccount);
            vm.Redraw();
            vm.Save();
            await Layout();
        }
    }
}
