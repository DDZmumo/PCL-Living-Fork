using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPageView {
    public Func<ItemsControl?> List = null!;
    public Action? BeforeReload;
}

// LF PageInstanceMod.xaml.vb f4aa0fae62c3ee8af24c81e61844c8fdd13c8983;
// PCL baseline 5ef81e490ae46b1100d61e33d0183094c7a80ca8; LF LICENCE.
// Fixed CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 Pages/PageInstance/
// PageInstanceCompResource.xaml.cs reviewed (Apache LICENSE / original PCL LICENCE).
// Its expanded component store, dependency policy/localization are not imported.
public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact>
    where TMod : LocalResourceFileData<TProject,TVersion> where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData
    where TItem : FrameworkElement where TInstance : class where TDownload : class where TButton : FrameworkElement where TImpact : ModDependencyImpactItemData {
    private readonly LegacyModPageView view;
    private readonly LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host;
    private bool loaded;
    private int dependencyChecking,bottomCount;
    public int PageSize { get; private set; } = 30;
    private IReadOnlyList<TMod> filteredMods = [];
    private int pageIndex;
    private int PageCount => Math.Max(1, (filteredMods.Count + PageSize - 1) / PageSize);
    public event Action<int, int>? PageChanged;
    private const string EmptyTitleDefault = "尚未安装 Mod";
    private const string EmptyHintDefault = "你可以下载新的 Mod，或者从已经下载好的文件安装 Mod。\r\n如果你已经安装了 Mod，可能是版本隔离设置有误，请在设置中调整版本隔离选项。";
    // Test-visible rebuild counter: only a successful ReloadModList or a complete
    // LoadUI rebuild increments it; favorite toggles must leave it unchanged.
    public int ListRebuildSerial {get;private set;}
    public LegacyModPage(LegacyModPageView view,LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host){this.view=view;this.host=host;}
    public void Loaded() {
        host.ApplyMode();
        bool returningFromDetails = host.LastWasDetails();
        host.ChangeAnimationControl(1);
        try {
            if (!returningFromDetails) {
                ResetPage();
                view.ScrollHome();
                ChangeAllSelected(false);
            }
            ReloadModList();
            ApplyLoaderWarnings();
        } finally { host.ChangeAnimationControl(-1); }
        if (loaded) return;
        loaded = true;
        host.BindMainKey();
        host.AdjustFilterMargins();
    }
    public void ReloadModList(bool ForceReload=false){if(!host.LoaderRun(ForceReload?1:0))return;ListRebuildSerial++;Logger.Info("已刷新 Mod 列表");}
    public static void Refresh(LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host){
        try{host.ClearProjectCache();host.ClearVersionCache();LocalModCacheSync.Clear(host.TempPath()+@"Cache\LocalMod.json");Logger.Info("由于点击刷新按钮，清理本地 Mod 信息缓存");}catch(Exception error){Logger.Warn(error,"强制刷新时清理本地 Mod 信息缓存失败");}
        host.ReloadCurrent(true);host.SelectModPage();host.Hint("正在刷新……",0,false);
    }
    public void Initialize()=>host.InitializeLoader();
    public void LoadClick(){if(host.LoaderState()==3)host.LoaderRun(1);}
    // Keep navigation state, but release the visual rows and their icon/data references.
    public void ReleaseRows() {
        CancelPendingFileAction();
        view.List()?.Items.Clear();
        host.Items().Clear();
        searchResult = null;
        duplicateFiles.Clear();
        filteredMods = [];
    }

    public void LoadUI() => LoadOutput(false);
    public void RefreshFromOutput() => LoadOutput(true);
    private void LoadOutput(bool preserveView){
        try{
            view.Back().Visibility = host.Output()?.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!preserveView) {
                ResetPage();
                searchResult = null;
                view.SetSearch("");
                Filter = LegacyModFilter.All;
            }
            else {
                view.BeforeReload?.Invoke();
                UpdateSearchResult();
            }
            RefreshUI();
            ListRebuildSerial++;
        }catch(Exception error){Logger.Error(error,"加载 Mod 列表 UI 失败");}
    }
    private TItem MakeItem(TMod entry) {
        host.ChangeAnimationControl(1);
        try {
            TItem item = host.NewItem(entry, host.Selected().Contains(entry.StorageKey));
            host.BindRowEvents(item);
            if (host.Instance() is { } target) host.RefreshLoaderWarning(item, target);
            return item;
        } finally { host.ChangeAnimationControl(-1); }
    }
    public void RefreshUI() {
        if (view.List() is not { } list) return;
        RefreshDuplicates();
        filteredMods = LocalResourceSort.Order(Current.Where(CanPassFilter), sortOrder, mod => mod.File);
        var visible = filteredMods.Select(mod => mod.StorageKey).ToHashSet(StringComparer.Ordinal);
        host.SetSelected(host.Selected().Where(visible.Contains).ToList());
        pageIndex = Math.Min(pageIndex, PageCount - 1);
        RenderPage(list);
        bool empty = !(host.Output()?.Any() ?? false);
        view.Empty().Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) {
            view.SetEmptyTitle(EmptyTitleDefault);
            view.SetEmptyHint(EmptyHintDefault);
        }
        RefreshBars(refreshDuplicates: false);
    }

    partial void ResetPage() {
        if (pageIndex != 0) view.ScrollHome();
        pageIndex = 0;
    }

    public void MovePage(int change) => GoToPage(pageIndex + change);

    public void GoToPage(int index) {
        int next = Math.Clamp(index, 0, PageCount - 1);
        if (next == pageIndex || view.List() is not { } list) return;
        pageIndex = next;
        RenderPage(list);
        view.ScrollHome();
        RefreshSelectionBar();
    }

    public void ShowPageContaining(string path) {
        for (int index = 0; index < filteredMods.Count; index++) {
            if (!Same(filteredMods[index].StorageKey, path)) continue;
            GoToPage(index / PageSize);
            return;
        }
    }

    public void ResizePage(int size) {
        if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        if (size == PageSize) return;
        PageSize = size;
        pageIndex = 0;
        if (filteredMods.Count == 0 || view.List() is not { } list) return;
        RenderPage(list);
        view.ScrollHome();
        RefreshSelectionBar();
    }

    private void RenderPage(ItemsControl list) {
        var visible = filteredMods.Skip(pageIndex * PageSize).Take(PageSize).ToArray();
        var keys = visible.Select(mod => mod.StorageKey).ToHashSet(StringComparer.Ordinal);
        var selected = host.Selected().ToHashSet(StringComparer.Ordinal);
        var items = host.Items();
        foreach (string key in items.Keys)
            if (!keys.Contains(key)) items.TryRemove(key, out _);
        host.ChangeAnimationControl(1);
        try {
            var rows = new List<TItem>(visible.Length);
            foreach (TMod mod in visible) {
                string path = mod.StorageKey;
                if (!items.TryGetValue(path, out TItem? row))
                    items[path] = row = MakeItem(mod);
                else if (!ReferenceEquals(host.Entry(row), mod)) {
                    host.BindUpdate(mod, row);
                    if (host.Instance() is { } target) host.RefreshLoaderWarning(row, target);
                }
                host.SetChecked(row, selected.Contains(path));
                rows.Add(row);
            }
            // Keep unchanged rows attached across a file rescan, including the hovered/focused row.
            if (!list.Items.Cast<object>().SequenceEqual(rows, ReferenceEqualityComparer.Instance)) {
                var retained = new HashSet<TItem>(rows, ReferenceEqualityComparer.Instance);
                for (int i = list.Items.Count - 1; i >= 0; --i)
                    if (!retained.Contains((TItem)list.Items[i])) list.Items.RemoveAt(i);
                for (int i = 0; i < rows.Count; ++i) {
                    if (i < list.Items.Count && ReferenceEquals(list.Items[i], rows[i])) continue;
                    if (list.Items.Contains(rows[i])) list.Items.Remove(rows[i]);
                    list.Items.Insert(i, rows[i]);
                }
            }
            list.Visibility = visible.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        } finally {
            host.ChangeAnimationControl(-1);
        }
        PageChanged?.Invoke(pageIndex + 1, PageCount);
    }
    public void SelectAll()=>ChangeAllSelected(host.Selected().Count<filteredMods.Count);
    public void Download(){if(PCLCS.PackGuard.ReadPolicy() is { } policy ?
        policy.Locked(PCLCS.PackFeature.Mods) || policy.Locked(PCLCS.PackFeature.Download) : host.ModpackMode())return;host.NavigateDownload(host.Instance()!,view.Search());}
    private void ChangeAllSelected(bool value) {
        host.SetSelected(value ? filteredMods.Select(mod => mod.StorageKey).ToList() : []);
        host.ChangeAnimationControl(1);
        try {
            foreach (TItem row in host.Items().Values) host.SetChecked(row, value);
        } finally { host.ChangeAnimationControl(-1); }
        RefreshSelectionBar();
    }
    private void RefreshToggledMods(IEnumerable<TMod> replacements) {
        // Keep the current page. RenderPage materializes only the rows still in view.
        UpdateSearchResult();
        RefreshUI();
    }
}
