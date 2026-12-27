// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PCL;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

internal static partial class GlassWindowIntegrationChecks
{
    private static void CheckNeuroAccounts(FormMain window, GlassLauncherView view, Action<double, double> setSize,
        Action<string> capture, Action<string> log)
    {
        Native.Check(window.GlassPreviewState != null && !view.IsAccountWorkspaceOpen &&
            Environment.GetEnvironmentVariable("PCLLF_NEURO_PREVIEW") == "2", "Account samples require the isolated preview.");
        var sideHost = Part<ContentControl>(view, "AccountSideHost");
        var sceneHost = Part<ContentControl>(view, "AccountSceneHost");
        var previousSide = sideHost.Content as FrameworkElement;
        var previousScene = sceneHost.Content as FrameworkElement;
        var root = Directory.CreateTempSubdirectory("pcl-neuro-accounts-");
        try {
            // Never call Open/Refresh on the account workspace: those read the
            // signed-in provider. Seed its real controls with packaged skins.
            var store = new SkinLibraryStore(root.FullName, _ => { });
            var service = new SkinLibraryApplicationService(store);
            var steve = Import("Steve", SkinModel.Classic);
            var alex = Import("Alex", SkinModel.Slim);
            SkinLibraryEntry Import(string name, SkinModel model) {
                var uri = new Uri($"pack://application:,,,/LivingPCL;component/Images/Skins/{name}.png");
                using var source = System.Windows.Application.GetResourceStream(uri)!.Stream;
                using var bytes = new MemoryStream();
                source.CopyTo(bytes);
                return store.ImportTexture(name, bytes.ToArray(), model: model);
            }

            using var workspace = new GlassAccountWorkspace(view);
            var avatar = service.LoadPreview(steve.Id).Avatar!;
            var head = Native.Get(workspace, "_sideAvatar")!;
            Native.Call(head.GetType(), "Show", head, avatar);
            ((TextBlock)Native.Get(workspace, "_sideName")!).Text = "Steve";
            ((TextBlock)Native.Get(workspace, "_sideMethod")!).Text = "离线账号";
            var methods = (Panel)Native.Get(workspace, "_types")!;
            foreach (string label in new[] { "正版", "离线", "外置登录" }) {
                var choice = GlassAccountWorkspace.Pill(label, label == "离线"
                    ? GlassAccountWorkspace.PillKind.Primary : GlassAccountWorkspace.PillKind.Plain, () => { });
                choice.Margin = new Thickness(0, 0, 6, 0);
                methods.Children.Add(choice);
            }
            foreach (string key in new[] { "_skin", "_exit", "_edit" })
                ((Button)Native.Get(workspace, key)!).Visibility = key == "_edit" ? Visibility.Collapsed : Visibility.Hidden;
            var cards = (List<FrameworkElement>)Native.Get(workspace, "_cards")!;
            var deck = (Panel)Native.Get(workspace, "_deck")!;
            var dots = (Panel)Native.Get(workspace, "_dots")!;
            foreach (var entry in new[] { alex, steve }) {
                BitmapSource? portrait = service.LoadPreview(entry.Id).Avatar;
                Func<Task<BitmapSource?>> read = () => Task.FromResult(portrait);
                Action idle = () => { };
                // A synthetic cached empty picture keeps the real corner button
                // visible without consulting the account picture directory.
                var pictures = (Dictionary<string, ImageSource?>)Native.Field(typeof(AccountCardPictures), "Cache").GetValue(null)!;
                string pictureKey = root.Name + ":" + entry.Name;
                pictures.Add(pictureKey, null);
                try {
                    cards.Add((FrameworkElement)Native.Call(typeof(GlassAccountWorkspace), "AccountCard", workspace,
                        entry.Name, entry.Name, "离线账号", entry == steve, portrait, idle, idle, false, read, true,
                        pictureKey, AccountCardPictures.OfflineUuid(entry.Name))!);
                } finally { pictures.Remove(pictureKey); }
            }
            cards.Add((FrameworkElement)Native.Call(typeof(GlassAccountWorkspace), "AddOfflineCard", workspace)!);
            foreach (var card in cards) {
                deck.Children.Add(card);
                var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new Thickness(3, 0, 3, 0) };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "GlassTextBrush");
                dots.Children.Add(dot);
            }
            Native.Call(typeof(GlassAccountWorkspace), "SetFront", workspace, 1);
            view.SetAccountWorkspace(workspace.Side, workspace.Scene);
            view.SetAccountWorkspaceOpen(true);
            Refresh(window);
            workspace.RefreshPalette();
            VisualAssetChecks.Observe(1000);
            CheckDeck("neuro-accounts");
            setSize(980, 620);
            VisualAssetChecks.Observe(550);
            CheckDeck("neuro-accounts-small");

            void CheckDeck(string name)
            {
                window.UpdateLayout();
                capture(name);
                Native.Check(view.IsAccountWorkspaceOpen && sideHost.IsVisible && sceneHost.IsVisible &&
                    cards[1] is GlassSurface { IsVisible: true, Opacity: > .98, IsTransparencyActive: true } &&
                    Descendants<TextBlock>(cards[1]).Any(text => text.Text == "Steve" && text.IsVisible) &&
                    Descendants<Image>(workspace.Side).Any(image => image.IsVisible && ReferenceEquals(image.Source, avatar)),
                    "Account preview lost its active Steve card, glass or avatar.");
                log($"PASS {name}: sidebar={sideHost.RenderSize}, deck={deck.RenderSize}, active card={cards[1].RenderSize}.");
            }

            // Use the production gallery and 3D viewer with a private store;
            // bypass account discovery and never trigger Apply or sign-in.
            using var skins = new GlassSkinLibrary(() => !ModTheme.IsDarkTheme, () => { }, library: service);
            Native.Set(skins, "_account", new SkinLibraryAccount(new SkinLibraryTarget(AccountProvider.Offline, "Steve", "", ""),
                avatar, false, new OfflineSkinAppearance(steve.Id), null));
            view.SetAccountWorkspace(skins.Side, skins.Scene);
            Native.Call(typeof(GlassSkinLibrary), "Reload", skins, false);
            var grid = (Panel)Native.Get(skins, "_grid")!;
            var viewer = (FrameworkElement)Native.Get(skins, "_viewer")!;
            VisualAssetChecks.Pump(() => Descendants<Image>(grid).Count(image => image.IsVisible && image.Source != null) >= 2 &&
                viewer.IsVisible && ((ModelVisual3D)Native.Get(viewer, "_visual")!).Content != null,
                "two local skins and a textured 3D model");
            VisualAssetChecks.Observe(400);
            capture("neuro-skins-small");
            setSize(1152, 720);
            VisualAssetChecks.Observe(550);
            capture("neuro-skins");
            Native.Check(viewer.ActualHeight > 0 && grid.Children.Count == 2, "Skin library is not rendering the local fixture.");
            log($"PASS offline skin library: viewer={viewer.RenderSize}, entries={grid.Children.Count}.");
        } finally {
            view.SetAccountWorkspaceOpen(false, immediate: true);
            view.SetAccountWorkspace(previousSide!, previousScene!);
            setSize(1152, 720);
            Refresh(window);
            root.Delete(recursive: true);
        }
        VisualAssetChecks.Observe(450);
    }
}
