using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public partial class Workbench
{
    internal void RefreshInstanceIcon() => OnPropertyChanged(nameof(Selected));

    private void CatalogChanged()
    {
        OnPropertyChanged(nameof(Root));
        OnPropertyChanged(nameof(Versions));
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(CanConfigure));
        OnPropertyChanged(nameof(GameName));
        OnPropertyChanged(nameof(GameDetail));
        OnPropertyChanged(nameof(LaunchLabel));
        var value = Selected;
        if (value != null && Runtimes.Count > 0)
            ResolveJava(value.Java);
        ApplyGamePreferences();
        UpdateRecent();
        if (Page == Route.Instances && !Scanning && !Running && value != null)
            Report(value.Problem ?? $"已选择 {value.Id}。", value.Problem != null);
    }
    public void ApplyGamePreferences()
    {
        var options = Selected == null ? null : Data.For(Selected);
        BackgroundPath = File.Exists(options?.Wallpaper) ? options.Wallpaper : File.Exists(Data.Wallpaper) ? Data.Wallpaper : null;
        ApplyIdentity(options);
    }

    public async Task ChangeFolderAsync(string path)
    {
        if (!runtime.ChangeRoot(path))
        {
            Notify(PCLCS.PackGuard.Locked(PCLCS.PackFeature.Switch) ? PCLCS.PackGuard.Reason(PCLCS.PackFeature.Switch) :
                NeedsBundle ? "请先准备随包实例，或在设置中解除限制。" : "请先等待当前实例操作结束。");
            return;
        }
        CatalogChanged();
        await RefreshAsync();
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        try
        {
            if (await desktop.PickFolderAsync() is not { } path) return;
            await ChangeFolderAsync(path);
        }
        catch (Exception e) { Report("请手动输入目录 · " + e.Message); }
    }

    [RelayCommand]
    void OpenFolder()
    {
        try { desktop.OpenFolder(Root); }
        catch (Exception e) { Report(e.Message); }
    }

    private CancellationTokenSource? scanningRoot;
    [RelayCommand]
    public Task RefreshAsync() => RefreshCatalogAsync();

    private async Task<bool> RefreshCatalogAsync(string? preferred = null, Func<bool>? stillSelecting = null)
    {
        if (preparingBundle || Services.Bundle is { Prepared: false, Enabled: true }) return false;
        var previous = Selected;
        scanningRoot?.Cancel();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        scanningRoot = scan;
        Scanning = true;
        try
        {
            if (!await runtime.RefreshAsync(scan.Token, preferred, stillSelecting)) return false;
            CatalogChanged();
            Report(Selected?.Problem ?? (Selected == null ? "未找到实例，请检查游戏目录。" : "已识别游戏实例。"), Selected?.Problem != null);
            Save();
            return true;
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { return false; }
        catch (Exception e)
        {
            if (scanningRoot != scan) return false;
            CatalogChanged();
            Report(e.Message);
            return false;
        }
        finally
        {
            if (scanningRoot == scan)
            {
                scanningRoot = null;
                Scanning = false;
                // An unrelated background install must not destroy an open editor and its draft.
                bool editor = Page is >= Route.Overview and <= Route.Clone or Route.Detail;
                if (!Lifetime.IsCancellationRequested &&
                    (Page == Route.Instances || editor && !ReferenceEquals(previous, Selected)))
                    PageUpdated?.Invoke();
            }
        }
    }
}
