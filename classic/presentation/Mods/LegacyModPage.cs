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
    public Func<Panel?> List = null!;
    public Func<FrameworkElement> ListBack = null!;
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
    private const string EmptyTitleDefault = "尚未安装 Mod";
    private const string EmptyHintDefault = "你可以下载新的 Mod，或者从已经下载好的文件安装 Mod。\r\n如果你已经安装了 Mod，可能是版本隔离设置有误，请在设置中调整版本隔离选项。";
    // Test-visible rebuild counter: only a successful ReloadModList or a complete
    // LoadUI rebuild increments it; favorite toggles must leave it unchanged.
    public int ListRebuildSerial {get;private set;}
    public LegacyModPage(LegacyModPageView view,LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host){this.view=view;this.host=host;}
    public void Loaded(){host.ApplyMode();if(!host.LastWasDetails())view.ScrollHome();host.ChangeAnimationControl(1);host.Selected().Clear();ReloadModList();ApplyLoaderWarnings();ChangeAllSelected(false);host.ChangeAnimationControl(-1);if(loaded)return;loaded=true;host.BindMainKey();host.AdjustFilterMargins();}
    public void ReloadModList(bool ForceReload=false){if(!host.LoaderRun(ForceReload?1:0))return;ListRebuildSerial++;Logger.Info("已刷新 Mod 列表");Filter=LegacyModFilter.All;view.ScrollHome();view.SetSearch("");}
    public static void Refresh(LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host){
        try{host.ClearProjectCache();host.ClearVersionCache();LocalModCacheSync.Clear(host.TempPath()+@"Cache\LocalMod.json");Logger.Info("由于点击刷新按钮，清理本地 Mod 信息缓存");}catch(Exception error){Logger.Warn(error,"强制刷新时清理本地 Mod 信息缓存失败");}
        host.ReloadCurrent(true);host.SelectModPage();host.Hint("正在刷新……",0,false);
    }
    public void Initialize()=>host.InitializeLoader();
    public void LoadClick(){if(host.LoaderState()==3)host.LoaderRun(1);}
    // Keep navigation state, but release the visual rows and their icon/data references.
    public void ReleaseRows() {
        CancelPendingFileAction();
        view.List()?.Children.Clear();
        host.Items().Clear();
        searchResult = null;
        duplicateFiles.Clear();
    }

    public void LoadUI() => LoadOutput(preserveView: false);
    public void RefreshFromOutput() => LoadOutput(preserveView: true);
    private void LoadOutput(bool preserveView){
        try{
            var entries = host.Output()!;
            bool hasMods = entries.Count > 0;
            view.Back().Visibility = hasMods ? Visibility.Visible : Visibility.Collapsed;
            view.Empty().Visibility = hasMods ? Visibility.Collapsed : Visibility.Visible;
            if (!hasMods) { view.SetEmptyTitle(EmptyTitleDefault); view.SetEmptyHint(EmptyHintDefault); }
            host.Items().Clear();
            foreach (TMod entry in entries) host.Items()[entry.StorageKey] = MakeItem(entry);
            host.Selected().RemoveAll(key => !host.Items().ContainsKey(key));
            if (preserveView) SearchRun();
            else { Filter=LegacyModFilter.All;view.SetSearch("");RefreshUI(); }
            ListRebuildSerial++;
        }catch(Exception error){Logger.Error(error,"加载 Mod 列表 UI 失败");}
    }
    private TItem MakeItem(TMod entry) {
        host.ChangeAnimationControl(1);
        try {
            var item = host.NewItem(entry, host.Selected().Contains(entry.StorageKey));
            host.BindUpdate(entry, item);
            if (host.Instance() is { } target) host.RefreshLoaderWarning(item, target);
            return item;
        } finally { host.ChangeAnimationControl(-1); }
    }
    public void RefreshUI() {
        if (view.List() is not { } list) return;
        RefreshDuplicates();
        var showing = LocalResourceSort.Order(Current.Where(CanPassFilter), sortOrder, mod => mod.File);
        var visible = showing.Select(mod => mod.StorageKey).ToHashSet(StringComparer.Ordinal);
        host.SetSelected(host.Selected().Where(visible.Contains).ToList());
        var selected = host.Selected().ToHashSet(StringComparer.Ordinal);
        host.ChangeAnimationControl(1);
        try {
            // A toggle can remove the final row from this filter without emptying the folder.
            list.Children.Clear();
            foreach (TMod mod in showing) {
                if (!host.Items().TryGetValue(mod.StorageKey, out TItem? item)) continue;
                host.SetChecked(item, selected.Contains(mod.StorageKey));
                list.Children.Add(item);
            }
            list.Visibility = showing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool empty = !(host.Output()?.Any() ?? false);
            view.Empty().Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (empty) {
                view.SetEmptyTitle(EmptyTitleDefault);
                view.SetEmptyHint(EmptyHintDefault);
            }
        } finally { host.ChangeAnimationControl(-1); }
        RefreshBars(refreshDuplicates: false);
    }
    public void SelectAll()=>ChangeAllSelected(host.Selected().Count<view.List()!.Children.Count);
    public void Download(){if(host.ModpackMode())return;host.NavigateDownload(host.Instance()!,view.Search());}
    private void ChangeAllSelected(bool value) {
        var panel = view.List();
        var selected = host.Selected();
        host.ChangeAnimationControl(1);
        try {
            selected.Clear();
            foreach (TItem item in host.Items().Values) {
                bool check = value && panel is not null && ReferenceEquals(item.Parent, panel);
                host.SetChecked(item, check);
                if (check) selected.Add(host.Entry(item).StorageKey);
            }
        } finally { host.ChangeAnimationControl(-1); }
        RefreshSelectionBar();
    }
    private void RefreshToggledMods(IEnumerable<TMod> replacements) {
        // The classic panel keeps a row even when the current filter hides it.
        var items = host.Items();
        foreach (TMod mod in replacements) {
            if (!items.TryGetValue(mod.StorageKey, out var row) || !ReferenceEquals(host.Entry(row), mod))
                items[mod.StorageKey] = MakeItem(mod);
        }
        SearchRun();
    }
    partial void PrepareRowActions(TItem item) => host.BindRowEvents(item);
    partial void SetSelectionMargin(bool selected) =>
        view.ListBack().Margin = new Thickness(0, 0, 0, selected ? 95 : 15);
}
