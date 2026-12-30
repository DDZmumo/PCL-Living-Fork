// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.CompilerServices;

namespace PCLLF.Wpf.Shared;

/// <summary>Factories pass only their own types. This code never creates a control or dispatches input.</summary>
public static class ShellPreparation {
    public static Task CompileAsync(Type[] types, CancellationToken token) => Task.Run(() => {
        if (!RuntimeFeature.IsDynamicCodeCompiled) return;
        const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        try {
            foreach (var type in types) {
                token.ThrowIfCancellationRequested();
                foreach (var ctor in type.GetConstructors(flags)) RuntimeHelpers.PrepareMethod(ctor.MethodHandle);
                foreach (var method in type.GetMethods(flags | BindingFlags.Static)) {
                    if (!method.IsAbstract && !method.IsSpecialName && !method.ContainsGenericParameters &&
                        (method.Name is "InitializeComponent" or "Attach" or "Refresh" or "RefreshPalette" or "Open" or
                            "OnLoaded" or "Loaded" or "SetState" or "ShowDirectPage" or "RefreshNavigation" or
                            "CreateWindowHost" or "CreateWindowView" or "OnRender" or "ArrangeOverride" or "MeasureOverride" ||
                         method.Name.EndsWith(".Connect", StringComparison.Ordinal) ||
                         method.Name.StartsWith("Build", StringComparison.Ordinal) ||
                         method.Name.StartsWith("Apply", StringComparison.Ordinal)))
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
            }
        } catch (Exception error) when (error is NotSupportedException or InvalidOperationException or
            ArgumentException or MemberAccessException or TypeLoadException or System.IO.IOException or
            BadImageFormatException or System.Security.SecurityException) {
            // A runtime without method preparation falls back to ordinary JIT.
        }
    }, token);
}
