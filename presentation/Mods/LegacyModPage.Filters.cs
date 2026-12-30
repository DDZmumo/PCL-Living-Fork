// Shared behavior of the two LF PageInstanceMod.xaml.vb adapters.
// Original PCL baseline 5ef81e490ae46b1100d61e33d0183094c7a80ca8, under the repository LICENCE.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> {
    private LegacyModFilter filter;
    private HashSet<string> duplicateFiles = new(StringComparer.OrdinalIgnoreCase);
    private void RefreshDuplicates() {
        duplicateFiles = ModDuplicateRules.Find((host.Output() ?? new List<TMod>()).Select(mod => new ModFileIdentity {
            Path = mod.StorageKey, RootIds = mod.DeclaredModIds,
            ProjectKey = mod.Project is { Id: { Length: > 0 } } project && (project.Platform == ResourcePlatforms.Modrinth || project.Platform == ResourcePlatforms.CurseForge)
                ? ResourceProjectKey.Get(project.Platform,project.Id) : null
        }));
    }
    private LocalResourceSortOrder sortOrder;
    private List<TMod>? searchResult;

    partial void ResetPage();
    partial void SetSelectionMargin(bool selected);

    public bool IsSearching => !string.IsNullOrWhiteSpace(view.Search());
    private IEnumerable<TMod> Current =>
        ((IsSearching ? searchResult : host.Output()) ?? []).DistinctBy(mod => mod.StorageKey, StringComparer.Ordinal);

    public LocalResourceSortOrder SortOrder {
        get => sortOrder;
        set {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (sortOrder == value) return;
            sortOrder = value;
            ResetPage();
            RefreshUI();
        }
    }

    public void SortChanged(int value) {
        if (value >= 0) SortOrder = (LocalResourceSortOrder)value;
    }

    public LegacyModFilter Filter {
        get => filter;
        set {
            if (filter == value || !Enum.IsDefined(value)) return;
            var filters = view.Filters();
            if ((int)value >= filters.Length) return;
            filter = value;
            filters[(int)value].Checked = true;
            ResetPage();
            RefreshUI();
        }
    }

    public void FilterChanged(int value) {
        Filter = Enum.IsDefined((LegacyModFilter)value) && value < view.Filters().Length
            ? (LegacyModFilter)value : LegacyModFilter.All;
    }

    private bool CanPassFilter(TMod mod) => Filter switch {
        LegacyModFilter.All => true,
        LegacyModFilter.Enabled => mod.IsEnabled,
        LegacyModFilter.Disabled => !mod.IsEnabled,
        LegacyModFilter.CanUpdate => mod.HasUpdate,
        LegacyModFilter.Duplicate => duplicateFiles.Contains(mod.StorageKey),
        LegacyModFilter.Locked => mod.UpdateLocked,
        _ => false
    };

    public void RefreshBars() => RefreshBars(refreshDuplicates: true);

    private void RefreshBars(bool refreshDuplicates) {
        if (refreshDuplicates) RefreshDuplicates();
        var filters = view.Filters();
        int total = 0, enabled = 0, updates = 0, locked = 0, duplicates = 0;
        // Current is a distinct iterator. Enumerating it per badge would rebuild
        // a path set and repeat lock reads for every refresh.
        foreach (var mod in Current) {
            total++;
            if (mod.IsEnabled) enabled++;
            if (duplicateFiles.Contains(mod.StorageKey)) duplicates++;
            var status = mod.ReadUpdateStatus();
            if (status.Locked) locked++;
            if (status.HasUpdate) updates++;
        }
        filters[0].Text = LauncherText.Get(IsSearching ? "搜索结果" : "全部") + $" ({total})";
        Set(LegacyModFilter.Enabled, "启用 ({0})", enabled, enabled > 0 && enabled < total);
        Set(LegacyModFilter.Disabled, "禁用 ({0})", total - enabled, total > enabled);
        Set(LegacyModFilter.CanUpdate, "可更新 ({0})", updates, updates > 0);
        Set(LegacyModFilter.Duplicate, "重复 ({0})", duplicates, duplicates > 0);
        Set(LegacyModFilter.Locked, "已锁定 ({0})", locked, locked > 0);
        RefreshSelectionBar();

        void Set(LegacyModFilter kind, string template, int count, bool visible) {
            if ((int)kind >= filters.Length) return;
            var control = filters[(int)kind];
            control.Text = LauncherText.Format(template, count);
            control.Visibility = visible || Filter == kind ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void CheckChanged(TItem item) {
        if (host.AnimationControl() != 0) return;
        var selected = host.Selected();
        string key = host.Entry(item).StorageKey;
        if (!host.Checked(item)) selected.Remove(key);
        else if (!selected.Contains(key)) selected.Add(key);
        RefreshSelectionBar();
    }

    private void RefreshSelectionBar() {
        var selected = host.Selected();
        int count = selected.Count;
        if (count > 0) {
            view.SetSelectionText(LauncherText.Format("已选择 {0} 个文件", count));
            var paths = selected.ToHashSet(StringComparer.Ordinal);
            bool hasUpdate = false, hasEnabled = false, hasDisabled = false;
            foreach (var mod in host.Output() ?? []) {
                if (!paths.Contains(mod.StorageKey)) continue;
                hasUpdate |= mod.HasUpdate;
                if (mod.IsEnabled) hasEnabled = true;
                else hasDisabled = true;
                if (hasUpdate && hasEnabled && hasDisabled) break;
            }
            view.EnableDisable(hasEnabled);
            view.EnableEnable(hasDisabled);
            view.EnableUpdate(hasUpdate);
        }
        SetSelectionMargin(count > 0);
        RefreshLockActions();
        view.SelectionBar(count, ref bottomCount, view.Root().IsLoaded && host.AnimationControl() == 0);
    }

    public void UpdateSelected() {
        var paths = host.Selected().ToHashSet(StringComparer.Ordinal);
        var updates = (host.Output() ?? []).Where(mod => paths.Contains(mod.StorageKey) && mod.HasUpdate).ToList();
        if (updates.Count == 0 || !host.ConfirmMode(LauncherText.Get("更新 Mod"))) return;
        UpdateMods(updates, true);
        ChangeAllSelected(false);
    }

    public void CancelSelection() => ChangeAllSelected(false);

    public void UnselectAnimated() {
        int old = host.AnimationControl();
        host.SetAnimationControl(0);
        try { ChangeAllSelected(false); }
        finally { host.SetAnimationControl(old); }
    }

    public void MainKey(KeyEventArgs e) {
        if (host.IsCurrentPage() && host.CtrlDown() && e.Key == Key.A) ChangeAllSelected(true);
    }

    public void SearchKey(KeyEventArgs e) {
        if (view.Search().Length == 0 && host.CtrlDown() && e.Key == Key.A) view.FocusBack();
    }

    private sealed class Source(string? text, double weight) : ILegacyBaseSearchSource {
        public string[] Aliases { get; } = [text!];
        public double Weight { get; } = weight;
    }

    private sealed class SearchItem(TMod mod) : ILegacyBaseSearchEntry<Source> {
        public TMod Item { get; } = mod;
        public List<Source> Sources { get; } = new(4);
        public double Similarity { get; set; }
        public bool AbsoluteRight { get; set; }
    }

    public void SearchRun() {
        ResetPage();
        UpdateSearchResult();
        RefreshUI();
    }

    private void UpdateSearchResult() {
        string text = view.Search();
        if (string.IsNullOrWhiteSpace(text)) { searchResult = null; return; }
        var output = host.Output();
        var query = new List<SearchItem>(output?.Count ?? 0);
        foreach (var mod in output ?? []) {
            var item = new SearchItem(mod);
            item.Sources.Add(new(mod.Display, 1));
            item.Sources.Add(new(mod.File.Name, 1));
            if (mod.Version is not null) item.Sources.Add(new(mod.Version, .2));
            if (!string.IsNullOrEmpty(mod.Description)) item.Sources.Add(new(mod.Description, .4));
            if (mod.Project is { } project) {
                if (!Same(project.RawName, mod.Display)) item.Sources.Add(new(project.RawName, 1));
                if (!Same(project.TranslatedName, project.RawName)) item.Sources.Add(new(project.TranslatedName, 1));
                if (!Same(project.Description, mod.Description)) item.Sources.Add(new(project.Description, .4));
                item.Sources.Add(new(string.Concat(project.Tags), .2));
            }
            query.Add(item);
        }
        searchResult = LegacyBaseSearch.Search<SearchItem, Source>(query, text, 6, .35).Select(item => item.Item).ToList();

    }

    private static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.Ordinal);
}
