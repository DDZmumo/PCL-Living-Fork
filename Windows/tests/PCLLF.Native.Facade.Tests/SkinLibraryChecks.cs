// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using PCL;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Presentation.Launch;

namespace PCLLF.Native.Facade.Tests;

internal static class SkinLibraryChecks {
    internal static void Run(FixtureEnvironment environment) {
        string root = Path.Combine(environment.Data, "SkinLibrary");
        var store = new SkinLibraryStore(root, png => {
            using var input = new MemoryStream(png);
            _ = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        });
        byte[] skin = Png(64, 64), cape = Png(64, 32);
        var first = store.ImportTexture("Explorer", skin, model: SkinModel.Slim);
        var duplicate = store.ImportTexture("Explorer", Png(64, 64, 30));
        var capeEntry = store.ImportTexture("Cloak", cape, SkinTextureKind.Cape);
        Native.Check(first.Id != duplicate.Id && store.List().Count == 2 && store.List(SkinTextureKind.Cape).Count == 1, "Skin and cape directories/duplicate import.");
        string bad = Path.Combine(environment.Data, "invalid.png");
        File.WriteAllBytes(bad, Png(16, 16));
        Native.Check(store.Import([bad]).Errors.Count == 1, "Invalid skin dimensions were accepted.");
        var preview = (SkinLibraryPreview)Native.Call(typeof(SkinLibraryApplicationService), "Preview", null, store.ReadTexture(first.Id), SkinTextureKind.Skin)!;
        Native.Check(preview.Texture.IsFrozen && preview.Avatar is { IsFrozen: true } && preview.Model == SkinModel.Slim, "WPF preview did not reuse the head renderer and model.");
        CheckThumbnailErrors(store, first);
        CheckOfflineRolePicker(store, first.Id, duplicate.Id);
        CheckHighResolutionCapeSelection(store, first.Id);
        CheckSameNamedSkinAndCapePreservesSlimModel(environment);

        store.SetOfflineTexture("Explorer", SkinTextureKind.Skin, first.Id);
        store.SetOfflineTexture("Explorer", SkinTextureKind.Cape, capeEntry.Id);
        store.SetOfflineTexture("Second", SkinTextureKind.Skin, duplicate.Id);
        var renamed = store.Rename(first.Id, "Explorer renamed");
        store.Rename(duplicate.Id, "explorer (2)");
        var reopened = new SkinLibraryStore(root, _ => { });
        Native.Check(reopened.GetOfflineAppearance("Explorer").SkinId == renamed.Id && reopened.GetOfflineAppearance("Second").SkinId == "explorer (2).png" &&
            reopened.ReadTexture(renamed.Id).Model == SkinModel.Slim, "Rename and restart lost player-specific assignments or model.");
        var appearance = new LocalSkinLaunch("Explorer", Guid.NewGuid(), reopened.ReadOfflineTextures("Explorer")!);
        store.Remove(renamed.Id);
        Native.Check(store.GetOfflineAppearance("Explorer") == new OfflineSkinAppearance(null, capeEntry.Id) && store.GetOfflineAppearance("Second").SkinId is not null,
            "Deleting a skin disturbed unrelated assignments.");
        Task.Run(() => CheckBundleAsync(Path.Combine(environment.Data, "LocalSkinAgent"))).GetAwaiter().GetResult();
        Task.Run(() => CheckWorkerAsync(appearance, skin, cape)).GetAwaiter().GetResult();
        CheckMicrosoftCapeRefresh();
    }

    private static void CheckHighResolutionCapeSelection(SkinLibraryStore store, string skinId) {
        const int width = 1280, height = 640;
        const byte red = 173;
        var entry = store.ImportTexture("High-resolution cape", Png(width, height, red), SkinTextureKind.Cape);
        Type type = Native.Type("PCL.GlassSkinLibrary");
        var service = (SkinLibraryApplicationService)Activator.CreateInstance(typeof(SkinLibraryApplicationService), Native.Flags, null, [store], null)!;
        using var library = (IDisposable)Activator.CreateInstance(type, Native.Flags, null,
            [(Func<bool>)(() => false), (Action)(() => { }), null, service], null)!;
        var skin = service.LoadPreview(skinId);
        var skinPixels = (uint[])Native.Static("PCL.GlassSkinTexture", "Normalise", skin.Texture)!;
        var skinCache = (Dictionary<string, (uint[], BitmapSource, SkinModel)>)Native.Get(library, "_skins")!;
        skinCache[skinId] = (skinPixels, skin.Texture, skin.Model);
        Native.Set(library, "_selectedSkin", skinId);
        Native.Set(library, "_kind", SkinTextureKind.Cape);
        Native.Set(library, "_entries", new[] { entry });
        var capeCache = (Dictionary<string, BitmapSource>)Native.Get(library, "_capes")!;
        // Match the library's background decode, including a PNG decoder owned by a different thread.
        capeCache[entry.Id] = Task.Run(() => service.LoadPreview(entry.Id, SkinTextureKind.Cape).Texture).GetAwaiter().GetResult();

        var settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        var settingsHost = Native.Get(settings, "host")!;
        var readRegistry = (Func<string, string, string?, string?>)Native.Get(settingsHost, "ReadRegistry")!;
        var caches = new[] { "LoginType", "LoginLegacyName" }.Select(key => (System.Collections.IDictionary)Native.Get(Native.Entries[key]!, "ValueCache")!).ToArray();
        var priorValues = caches.Select(cache => cache[""]).ToArray();
        try {
            Native.Set(settingsHost, "ReadRegistry", new Func<string, string, string?, string?>((folder, key, fallback) => key switch {
                LfRegistryStorage.LoginTypeName => ((int)ModLaunch.McLoginType.Legacy).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "LoginLegacyName" => null,
                _ => readRegistry(folder, key, fallback)
            }));
            Native.Call(type, "Select", library, entry);
            Native.Check(Equals(Native.Get(library, "_selectedCape"), entry.Id) && ((TextBlock)Native.Get(library, "_name")!).Text == entry.Name,
                "Selecting a high-resolution cape did not update the library selection and label.");
            BitmapSource selectedTexture = CheckCapeMaterial("with a selected skin");

            Native.Set(library, "_selectedSkin", null);
            Native.Call(type, "Select", library, entry);
            Native.Check(ReferenceEquals(selectedTexture, CheckCapeMaterial("on the default player with no selected or assigned skin")),
                "Refreshing the same HD cape recreated its 3D texture pixel buffer.");

            Native.Set(library, "_kind", SkinTextureKind.Skin);
            Native.Call(type, "RefreshTabs", library);
            var tabs = (StackPanel)Native.Get(library, "_tabs")!;
            tabs.Children.OfType<Button>().Single(button => button.Content is TextBlock { Text: "披风" })
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(((AxisAngleRotation3D)Native.Get(Native.Get(library, "_viewer")!, "_yaw")!).Angle == 156,
                "Switching to capes did not turn the preview to show the back of the player.");
            Console.WriteLine("PASS skin library cape selection: worker-decoded 1280×640 texture, player fallback and rear preview angle.");
        } finally {
            Native.Set(settingsHost, "ReadRegistry", readRegistry);
            for (int index = 0; index < caches.Length; index++) {
                if (priorValues[index] is { } value) caches[index][""] = value;
                else caches[index].Remove("");
            }
        }

        BitmapSource CheckCapeMaterial(string scenario) {
            object viewer = Native.Get(library, "_viewer")!;
            var visual = (ModelVisual3D)Native.Get(viewer, "_visual")!;
            var swing = (AxisAngleRotation3D)Native.Get(viewer, "_capeSwing")!;
            var capePart = (visual.Content as Model3DGroup)?.Children.OfType<Model3DGroup>()
                .SingleOrDefault(part => part.Transform is RotateTransform3D rotation && ReferenceEquals(rotation.Rotation, swing));
            var material = capePart?.Children.OfType<GeometryModel3D>().Single().Material as DiffuseMaterial;
            if (material?.Brush is not ImageBrush { ImageSource: BitmapSource bitmap })
                throw new InvalidOperationException("The 3D preview did not show the selected cape " + scenario + ".");
            Native.Check(material.IsFrozen && bitmap.PixelWidth == width && bitmap.PixelHeight == height,
                "The HD cape lost its full-sized frozen material " + scenario + ".");
            var sample = new byte[4];
            new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), sample, 4, 0);
            Native.Check(sample.SequenceEqual(new byte[] { 255, 255, red, 255 }), "The 3D cape material did not retain its source pixels " + scenario + ".");
            return bitmap;
        }
    }

    private static void CheckOfflineRolePicker(SkinLibraryStore store, string first, string second) {
        Type type = Native.Type("PCL.GlassSkinLibrary");
        var service = (SkinLibraryApplicationService)Activator.CreateInstance(typeof(SkinLibraryApplicationService), Native.Flags, null, [store], null)!;
        using var library = (IDisposable)Activator.CreateInstance(type, Native.Flags, null,
            [(Func<bool>)(() => false), (Action)(() => { }), null, service], null)!;
        var side = (FrameworkElement)Native.Property(type, "Side").GetValue(library)!;
        var providerCache = (System.Collections.IDictionary)Native.Get(Native.Entries["LoginType"]!, "ValueCache")!;
        var namesCache = (System.Collections.IDictionary)Native.Get(Native.Entries["LoginLegacyName"]!, "ValueCache")!;
        object? previousProvider = providerCache[""], previousNames = namesCache[""];
        var settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        var settingsHost = Native.Get(settings, "host")!;
        var readRegistry = (Func<string, string, string?, string?>)Native.Get(settingsHost, "ReadRegistry")!;
        var identify = (Func<string>)Native.Get(settingsHost, "Identify")!;
        const string names = "Current¨Explorer¨Second";
        string encryptedNames = PCLCS.LegacySettingsCrypto.Encrypt(names, "PCL" + identify());
        var skins = Native.Field(Native.Type("PCL.LauncherSkinSessions"), "Skins").GetValue(null)!;
        var host = Native.Get(skins, "host")!;
        object? previousLookup = Native.Get(host, "OfflineLibrarySkin");
        try {
            Native.Set(settingsHost, "ReadRegistry", new Func<string, string, string?, string?>((folder, key, fallback) => key switch {
                LfRegistryStorage.LoginTypeName => ((int)ModLaunch.McLoginType.Legacy).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "LoginLegacyName" => encryptedNames,
                _ => readRegistry(folder, key, fallback)
            }));
            Native.Set(host, "OfflineLibrarySkin", (Func<string, string?>)store.FindOfflineSkinFile);
            var input = (LegacySkinRequest)Native.Call(skins.GetType(), "Input", skins, "Legacy")!;
            Native.Check(input.Name == "0" && input.Id == "Current", "An unassigned offline role didn't use its own default skin.");
            Native.Call(type, "Open", library);
            var picker = Buttons(side).Single(button => AutomationProperties.GetName(button) == "选择离线角色");
            Native.Check(picker.Visibility == Visibility.Visible, "The offline role chooser is hidden.");
            void Select(string player) {
                var menu = (ContextMenu)Native.Call(type, "BuildOfflineRoleMenu", library)!;
                menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "角色 " + player))
                    .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            void Apply(string player, string skinId) {
                Select(player);
                Native.Set(library, "_selectedSkin", skinId);
                ((Button)Native.Get(library, "_apply")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Apply("Explorer", first);
            Apply("Second", second);
            Native.Check(store.GetOfflineAppearance("Explorer").SkinId == first && store.GetOfflineAppearance("Second").SkinId == second &&
                store.GetOfflineAppearance("Current").SkinId is null && Settings.Get<string>("LoginLegacyName") == names,
                "Changing one offline role's skin changed another role or the active login.");

            byte[] AvatarPixel(string player) {
                var head = Task.Run(() => (Task<BitmapSource?>)Native.Call(typeof(SkinLibraryApplicationService), "ReadOfflineAvatarAsync", service, player)!)
                    .GetAwaiter().GetResult() ?? throw new InvalidOperationException("An assigned offline role did not have an avatar.");
                var pixels = new byte[4];
                head.CopyPixels(new Int32Rect(head.PixelWidth / 2, head.PixelHeight / 2, 1, 1), pixels, 4, 0);
                return pixels;
            }
            Native.Check(!AvatarPixel("Explorer").SequenceEqual(AvatarPixel("Second")), "The saved roles displayed the same head.");

            Select("Explorer");
            ((Button)Native.Get(library, "_resetOfflineSkin")!).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(store.GetOfflineAppearance("Explorer").SkinId is null && store.GetOfflineAppearance("Second").SkinId == second,
                "Restoring one role's default skin changed another role.");
        } finally {
            Native.Set(settingsHost, "ReadRegistry", readRegistry);
            if (previousProvider is null) providerCache.Remove(""); else providerCache[""] = previousProvider;
            if (previousNames is null) namesCache.Remove(""); else namesCache[""] = previousNames;
            Native.Set(host, "OfflineLibrarySkin", previousLookup);
        }
    }

    private static void CheckMicrosoftCapeRefresh() {
        var target = new SkinLibraryTarget(AccountProvider.Microsoft, "Explorer", Guid.NewGuid().ToString("N"), "");
        IReadOnlyList<MicrosoftCape> cached = [new("old", "Old cape", false, null)];
        IReadOnlyList<MicrosoftCape> latest = [new("new", "New cape", true, null)];
        int requests = 0;
        Func<SkinLibraryTarget, CancellationToken, Task<IReadOnlyList<MicrosoftCape>>> fetch = (actual, token) => {
            Native.Check(actual == target && !token.IsCancellationRequested, "Cape refresh used the wrong account or canceled request.");
            requests++;
            return Task.FromResult(latest);
        };
        Type type = Native.Type("PCL.GlassSkinLibrary");
        using var library = (IDisposable)Activator.CreateInstance(type, Native.Flags, null, [(Func<bool>)(() => false), (Action)(() => { }), fetch, null], null)!;
        Native.Set(library, "_account", new SkinLibraryAccount(target, null, false, new(), null));
        Native.Set(library, "_kind", SkinTextureKind.Cape);
        Native.Set(library, "_microsoftCapes", cached);
        var scene = (FrameworkElement)Native.Property(type, "Scene").GetValue(library)!;
        Button refresh = Buttons(scene).Single(button => AutomationProperties.GetName(button) == "刷新");
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Native.Check(requests == 1 && ReferenceEquals(Native.Get(library, "_microsoftCapes"), latest), "Refresh retained the cached Microsoft cape list.");
    }

    private static void CheckSameNamedSkinAndCapePreservesSlimModel(FixtureEnvironment environment) {
        string root = Path.Combine(environment.Data, "SkinLibrarySameName");
        using var releaseImport = new ManualResetEventSlim(false);
        byte[] slow = Png(64, 64, 29);
        var store = new SkinLibraryStore(root, png => {
            if (png.AsSpan().SequenceEqual(slow) && !releaseImport.Wait(TimeSpan.FromSeconds(8)))
                throw new TimeoutException("The delayed skin import was not released.");
            using var input = new MemoryStream(png);
            _ = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        });
        var skinEntry = store.ImportTexture("Set", Png(64, 64, 90), SkinTextureKind.Skin, SkinModel.Classic);
        var capeEntry = store.ImportTexture("Set", Png(64, 32, 180), SkinTextureKind.Cape);
        Native.Check(skinEntry.Id == "Set.png" && capeEntry.Id == "Set.png",
            "Same-named skin and cape fixture did not produce matching IDs.");

        Type type = Native.Type("PCL.GlassSkinLibrary");
        var service = (SkinLibraryApplicationService)Activator.CreateInstance(typeof(SkinLibraryApplicationService), Native.Flags, null, [store], null)!;
        using var library = (IDisposable)Activator.CreateInstance(type, Native.Flags, null,
            [(Func<bool>)(() => false), (Action)(() => { }), null, service], null)!;

        var loadedSkin = service.LoadPreview(skinEntry.Id);
        var skinPixels = (uint[])Native.Static("PCL.GlassSkinTexture", "Normalise", loadedSkin.Texture)!;
        var skinCache = (Dictionary<string, (uint[], BitmapSource, SkinModel)>)Native.Get(library, "_skins")!;
        lock (skinCache) skinCache[skinEntry.Id] = (skinPixels, loadedSkin.Texture, loadedSkin.Model);
        var capeCache = (Dictionary<string, BitmapSource>)Native.Get(library, "_capes")!;
        capeCache[capeEntry.Id] = service.LoadPreview(capeEntry.Id, SkinTextureKind.Cape).Texture;

        var settings = Native.Field(typeof(Settings), "Backend").GetValue(null)!;
        var settingsHost = Native.Get(settings, "host")!;
        var readRegistry = (Func<string, string, string?, string?>)Native.Get(settingsHost, "ReadRegistry")!;
        var caches = new[] { "LoginType", "LoginLegacyName" }.Select(key => (System.Collections.IDictionary)Native.Get(Native.Entries[key]!, "ValueCache")!).ToArray();
        var priorValues = caches.Select(cache => cache[""]).ToArray();
        try {
            Native.Set(settingsHost, "ReadRegistry", new Func<string, string, string?, string?>((folder, key, fallback) => key switch {
                LfRegistryStorage.LoginTypeName => ((int)ModLaunch.McLoginType.Legacy).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "LoginLegacyName" => null,
                _ => readRegistry(folder, key, fallback)
            }));

            Native.Call(type, "Open", library);
            Native.Check(Math.Abs(RightArmWidth() - 4d) < 0.001, "Initial classic skin preview did not render 4-unit arms.");

            // Switch the cached skin from Classic to Slim via SetModel and verify _skins stays updated immediately.
            var work = Native.Get(library, "_work");
            var grid = (WrapPanel)Native.Get(library, "_grid")!;
            Native.Call(type, "SetModel", library, skinEntry, SkinModel.Slim);
            Native.Check(ReferenceEquals(work, Native.Get(library, "_work")), "Changing one model restarted the entire skin gallery.");
            Native.Check(Math.Abs(RightArmWidth() - 3d) < 0.001, "Switching skin to Slim did not render 3-unit arms on Skin tab.");

            // Switch to Cape tab where a same-named cape ("Set.png") lives in _entries with Classic default model.
            var offline = new SkinLibraryTarget(AccountProvider.Offline, "Explorer", "", "");
            Native.Set(library, "_account", new SkinLibraryAccount(offline, null, false, new(), null));
            ClickTab("披风");
            Native.Check(grid.Children.Count == 2 && ((Border)grid.Children[0]).BorderThickness.Left == 2,
                "An offline account without a cape should highlight the no-cape card.");
            Native.Check(Math.Abs(RightArmWidth() - 3d) < 0.001,
                "Switching to Cape tab with a same-named cape reset Slim arms to Classic.");

            // Selecting the same-named cape must keep Slim arms and render the cape.
            Native.Call(type, "Select", library, capeEntry);
            Native.Check(Math.Abs(RightArmWidth() - 3d) < 0.001 && HasCapeMesh(),
                "Selecting the same-named cape reset Slim arms or dropped the cape mesh.");

            void CheckCapeSelection() {
                Native.Check(((Border)grid.Children[0]).BorderThickness.Left == 1 && ((Border)grid.Children[1]).BorderThickness.Left == 2,
                    "Selecting a cape must clear the no-cape highlight, including after a refresh.");
            }
            CheckCapeSelection();
            Native.Call(type, "Reload", library, false);
            CheckCapeSelection();

            // Switching back to Skin tab keeps Slim arms and persisted Slim model.
            ClickTab("皮肤");
            Native.Check(Math.Abs(RightArmWidth() - 3d) < 0.001 && store.ReadTexture(skinEntry.Id).Model == SkinModel.Slim,
                "Returning to Skin tab lost Slim arms or persisted Slim model.");
            string[] files = Enumerable.Range(0, 37).Select(i => {
                string file = Path.Combine(environment.Data, $"glass-skin-{i:D2}.png");
                File.WriteAllBytes(file, Png(64, 64, (byte)(100 + i)));
                return file;
            }).ToArray();
            var scene = (FrameworkElement)type.GetProperty("Scene", Native.Flags)!.GetValue(library)!;
            var window = GalleryWindow(scene);
            try {
                var import = grid.Dispatcher.InvokeAsync(async () => {
                    await (Task)Native.Call(type, "ImportFilesAsync", library, (object)files)!;
                    Native.Check(grid.Children.Count == 38, "Modern gallery lost imported skins.");
                    var entries = (SkinLibraryEntry[])Native.Get(library, "_entries")!;
                    var untouched = grid.Children[37];
                    for (int i = 0; i < 20; i++) {
                        Native.Call(type, "Select", library, entries[i]);
                        Native.Call(type, "SetModel", library, entries[i], SkinModel.Slim);
                    }
                    Native.Check(ReferenceEquals(untouched, grid.Children[37]), "Modern model switch replaced unrelated tiles.");
                }).Task.Unwrap();
                VisualAssetChecks.Pump(() => import.IsCompleted, "Modern batch import");
                import.GetAwaiter().GetResult();
                VisualAssetChecks.Pump(() => skinCache.Count == 38, "Modern gallery thumbnail cache");
                Native.Check(skinCache.Values.Count(item => item.Item3 == SkinModel.Slim) == 21 &&
                    store.List().Count(item => item.Model == SkinModel.Slim) == 21, "Modern model switches did not persist.");
                Console.WriteLine("PASS modern batch import: 37 additional skins and 20 model switches.");
                CheckScrollingGallery(window, grid, 37, 100);

                // Complete two imports in reverse order. The older batch must still appear
                // in the grid without taking the selection away from the more recent one.
                var delayedFile = Path.Combine(environment.Data, "delayed.png");
                File.WriteAllBytes(delayedFile, slow);
                var ordered = grid.Dispatcher.InvokeAsync(async () => {
                    Task Import(string file) => (Task)Native.Call(type, "ImportFilesAsync", library, (object)new[] { file })!;
                    var older = Import(delayedFile);
                    try { await Import(files[0]); }
                    finally { releaseImport.Set(); }
                    var selected = Native.Get(library, "_selectedSkin");
                    await older;
                    Native.Check(grid.Children.Count == 40 && Equals(selected, Native.Get(library, "_selectedSkin")) &&
                        Equals(selected, "glass-skin-00 (2).png"), "An older import overwrote the newer selection.");
                }).Task.Unwrap();
                VisualAssetChecks.Pump(() => ordered.IsCompleted, "Out-of-order skin imports");
                ordered.GetAwaiter().GetResult();
            } finally { window.Close(); }
            Console.WriteLine("PASS skin library same-named skin/cape: Slim arm width (3) preserved across SetModel, Cape tab, cape selection and return.");
        } finally {
            Native.Set(settingsHost, "ReadRegistry", readRegistry);
            for (int index = 0; index < caches.Length; index++) {
                if (priorValues[index] is { } value) caches[index][""] = value;
                else caches[index].Remove("");
            }
        }

        void ClickTab(string label) {
            var tabs = (StackPanel)Native.Get(library, "_tabs")!;
            tabs.Children.OfType<Button>().Single(button => button.Content is TextBlock text && text.Text == label)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        double RightArmWidth() {
            object viewer = Native.Get(library, "_viewer")!;
            var visual = (ModelVisual3D)Native.Get(viewer, "_visual")!;
            var rightArmRotation = (AxisAngleRotation3D)Native.Get(viewer, "_rightArm")!;
            var rightArm = (visual.Content as Model3DGroup)?.Children.OfType<Model3DGroup>()
                .SingleOrDefault(part => part.Transform is RotateTransform3D rotation && ReferenceEquals(rotation.Rotation, rightArmRotation))
                ?? throw new InvalidOperationException("The 3D preview did not build the right arm.");
            var innerMesh = (MeshGeometry3D)((GeometryModel3D)rightArm.Children[0]).Geometry;
            return innerMesh.Bounds.SizeX;
        }

        bool HasCapeMesh() {
            object viewer = Native.Get(library, "_viewer")!;
            var visual = (ModelVisual3D)Native.Get(viewer, "_visual")!;
            var swing = (AxisAngleRotation3D)Native.Get(viewer, "_capeSwing")!;
            return (visual.Content as Model3DGroup)?.Children.OfType<Model3DGroup>()
                .SingleOrDefault(part => part.Transform is RotateTransform3D rotation && ReferenceEquals(rotation.Rotation, swing)) is not null;
        }
    }

    private static IEnumerable<Button> Buttons(DependencyObject root) {
        if (root is Button button) yield return button;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (Button child in Buttons(VisualTreeHelper.GetChild(root, index))) yield return child;
        foreach (FrameworkElement logical in LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>())
            if (VisualTreeHelper.GetParent(logical) is null)
                foreach (Button child in Buttons(logical)) yield return child;
    }

    private static async Task CheckBundleAsync(string root) {
        var source = MmcLaunchAuthentication.AgentSource;
        MmcLaunchAuthentication.AgentSource = (_, _, _) => throw new InvalidOperationException("Offline skin requested network metadata.");
        try {
            Native.Check(!Directory.Exists(root), "Cold test must start without an agent cache.");
            var bytes = LocalSkinLaunchSupport.BundledBytes(default);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            Native.Check(digest == LocalSkinLaunchSupport.AgentSha256, "Incorrect bundled agent digest.");
            var paths = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => LocalSkinLaunchSupport.EnsureAgentAsync(root, default)));
            string path = paths[0];
            Native.Check(paths.All(file => file == path) && File.ReadAllBytes(path).SequenceEqual(bytes), "Cold concurrent extraction failed.");
            var timestamp = File.GetLastWriteTimeUtc(path);
            await LocalSkinLaunchSupport.EnsureAgentAsync(root, default);
            Native.Check(File.GetLastWriteTimeUtc(path) == timestamp, "Warm agent was rewritten.");
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(path, bytes);
            string other = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var directory = Directory.CreateDirectory(Path.Combine(root, other));
            File.WriteAllBytes(Path.Combine(directory.FullName, LocalSkinLaunchSupport.AgentFileName), bytes);
            File.WriteAllText(Path.Combine(root, "agent.sha256"), other);
            Native.Check(await LocalSkinLaunchSupport.EnsureAgentAsync(root, default) == path &&
                File.ReadAllBytes(path).SequenceEqual(LocalSkinLaunchSupport.BundledBytes(default)),
                "Tampered cache or outdated pointer changed the selected local agent.");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try {
                await LocalSkinLaunchSupport.EnsureAgentAsync(root, canceled.Token);
                throw new InvalidOperationException("Offline extraction ignored cancellation.");
            } catch (OperationCanceledException) { }
            Console.WriteLine("PASS bundled skin agent: no network, cold/warm, tamper recovery and cancellation.");
        } finally { MmcLaunchAuthentication.AgentSource = source; }
    }

    private static async Task CheckWorkerAsync(LocalSkinLaunch appearance, byte[] skin, byte[] cape) {
        string executable = Path.Combine(AppContext.BaseDirectory, "LivingPCL.exe");
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q") {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true
        };
        using var game = Process.Start(start)!;
        Uri endpoint;
        try {
            using (var service = await LocalSkinServiceProcess.StartAsync(executable, appearance, token.Token)) {
                endpoint = service.Endpoint.Address;
                service.Attach(game, token.Token);
            }
            using var metadata = JsonDocument.Parse(await http.GetStringAsync(endpoint, token.Token));
            using var profile = JsonDocument.Parse(await http.GetStringAsync(new Uri(endpoint,
                $"sessionserver/session/minecraft/profile/{appearance.ProfileId:N}?unsigned=false"), token.Token));
            var property = profile.RootElement.GetProperty("properties")[0];
            string value = property.GetProperty("value").GetString()!;
            using var key = RSA.Create();
            key.ImportFromPem(metadata.RootElement.GetProperty("signaturePublickey").GetString()!);
            Native.Check(key.VerifyData(Encoding.ASCII.GetBytes(value), Convert.FromBase64String(property.GetProperty("signature").GetString()!),
                HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1), "Yggdrasil texture signature is invalid.");
            using var decoded = JsonDocument.Parse(Convert.FromBase64String(value));
            var textures = decoded.RootElement.GetProperty("textures");
            Native.Check(decoded.RootElement.GetProperty("profileId").GetString() == appearance.ProfileId.ToString("N") &&
                textures.GetProperty("SKIN").GetProperty("metadata").GetProperty("model").GetString() == "slim", "Game profile identity or model changed.");
            foreach (var (type, png) in new[] { ("SKIN", skin), ("CAPE", cape) }) {
                var address = new Uri(textures.GetProperty(type).GetProperty("url").GetString()!);
                using var response = await http.GetAsync(address, token.Token);
                Native.Check(endpoint.IsBaseOf(address) && address.Segments.Last() == Convert.ToHexStringLower(SHA256.HashData(png)) &&
                    response.Content.Headers.ContentType?.MediaType == "image/png" && (await response.Content.ReadAsByteArrayAsync(token.Token)).SequenceEqual(png),
                    "Game did not receive the selected texture bytes.");
            }
            using var other = await http.GetAsync(new Uri(endpoint, $"sessionserver/session/minecraft/profile/{Guid.NewGuid():N}"), token.Token);
            using var outside = await http.GetAsync(new Uri(endpoint, "/"), token.Token);
            Native.Check(other.StatusCode == HttpStatusCode.NoContent && outside.StatusCode == HttpStatusCode.NotFound, "Loopback service exposed an unassigned profile or route.");
        } finally {
            game.StandardInput.Close();
            if (!game.WaitForExit(4000)) game.Kill();
            await game.WaitForExitAsync(token.Token);
        }

        for (int attempt = 0; attempt < 20; attempt++) {
            try { using var result = await http.GetAsync(endpoint, token.Token); }
            catch (HttpRequestException) { return; }
            await Task.Delay(100, token.Token);
        }
        throw new IOException("Skin service continued to listen after its game process exited.");
    }

    private static void CheckThumbnailErrors(SkinLibraryStore store, SkinLibraryEntry entry) {
        var service = new SkinLibraryApplicationService(store);
        var picture = new Image();
        var tile = new Border { Child = picture, Tag = entry.Id };
        var panel = new WrapPanel { Children = { tile } };
        var skins = new Dictionary<string, (uint[], BitmapSource, SkinModel)>();
        var capes = new Dictionary<string, BitmapSource>();
        Task Load() => SkinGallery.LoadAsync(service, entry, tile, picture, CancellationToken.None, skins, capes, () => { });
        var pending = Load();
        tile.Tag = null; // Deleted, still attached for the exit animation.
        VisualAssetChecks.Pump(() => pending.IsCompleted, "Removed skin thumbnail");
        pending.GetAwaiter().GetResult();
        Native.Check(tile.Parent == panel && picture.Source is null && skins.Count == 0, "Removed skin was republished during exit.");

        tile.Tag = "missing.png";
        var failed = SkinGallery.LoadAsync(service, entry with { Id = "missing.png" }, tile, picture,
            CancellationToken.None, skins, capes, () => { });
        VisualAssetChecks.Pump(() => failed.IsCompleted, "Missing skin thumbnail indicator");
        failed.GetAwaiter().GetResult();
        Native.Check(picture.Source is DrawingImage && picture.ToolTip != null && AutomationProperties.GetHelpText(tile).Length > 0,
            "An unreadable skin did not show an accessible error.");
    }

    internal static Window GalleryWindow(FrameworkElement content) {
        var window = new Window { Content = content, Width = 782, Height = 550, Left = -26000, Top = -26000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        VisualAssetChecks.Drain();
        return window;
    }

    internal static void CheckScrollingGallery(Window window, WrapPanel grid, int count, int firstRed) {
        static Image? Picture(DependencyObject parent) {
            if (parent is Image image) return image;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (Picture(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
            return null;
        }
        window.UpdateLayout();
        DependencyObject ancestor = grid;
        while (ancestor is not ScrollViewer) ancestor = VisualTreeHelper.GetParent(ancestor)
            ?? throw new InvalidOperationException("The gallery has no scroll host.");
        var scroll = (ScrollViewer)ancestor;
        Native.Check(scroll.ScrollableHeight > 0 && grid.Children.Count >= count, "Missing gallery rows.");
        int rows = 0;
        var images = grid.Children.Cast<Border>().Take(count).Select(tile => Picture(tile)!).ToArray();
        VisualAssetChecks.Pump(() => images.All(image => image?.Source is BitmapSource), "All imported skin images");
        for (int i = 0; i < count; i++) {
            var picture = images[i];
            var source = (BitmapSource)picture.Source;
            var pixel = new byte[4];
            source.CopyPixels(new Int32Rect(source.PixelWidth / 2, source.PixelHeight / 2, 1, 1), pixel, 4, 0);
            Native.Check(pixel[2] == firstRed + i, $"Thumbnail {i} has another skin's pixels ({pixel[2]}).");
            Point Center() => picture.TranslatePoint(new Point(picture.ActualWidth / 2, picture.ActualHeight / 2), scroll);
            if (i == 0 || Center().Y > scroll.ViewportHeight - picture.ActualHeight / 2) {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Center().Y - picture.ActualHeight / 2 - 10);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                rows++;
            }
            var hit = scroll.InputHitTest(Center()) as DependencyObject;
            while (hit is Visual && !ReferenceEquals(hit, grid.Children[i])) hit = VisualTreeHelper.GetParent(hit);
            Native.Check(picture.IsVisible && picture.ActualHeight > 0 && ReferenceEquals(hit, grid.Children[i]),
                $"Skin {i} is not reachable at {Center()}, offset {scroll.VerticalOffset} of {scroll.ScrollableHeight}.");
        }
        Native.Check(rows > 1, "Scroll test never left the first viewport.");
        Console.WriteLine($"PASS {count} distinct thumbnails visible and hit-tested in {rows} viewports.");
    }

    internal static byte[] Png(int width, int height, byte red = 255) {
        byte[] pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        for (int i = 2; i < pixels.Length; i += 4) pixels[i] = red;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
