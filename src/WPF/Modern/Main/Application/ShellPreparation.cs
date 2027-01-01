// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using PCLLF.Wpf.Glass;

namespace PCL;

internal static partial class LauncherShellSession {
    private static Task? _resourcePreparation;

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

    private static void Compile(MethodBase method) => RuntimeHelpers.PrepareMethod(method.MethodHandle);
}
