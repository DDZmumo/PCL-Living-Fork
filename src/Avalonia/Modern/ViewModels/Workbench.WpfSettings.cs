// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench
{
    private bool importingSettings;
    internal event Action? LauncherSizeImported;

    // Only offer the bridge once, including on an existing preview installation.
    // A preview never writes back to WPF or silently replaces its own preferences.
    internal async Task<bool> ImportWpfAsync(string? location, bool startup, CancellationToken token)
    {
        if (Services.Bundle != null) return false;
        if (importingSettings || Services.WpfSettings is not { } reader || startup && (Data.WpfImportOffered ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME")))) return false;
        bool Busy() => Working || Running || Scanning || JavaScanning || runtime.HasActiveWork;
        if (Busy())
        {
            if (!startup) Notify("请等待当前任务完成后再导入。");
            return false;
        }
        importingSettings = true;
        try
        {
            var (snapshot, preview) = await Task.Run(() =>
            {
                var source = reader.Read(location);
                return (source, source == null ? null : new WorkspaceData().ApplyWpfSettings(source, Services.Capabilities));
            }, token);
            if (token.IsCancellationRequested || startup && !IsHome) return false;
            if (snapshot == null || preview == null || preview.Settings + preview.Folders + preview.JavaSuggestions == 0)
            {
                if (!startup) Notify("未找到可导入的设置。请选择原启动器旁的 PCL/Setup.ini 或启动器程序。");
                return false;
            }
            var details = $"检测到 {preview.Settings} 项设置、{preview.Folders} 个游戏目录和 {preview.JavaSuggestions} 个 Java 候选。";
            if (snapshot.SetupPath != null) details += "\n" + snapshot.SetupPath;
            if (preview.GameRoot != null) details += "\n将切换到 " + preview.GameRoot;
            details += "\n\n导入会更新预览版的对应设置，保留其他偏好。不会改写原版设置、复制登录凭据或运行未确认的 Java。";
            if (startup) details += "\n稍后也可以在「设置 → 通用」中导入。";
            bool accept = await Confirm("导入 WPF 启动器设置", details);
            if (token.IsCancellationRequested) return false;
            if (!accept)
            {
                if (startup) { Data.WpfImportOffered = true; TrySave(); }
                return false;
            }
            if (Busy() || preview.GameRoot is { } root &&
                (!Directory.Exists(Path.Combine(root, "versions")) || !runtime.ChangeRoot(root)))
            {
                Notify("游戏目录或任务状态已变化，请稍后重新导入。");
                return false;
            }
            var language = Data.Language;
            var previousSize = (Data.LauncherWidth, Data.LauncherHeight);
            var applied = Data.ApplyWpfSettings(snapshot, Services.Capabilities);
            if (previousSize != (Data.LauncherWidth, Data.LauncherHeight)) LauncherSizeImported?.Invoke();
            Data.WpfImportOffered = true;
            if (applied.Dark is { } darkTheme) { Dark = darkTheme; ApplyTheme(); }
            PanelOpacity = Math.Clamp(Data.Opacity, 0, 1);
            // These property setters normally save on each click. Publish one coherent
            // snapshot after applying all three values and the new folder selection.
            CheckMods = Data.CheckMods;
            AutoFill = Data.AutoFill;
            ShowLog = Data.ShowLog;
            DownloadBandwidth.Shared.SetLimit(Data.DownloadLimitKiB);
            OnPropertyChanged(nameof(UnconfirmedJavaPaths));
            ApplyGamePreferences();
            Wallpaper.Scene(this)?.Refresh();
            if (!startup)
            {
                CatalogChanged();
                if (applied.Folders > 0)
                    await RefreshCatalogAsync(Data.Selections.GetValueOrDefault(Root));
                if (Lifetime.IsCancellationRequested) return false;
                if (applied.JavaSuggestions > 0) await DetectAsync();
            }
            if (Lifetime.IsCancellationRequested) return false;
            RefreshVisibility();
            if (!TrySave()) return false;
            Notify(language != Data.Language ? "已导入 WPF 设置，重启后应用语言。" : "已导入 WPF 设置。");
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) Notify("无法导入 WPF 设置 · " + error.Message);
            return false;
        }
        finally { importingSettings = false; }
    }
}
