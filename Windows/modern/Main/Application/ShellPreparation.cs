// SPDX-License-Identifier: MPL-2.0
#nullable enable
extern alias classic;
extern alias classicPresentation;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using PCLLF.Wpf.Glass;
using Old = classic::PCL;
using ClassicControls = classicPresentation::PCLLF.Presentation.Controls;

namespace PCL;

internal static partial class LauncherShellSession {
    private static Task? _classicPreparation, _modernPreparation;
    private static Task? _resourcePreparation;
    private static bool _openedClassic, _openedModern;

    // Triggered on the UI thread when the resource centre is approached. Compile only
    // the initial list path. No page, provider, network request or dispatcher is started.
    internal static Task PrepareResourcePages() {
        if (!RuntimeFeature.IsDynamicCodeCompiled || Environment.ProcessorCount < 4) return Task.CompletedTask;
        return _resourcePreparation ??= Task.Run(() => {
            try {
                const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                Type[] types = [typeof(GlassResourceBrowserPage), typeof(GlassResourceProjectRow), typeof(GlassSearchField),
                    typeof(GlassPagination), typeof(LauncherResourceBrowser), typeof(ProjectTitlePanel), typeof(GlassPageResources), typeof(GlassControls)];
                foreach (var type in types) {
                    foreach (var ctor in type.GetConstructors(flags)) Compile(ctor);
                    foreach (var method in type.GetMethods(flags | BindingFlags.Static))
                        if (!method.ContainsGenericParameters && method.Name is "Open" or "Refresh" or "Present" or "CommitRows" or
                            "PrepareViewport" or "InitializeChoices" or "ResetFilters" or "ApplyPalette" or "Command" or
                            "AddHoverBand" or "MeasureOverride" or "ArrangeOverride") Compile(method);
                }
            } catch (Exception error) when (error is NotSupportedException or InvalidOperationException or
                ArgumentException or MemberAccessException or TypeLoadException or System.IO.IOException or
                BadImageFormatException or System.Security.SecurityException) {
                // A runtime without method preparation falls back to ordinary JIT.
            }
        });
    }

    // Only visiting the style picker predicts a possible switch. Do not instantiate the
    // other window, read its settings, open a decoder or touch a Dispatcher object here.
    internal static void OfferSwitchPreparation(bool classicMode) {
        if (_application == null || _switching || _application.Dispatcher.HasShutdownStarted ||
            _application.MainWindow is not { IsVisible: true, WindowState: not WindowState.Minimized } current ||
            PCLCS.LauncherActivity.For(current).Sleeping || Environment.ProcessorCount < 4 ||
            ModWatcher.HasRunningMinecraft) return;
        PrepareSwitch(classicMode);
    }

    internal static void PrepareSwitch(bool classicMode) {
        if (classicMode ? _openedClassic : _openedModern) return;
        ref Task? pending = ref (classicMode ? ref _classicPreparation : ref _modernPreparation);
        if (pending != null) return;
        pending = Task.Run(() => {
            try {
                if (!RuntimeFeature.IsDynamicCodeCompiled) return;
                Type[] types = classicMode
                    ? [typeof(Old.FormMain), typeof(Old.PageLaunchLeft), typeof(Old.PageLaunchRight),
                        typeof(Old.PageSetupLeft), typeof(Old.PageSetupUI), typeof(ClassicControls.MyListItemView),
                        typeof(ClassicControls.MyDropShadowView), typeof(ClassicControls.MyRadioButtonView), typeof(ClassicControls.MyCardView),
                        typeof(ClassicControls.MyCheckBoxView), typeof(ClassicControls.MyIconButtonView), typeof(ClassicControls.ClassicFrost)]
                    : [typeof(FormMain), typeof(GlassShellIntegration), typeof(GlassLauncherView), typeof(GlassPersonalizationPage),
                        typeof(GlassPageResources), typeof(GlassSidebarColorEditor), typeof(GlassVisualColorPicker),
                        typeof(GlassPageLayout), typeof(GlassFloatingAction), typeof(GlassCommandChrome), typeof(GlassSurface),
                        typeof(GlassControls), typeof(GlassMusicPlayer), typeof(GlassAudioVisualizer)];
                const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                foreach (var type in types) {
                    foreach (var constructor in type.GetConstructors(flags)) Compile(constructor);
                    foreach (var method in type.GetMethods(flags | BindingFlags.Static))
                        if (!method.IsAbstract && !method.IsSpecialName && !method.ContainsGenericParameters &&
                            (method.Name is "InitializeComponent" or "Attach" or "Refresh" or "RefreshPalette" or "Open" or
                                "OnLoaded" or "Loaded" or "SetState" or "ShowDirectPage" or "RefreshNavigation" or
                                "CreateWindowHost" or "CreateWindowView" or "OnRender" or "ArrangeOverride" or "MeasureOverride" ||
                             method.Name.EndsWith(".Connect", StringComparison.Ordinal) ||
                             method.Name.StartsWith("Build", StringComparison.Ordinal) ||
                             method.Name.StartsWith("Apply", StringComparison.Ordinal)))
                            Compile(method);
                }
            } catch (Exception error) when (error is NotSupportedException or InvalidOperationException or
                ArgumentException or MemberAccessException or TypeLoadException or System.IO.IOException or
                BadImageFormatException or System.Security.SecurityException) {
                // Optional preparation must not affect normal first-use loading.
            }
        });
    }

    private static void Compile(MethodBase method) => RuntimeHelpers.PrepareMethod(method.MethodHandle);
    internal static bool SwitchPrepared(bool classicMode) =>
        (classicMode ? _classicPreparation : _modernPreparation)?.IsCompleted == true;

    internal static ResourceDictionary GetClassicResources() => _classicResources ??= new ResourceDictionary {
        Source = new Uri("/PCLLF.Classic;component/ApplicationResources.xaml", UriKind.Relative)
    };
}
