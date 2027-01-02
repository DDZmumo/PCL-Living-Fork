// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// A review is tied to the folders and allowlisted settings the user actually saw.
// Unknown registry values (in particular login state) never enter this object.
public sealed class WpfSettingsImport
{
    private readonly WpfSettingsSnapshot source;
    private readonly List<DirectoryBinding> bindings = [];
    public WpfImportResult Preview { get; }

    public WpfSettingsImport(WpfSettingsSnapshot snapshot, DesktopCapabilities capabilities)
    {
        source = snapshot;
        var sample = new WorkspaceData();
        Preview = sample.ApplyWpfSettings(snapshot, capabilities);
        if (source.SetupPath != null) bindings.Add(DirectoryBinding.Capture(Path.GetDirectoryName(source.SetupPath)!));
        foreach (string root in sample.Folders)
        {
            bindings.Add(DirectoryBinding.Capture(root));
            bindings.Add(DirectoryBinding.Capture(Path.Combine(root, "versions")));
        }
    }

    private void Validate(WpfSettingsSnapshot? current)
    {
        if (current == null || source.SetupPath != current.SetupPath || source.GameRoot != current.GameRoot ||
            !source.Folders.SequenceEqual(current.Folders) || !source.JavaSuggestions.SequenceEqual(current.JavaSuggestions) ||
            current.Values.Count != source.Values.Count ||
            source.Values.Any(p => !current.Values.TryGetValue(p.Key, out var value) || value != p.Value))
            throw new IOException("原启动器设置已变化，请重新预览。");
        foreach (var binding in bindings) binding.Validate();
    }

    public WpfImportResult Commit(DesktopRuntime runtime, WpfSettingsSnapshot? current, string javaPath, string player, bool dark, bool expanded)
    {
        if (runtime.Services.Bundle != null || PCLCS.PackGuard.ModeEnabled() || runtime.HasActiveWork)
            throw new IOException("当前状态不允许导入设置。");
        Validate(current);
        var draft = runtime.Data.WpfDraft();
        var applied = draft.ApplyWpfSettings(source, runtime.Services.Capabilities);
        if (applied != Preview) throw new IOException("可导入设置已变化，请重新预览。");
        draft.WpfImportOffered = true;
        draft.Expanded = expanded;
        var settings = runtime.Settings with
        {
            GameRoot = applied.GameRoot ?? runtime.Root, JavaPath = javaPath,
            Player = draft.ProfileName ?? player, Dark = applied.Dark ?? dark
        };
        draft.PublishWpf(settings, () => !runtime.HasActiveWork &&
            (applied.GameRoot == null || runtime.ChangeRoot(applied.GameRoot)));
        runtime.Data.ApplyWpfSettings(source, runtime.Services.Capabilities);
        runtime.Data.WpfImportOffered = true;
        return applied;
    }
}

public sealed partial class WorkspaceData
{
    // The WPF allowlist only mutates these existing collections in place.
    // Other fields are scalar assignments or replaced with a new list.
    internal WorkspaceData WpfDraft()
    {
        storage ??= new ProfileFile(Location);
        var draft = (WorkspaceData)MemberwiseClone();
        draft.Folders = [.. Folders];
        draft.FolderNames = new(FolderNames, FolderNames.Comparer);
        draft.Selections = new(Selections, Selections.Comparer);
        draft.HiddenFeatures = HiddenFeatures == null ? [] : new(HiddenFeatures, HiddenFeatures.Comparer);
        return draft;
    }

    internal void PublishWpf(Preferences settings, Func<bool> select)
    {
        CheckPackSettings();
        storage!.SavePair(this, settings.Storage, settings, select);
    }
}
