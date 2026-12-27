// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Presentation.Shell;
using Section = PCL.NeuroMusicSection;

namespace PCL;

internal sealed partial class NeuroMusicPage
{
    private readonly WrapPanel emptyButtons = new();
    private readonly Button sourceToggle, refreshCatalog;
    private readonly DataTemplate localTemplate = new() { VisualTree = new FrameworkElementFactory(typeof(NeuroTrackRow)) };
    private readonly DataTemplate catalogTemplate = new() { VisualTree = new FrameworkElementFactory(typeof(NeuroCatalogRow)) };
    private IReadOnlyList<string> localFiles = [];
    private NeuroCatalogSong[]? catalog;
    private NeuroCatalogItem[] indexed = [];
    private NeuroCatalogItem[] catalogShown = [];
    private CancellationTokenSource? fetching, indexing, preparing;
    private long loadedAt;
    private bool localOnly;
    private string? catalogError;
    private int localCount, onlineCount;
    private CatalogOrder catalogOrder;
    private enum CatalogOrder { Popular, Newest, Title, Reverse, Artist, OnDisk }

    // Only a catalog request is made. Search terms, local tags, favourites and
    // file paths never leave the launcher. Each page lifetime owns its request.
    internal Func<HttpMessageHandler>? CatalogTransport { get; set; }
    private bool CanBrowse => section is Section.Discover or Section.Neuro or Section.Evil or Section.Duet
        or Section.Originals or Section.Favorites or Section.Recent;
    private bool guideLocal;
    private bool ShowCatalog => Library.Online && CanBrowse && !localOnly && !guideLocal;

    private void ToggleOnline()
    {
        CloseSort();
        localOnly = false;
        if (Library.Online) {
            CancelCatalog();
            catalog = null;
            catalogError = null;
            ModMusic.MusicDisableOnline();
        }
        if (!Library.Online) ModMusic.MusicEnableOnline();
        Library.SetOnline(!Library.Online);
        if (Library.Online && !CanBrowse)
            owner.PageChange(FormMain.PageType.Music, (FormMain.PageSubType)Section.Discover);
    }

    private void ToggleSource()
    {
        CloseSort();
        if (!Library.Online) { ToggleOnline(); return; }
        localOnly = !localOnly;
        if (localOnly) CancelCatalog();
        search.Clear();
        Reload();
    }

    private void UpdateCatalogControls()
    {
        bool connected = Library.Online;
        input.SetPlaceholder(ShowCatalog ? "搜索曲名、演唱者或原唱" : "搜索曲名或文件夹");
        string state = connected ? "在线曲库 · 开" : "在线曲库 · 关";
        online.Content = ToolLabel(state, connected ? OnlinePath : OfflinePath);
        online.ToolTip = connected ? "关闭在线曲库、取消请求并停止在线播放" : "连接 NeuroKaraoke，浏览并在线播放公开曲目";
        AutomationProperties.SetName(online, state);
        karaoke.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        sourceToggle.Visibility = CanBrowse && connected ? Visibility.Visible : Visibility.Collapsed;
        sourceToggle.Content = ShowCatalog ? "切换到本地" : "切换到在线";
        AutomationProperties.SetName(sourceToggle, (string)sourceToggle.Content);
        refreshCatalog.Visibility = ShowCatalog ? Visibility.Visible : Visibility.Collapsed;
        import.Visibility = ShowCatalog ? Visibility.Collapsed : Visibility.Visible;
        all.Content = "播放全部";
        AutomationProperties.SetName(all, (string)all.Content);
        if (!ShowCatalog) all.Visibility = Visibility.Visible;
        UpdateDockInset();
        UpdateTools();
    }

    private void CancelCatalog()
    {
        var pending = fetching;
        fetching = null;
        pending?.Cancel();
        indexing?.Cancel();
        indexing = null;
        CancelPreparation();
        if (ReferenceEquals(list.ItemTemplate, catalogTemplate)) list.ItemsSource = null;
        indexed = [];
        catalogShown = [];
        localCount = onlineCount = 0;
    }

    private void CancelPreparation()
    {
        if (preparing == null) return;
        preparing.Cancel();
        preparing = null;
        selecting = false;
    }

    private async void LoadCatalog(bool force = false)
    {
        if (!open || !ShowCatalog || fetching != null) return;
        if (!force && catalog != null && Environment.TickCount64 - loadedAt < 600_000) return;
        using var request = new CancellationTokenSource();
        fetching = request;
        catalogError = null;
        refreshCatalog.IsEnabled = false;
        Filter();
        try {
            var transport = CatalogTransport;
            bool guide = owner.GlassOnboardingActive;
            bool stale = false;
            var songs = await Task.Run(async () => {
                // A tour visit can display cached metadata, but never starts
                // a request or changes the user's online setting.
                if (guide) return NeuroCatalogClient.Cached(true, request.Token) ?? Array.Empty<NeuroCatalogSong>();
                if (!force && NeuroCatalogClient.Cached(false, request.Token) is { } cached) return cached;
                request.Token.ThrowIfCancellationRequested();
                using var client = transport == null ? new NeuroCatalogClient() : new NeuroCatalogClient(transport());
                try {
                    var items = await client.ReadAsync(request.Token).ConfigureAwait(false);
                    NeuroCatalogClient.Store(items, request.Token);
                    return items;
                } catch (Exception error) when (!request.IsCancellationRequested &&
                    error is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException or InvalidDataException) {
                    var previous = NeuroCatalogClient.Cached(true, request.Token);
                    if (previous == null) throw;
                    stale = true;
                    return previous;
                }
            }, request.Token).ConfigureAwait(false);
            if (Dispatcher.HasShutdownStarted) return;
            await Dispatcher.InvokeAsync(() => {
                if (!open || !ShowCatalog || !ReferenceEquals(fetching, request)) return;
                if (guide && songs.Length == 0) {
                    guideLocal = true;
                    UpdateCatalogControls();
                    Filter();
                    return;
                }
                catalog = songs;
                if (stale) catalogError = "更新失败";
                loadedAt = Environment.TickCount64;
                ReindexCatalog();
            });
        } catch (Exception error) when (error is not OutOfMemoryException) {
            if (Dispatcher.HasShutdownStarted || request.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() => {
                if (!ReferenceEquals(fetching, request)) return;
                catalogError = error switch {
                    OperationCanceledException => "曲库连接超时",
                    HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "请求过于频繁，请稍后重试",
                    InvalidDataException or System.Text.Json.JsonException => "曲库返回的数据格式有变",
                    _ => "暂时无法连接 NeuroKaraoke"
                };
            });
        } finally {
            if (!Dispatcher.HasShutdownStarted) await Dispatcher.InvokeAsync(() => {
                if (!ReferenceEquals(fetching, request)) return;
                fetching = null;
                refreshCatalog.IsEnabled = true;
                if (open && ShowCatalog) Filter();
            });
        }
    }

    private async void ReindexCatalog()
    {
        indexing?.Cancel();
        indexing = null;
        if (!open || !ShowCatalog || catalog == null) return;
        var songs = catalog;
        // Only classification reads the UI-owned library. Matching and row
        // construction, even for an empty local library, belong to the worker.
        var local = new Dictionary<string, NeuroSinger>(localFiles.Count, NeuroMusicLibrary.PathsEqual);
        foreach (var file in localFiles)
            if (!string.IsNullOrWhiteSpace(file) && !local.ContainsKey(file)) local.Add(file, Library.Singer(file));
        using var request = new CancellationTokenSource();
        indexing = request;
        var token = request.Token;
        NeuroCatalogItem[] matches;
        try {
            matches = await Task.Run(() => {
                var rows = new NeuroCatalogItem[songs.Length];
                try {
                    var lookup = local.Count == 0 ? null :
                        new NeuroCatalogMatcher(local.Keys, path => {
                            token.ThrowIfCancellationRequested();
                            return local[path];
                        });
                    for (int i = 0; i < songs.Length; ++i) {
                        token.ThrowIfCancellationRequested();
                        var song = songs[i];
                        rows[i] = new NeuroCatalogItem(this, song, lookup?.Match(song.Title, song.Singer, song.Artist));
                    }
                } catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) {
                    // An unusual local file name cannot disable the rest of the catalog.
                    for (int i = 0; i < songs.Length; ++i) {
                        token.ThrowIfCancellationRequested();
                        rows[i] = new NeuroCatalogItem(this, songs[i], null);
                    }
                }
                return rows;
            }, token).ConfigureAwait(false);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() => {
            if (!ReferenceEquals(indexing, request)) return;
            indexing = null;
            if (!open || !ShowCatalog || !ReferenceEquals(songs, catalog)) return;
            indexed = matches;
            Filter();
        });
    }

    private void RenderCatalogTitle()
    {
        int playable = localCount + onlineCount;
        string status = catalogError != null ? catalogError + (catalog != null ? " · 已保留上次结果" : "") :
            fetching != null ? "正在读取曲库…" : indexing != null ? "正在匹配本地音乐…" :
            $"{catalogShown.Length:N0} 首" + (localCount > 0 ? $"  ·  {localCount} 首本地" : "") + (onlineCount > 0 ? $"  ·  {onlineCount} 首可在线播放" : "");
        detail.Text = "NeuroKaraoke  ·  " + status;
        refreshCatalog.Content = fetching != null ? "加载中…" : catalogError != null ? "重新连接" : "刷新曲库";
        refreshCatalog.IsEnabled = fetching == null;
        all.Visibility = playable > 0 ? Visibility.Visible : Visibility.Collapsed;
        all.IsEnabled = playable > 0 && !selecting;
    }

    private void FilterCatalog(string query)
    {
        list.ItemTemplate = catalogTemplate;
        IEnumerable<NeuroCatalogItem> subset = section switch {
            Section.Neuro => indexed.Where(x => x.Song.Singer == NeuroSinger.Neuro),
            Section.Evil => indexed.Where(x => x.Song.Singer == NeuroSinger.Evil),
            Section.Duet => indexed.Where(x => x.Song.Singer == NeuroSinger.Duet),
            Section.Originals => indexed.Where(x => x.Song.Original),
            Section.Favorites => indexed.Where(x => IsCatalogFavorite(x.Song)),
            Section.Recent => RecentCatalog(),
            _ => indexed
        };
        if (query.Length > 0) subset = subset.Where(x => x.Song.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            x.Song.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Song.Performer.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (section != Section.Recent || catalogOrder != CatalogOrder.Popular)
            subset = catalogOrder switch {
                CatalogOrder.Newest => subset.OrderByDescending(x => x.Song.Date),
                CatalogOrder.Title => subset.OrderBy(x => x.Song.Title, StringComparer.CurrentCultureIgnoreCase),
                CatalogOrder.Reverse => subset.OrderByDescending(x => x.Song.Title, StringComparer.CurrentCultureIgnoreCase),
                CatalogOrder.Artist => subset.OrderBy(x => x.Song.Performer).ThenBy(x => x.Song.Title),
                CatalogOrder.OnDisk => subset.OrderByDescending(x => x.LocalFile != null).ThenByDescending(x => x.Song.Plays),
                _ => subset.OrderByDescending(x => x.Song.Plays)
            };
        var records = subset.ToArray();
        shown = [];
        if (!ReferenceEquals(list.ItemsSource, catalogShown) || !records.SequenceEqual(catalogShown)) {
            CancelPreparation();
            localCount = onlineCount = 0;
            for (int i = 0; i < records.Length; ++i) {
                var row = records[i];
                row.Index = i + 1;
                if (row.IsLocal) ++localCount;
                else if (NeuroCatalogPlayback.IsPlayable(row)) ++onlineCount;
            }
            catalogShown = records;
            list.ItemsSource = records;
            if (records.Length > 0) list.ScrollIntoView(records[0]);
        }
        message.Visibility = records.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyButtons.Visibility = Visibility.Collapsed;
        bool busy = fetching != null || indexing != null;
        emptyTitle.Text = busy ? "正在连接曲库" : catalogError ?? (section == Section.Favorites ? "还没有在线收藏" :
            section == Section.Recent ? "还没有在线播放记录" : "没有匹配的曲目");
        noTracks.Text = busy ? "NeuroKaraoke" : catalogError != null ? "可以重试或切换到本地曲库" :
            section == Section.Favorites ? "在在线曲目旁点击心形即可收藏。" :
            section == Section.Recent ? "播放过的在线曲目会显示在这里。" : "试试其他曲名或歌手。";
        RenderTitle();
    }

    private IEnumerable<NeuroCatalogItem> RecentCatalog() {
        // Recent history is bounded. Index those few IDs instead of copying
        // the full catalogue to a dictionary on every search.
        var recent = Library.CatalogRecentIds;
        if (recent.Count == 0) yield break;
        var positions = new Dictionary<Guid, int>(recent.Count);
        for (int i = 0; i < recent.Count; ++i) positions[recent[i]] = i;
        var matches = new NeuroCatalogItem?[recent.Count];
        foreach (var row in indexed) {
            if (positions.Remove(row.Song.Id, out int position)) matches[position] = row;
            if (positions.Count == 0) break;
        }
        foreach (var row in matches)
            if (row != null) yield return row;
    }

    internal bool IsCatalogFavorite(NeuroCatalogSong song) => Library.IsCatalogFavorite(song.Id);
    internal void ToggleCatalogFavorite(NeuroCatalogSong song)
    {
        if (!open || !ShowCatalog) return;
        Library.ToggleCatalogFavorite(song.Id);
        if (section == Section.Favorites) Filter();
    }
    internal Action<string> CatalogOpener { get; set; } = ModBase.OpenWebsite;
    internal void OpenCatalogSong(NeuroCatalogSong song)
    {
        if (!open || !ShowCatalog || song.Id == Guid.Empty) return;
        CatalogOpener($"https://www.neurokaraoke.com/song/{song.Id:D}");
    }

    internal void OpenCatalogDownload(NeuroCatalogItem item)
    {
        if (!open || !ShowCatalog) return;
        if (!item.IsLocal) {
            OpenCatalogSong(item.Song);
            return;
        }
        if (ModMusic.MusicIsLocalTrack(item.LocalFile!)) ModBase.OpenExplorer(item.LocalFile!);
        else ModMain.Hint("本地文件已移动，请刷新曲库。", ModMain.HintType.Red);
    }

    internal void ToggleCatalogPlayback(NeuroCatalogItem item, bool playOnly = false)
    {
        if (!open || !ShowCatalog) return;
        if (NeuroCatalogPlayback.IsCurrent(item) && ModMusic.MusicState != ModMusic.MusicStates.Stop) {
            if (playOnly) ModMusic.MusicResume();
            else ModMusic.MusicControlPause();
            return;
        }
        PlayCatalogItem(item);
    }
    internal void PlayCatalogAll() => PlayCatalogItem(catalogShown.FirstOrDefault(NeuroCatalogPlayback.IsPlayable));

    internal async void PlayCatalogItem(NeuroCatalogItem? first)
    {
        if (!open || !ShowCatalog || selecting || first == null) return;
        var selection = catalogShown;
        int position = first.Index - 1;
        if ((uint)position >= (uint)selection.Length || !ReferenceEquals(selection[position], first)) return;
        if (!NeuroCatalogPlayback.IsPlayable(first)) { OpenCatalogSong(first.Song); return; }
        using var request = new CancellationTokenSource();
        var token = request.Token;
        preparing = request;
        selecting = true;
        all.IsEnabled = false;
        Func<bool>? commit = null;
        bool failed = false;
        try {
            commit = await Task.Run(() => {
                var tracks = new List<MusicTrack>(selection.Length);
                string? target = null;
                foreach (var item in selection) {
                    token.ThrowIfCancellationRequested();
                    if (!NeuroCatalogPlayback.IsPlayable(item) || NeuroCatalogPlayback.TrackFor(item) is not { } track) continue;
                    if (ReferenceEquals(item, first)) target = track.Id;
                    tracks.Add(track);
                }
                // MusicRuntime owns identity checks and queue deduplication.
                token.ThrowIfCancellationRequested();
                return target == null ? null : ModMusic.MusicPrepareQueue(tracks, target);
            }, token).ConfigureAwait(false);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is not OutOfMemoryException) { failed = true; }
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() => {
            if (!ReferenceEquals(preparing, request)) return;
            preparing = null;
            try {
                if (!open || !ShowCatalog || !ReferenceEquals(selection, catalogShown)) return;
                if (failed) ModMain.Hint("读取曲库失败，请刷新曲库。", ModMain.HintType.Red);
                else if (commit?.Invoke() != true) ModMain.Hint("找不到该音频，请刷新曲库。", ModMain.HintType.Red);
            } catch (Exception error) when (error is not OutOfMemoryException) {
                ModMain.Hint("开始播放失败，请重试。", ModMain.HintType.Red);
            }
            finally {
                selecting = false;
                all.IsEnabled = open && (ShowCatalog ? localCount + onlineCount > 0 : shown.Length > 0);
            }
        });
    }
}
