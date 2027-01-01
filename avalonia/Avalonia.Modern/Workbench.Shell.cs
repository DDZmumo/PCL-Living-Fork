// SPDX-License-Identifier: MPL-2.0
using CommunityToolkit.Mvvm.Input;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    private sealed record WorldCard(string Folder, string Name, DateTime Played, byte[]? Icon);
    private WorldCard? recent;
    private CancellationTokenSource? recentScan;
    private Instance? recentGame;
    public string? RecentWorld => recent?.Folder;
    public string RecentLabel => recent?.Name ?? "";
    internal byte[]? RecentIcon => recent?.Icon;
    public bool ShowRecent => recent != null && !Running && Data.RecentWorlds && ReferenceEquals(Selected, recentGame);
    public bool CanResume => ShowRecent && Account != null;
    public string RecentAction => LauncherText.Get(Account == null ? "登录" : "进入");
    public string RecentHint => Account == null ? LauncherText.Get("快速进入存档或服务器需要已验证的正版账号。")
        : LauncherText.Get("继续游玩：") + RecentLabel;
    public string RecentDetail
    {
        get
        {
            if (recent == null) return "";
            var played = recent.Played.ToLocalTime();
            var today = DateTime.Today;
            var when = played.Date == today ? LauncherText.Get("今天") + played.ToString(" HH:mm")
                : played.Date == today.AddDays(-1) ? LauncherText.Get("昨天") + played.ToString(" HH:mm")
                : played.ToString(played.Year == today.Year ? "M/d" : "yyyy/M/d");
            return LauncherText.Get("继续游玩 · ") + when;
        }
    }

    partial void OnRunningChanged(bool value) => OnPropertyChanged(nameof(ShowRecent));
    partial void OnAccountChanged(MicrosoftSession? value)
    {
        OnPropertyChanged(nameof(RecentAction));
        OnPropertyChanged(nameof(RecentHint));
    }

    [RelayCommand]
    private Task ResumeAsync()
    {
        if (!ShowRecent || Working || Scanning || RecentWorld is not { } folder) return Task.CompletedTask;
        if (!CanResume) { Go(Route.Accounts); return Task.CompletedTask; }
        try
        {
            var path = LibraryFiles.Child(LibraryFiles.DataFolder(Selected!, "saves"), folder);
            if (!File.Exists(LibraryFiles.Child(path, "level.dat"))) throw new IOException();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpdateRecent();
            Notify(LauncherText.Get("该存档已移动、删除或尚未完整生成，请刷新存档列表。"));
            return Task.CompletedTask;
        }
        return StartAsync(folder);
    }

    public void UpdateRecent() => _ = ScanRecentAsync();

    private async Task ScanRecentAsync()
    {
        recentScan?.Cancel();
        recentScan = null;
        if (Lifetime.IsCancellationRequested) return;
        if (!Data.RecentWorlds || Selected is not { HasDataDirectory: true } game ||
            !QuickPlayWorldRules.Supported(new McVersion(game.Version)))
        {
            Present(null, null);
            return;
        }
        if (!ReferenceEquals(recentGame, game)) Present(null, null);
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        recentScan = scan;
        try
        {
            var card = await Task.Run(() => Latest(game, scan.Token), scan.Token);
            if (!scan.IsCancellationRequested && ReferenceEquals(game, Selected) && Data.RecentWorlds)
                Present(game, card);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!scan.IsCancellationRequested && ReferenceEquals(game, Selected)) Present(null, null);
        }
        finally { if (recentScan == scan) recentScan = null; }
    }

    private void Present(Instance? game, WorldCard? card)
    {
        recentGame = game;
        recent = card;
        OnPropertyChanged(nameof(RecentLabel));
        OnPropertyChanged(nameof(RecentDetail));
        OnPropertyChanged(nameof(RecentHint));
        OnPropertyChanged(nameof(RecentIcon));
        OnPropertyChanged(nameof(ShowRecent));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(RecentWorld));
    }

    // LastPlayed belongs to the save. A copied or restored directory can have a much newer file timestamp.
    private static WorldCard? Latest(Instance game, CancellationToken token)
    {
        var root = LibraryFiles.DataFolder(game, "saves");
        if (!Directory.Exists(root)) return null;
        WorldCard? best = null;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var folder = LibraryFiles.Leaf(Path.GetFileName(directory));
                var world = LibraryFiles.Child(root, folder);
                var info = WorldMetadataFiles.Read(world, false, (parent, file) =>
                    LibraryFiles.Child(parent, Path.GetFileName(file)));
                if (info == null || best != null && best.Played >= info.LastPlayedUtc) continue;
                var title = info.Name?.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
                best = new(folder, string.IsNullOrEmpty(title) ? folder : title, info.LastPlayedUtc, null);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { /* One malformed, linked or locked save must not hide a playable world. */ }
        }
        if (best == null) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            var path = LibraryFiles.Child(root, best.Folder + "/icon.png");
            if (!File.Exists(path)) return best;
            using var file = File.OpenRead(path);
            if (file.Length is < 24 or > 1024 * 1024) return best;
            byte[] icon = new byte[(int)file.Length];
            file.ReadExactly(icon);
            using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(icon, false));
            if (codec?.EncodedFormat == SkiaSharp.SKEncodedImageFormat.Png && codec.Info is { Width: 64, Height: 64 })
                return best with { Icon = icon };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { /* The fallback artwork still allows quick play. */ }
        return best;
    }
}
