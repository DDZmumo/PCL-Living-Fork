using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MeloongCore;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Presentation.Mods;
using NativePage = PCLLF.Presentation.Mods.LegacyModPage<PCL.LocalResourceFile, PCL.ResourceProject, PCL.ResourceVersion, PCL.MyLocalModItem, PCL.ModMinecraft.McInstance, PCL.ModNet.NetFile, PCL.MyIconButton, PCL.ModDependencyImpactView.Item>;

namespace PCL
{
    public partial class PageInstanceMod : IRefreshable
    {
        internal void SetLoadingCaption(string caption) => Load.Text = caption;
        internal void SetLoadingProgress(bool show) => Load.ShowProgress = show;

        public ConcurrentDictionary<string, MyLocalModItem> ModItems;
        public List<string> SelectedMods;
        public static List<string> UpdatingInstanceModFolders = new List<string>();
        private readonly NativePage Native;
        private string _displayedModFolder;
        private double _refreshOffset;
        private FormMain _keyOwner;
        private bool _rowsReleased;
        public PageInstanceMod()
        {
            __LfAttachOwnHandles();
            this.ModItems = new ConcurrentDictionary<string, MyLocalModItem>();
            this.SelectedMods = new List<string>();
            Native = new NativePage(CreateView(), LocalModPageRuntime.CreateHost(this)) { SortOrder = LocalResourceSortOrder.AddedNewest };
            this.InitializeComponent();
            Unloaded += (_, _) => {
                if (_keyOwner is { } window) window.KeyDown -= FrmMain_KeyDown;
                _keyOwner = null;
                _rowsReleased = true;
                Native.ReleaseRows();
                _pageMemory.Leave();
            };
            BtnHintRefresh.Click += (_, _) => RefreshModFiles();
            BtnSelectLock.Logo = ResourceLockArtwork.LockIcon;
            BtnSelectUnlock.Logo = ResourceLockArtwork.UnlockIcon;
            BtnSelectLock.Click += (_, _) => SetSelectedLock(true);
            BtnSelectUnlock.Click += (_, _) => SetSelectedLock(false);
            BtnFilterLocked.Check += (sender, user) => ChangeFilter((MyRadioButton)sender, user);
            BtnFilterDuplicate.Check += (sender, user) => ChangeFilter((MyRadioButton)sender,user);
            LocalResourceUi.InitializeSortButton(BtnSort, PanSortHeader, PanFilter, lastPlayed: false, () => SortMode, mode =>
            {
                Native.SortOrder = mode switch
                {
                    2 => LocalResourceSortOrder.AddedOldest,
                    5 => LocalResourceSortOrder.NameAscending,
                    6 => LocalResourceSortOrder.NameDescending,
                    _ => LocalResourceSortOrder.AddedNewest
                };
            });
        }

        private int SortMode => Native.SortOrder switch
        {
            LocalResourceSortOrder.AddedOldest => 2,
            LocalResourceSortOrder.NameAscending => 5,
            LocalResourceSortOrder.NameDescending => 6,
            _ => 1
        };

        private LegacyModPageView CreateView()
        {
            return new LegacyModPageView()
            {
                Root = new Func<FrameworkElement>(() => this),
                Back = new Func<FrameworkElement>(() => this.PanBack),
                Empty = new Func<FrameworkElement>(() => this.PanEmpty),
                ListBack = new Func<FrameworkElement>(() => this.PanListBack),
                List = new Func<Panel>(() => this.PanList),
                Search = new Func<string>(() => this.SearchBox.Text),
                SetSearch = new Action<string>(Value => this.SearchBox.Text = Value),
                SetSelectionText = new Action<string>(Value => this.LabSelect.Text = Value),
                ScrollHome = new Action(() => this.PanBack.ScrollToHome()),
                FocusBack = new Action(() => this.PanBack.Focus()),
                Filters = ReadFilterViews,
                ShowLockActions = (canLock, canUnlock) => {
                    BtnSelectLock.Visibility = canLock ? Visibility.Visible : Visibility.Collapsed;
                    BtnSelectUnlock.Visibility = canUnlock ? Visibility.Visible : Visibility.Collapsed;
                },
                EnableDisable = new Action<bool>(Value => this.BtnSelectDisable.IsEnabled = Value),
                EnableEnable = new Action<bool>(Value => this.BtnSelectEnable.IsEnabled = Value),
                EnableUpdate = new Action<bool>(Value => this.BtnSelectUpdate.IsEnabled = Value),
                EnableIndex = Value => this.BtnManageIndex.IsEnabled = Value, IndexText = Value => this.BtnManageIndex.Text = Value,
                SetEmptyTitle = Value => this.LabEmptyTitle.Text = Value, SetEmptyHint = Value => this.LabEmptyHint.Text = Value,
                SelectionBar = RefreshNativeSelectionBar
            };
        }

        internal void ApplyLoaderWarnings() => Native.ApplyLoaderWarnings();
        private void RebuildDependencyIndex() => Native.RebuildDependencyIndex();
        private ResourcePageFilter[] ReadFilterViews()
        {
            return new[]
            {
                new ResourcePageFilter(this.BtnFilterAll, 0, () => this.BtnFilterAll.Checked, Value => this.BtnFilterAll.Checked = Value, Value => this.BtnFilterAll.Text = Value),
                new ResourcePageFilter(this.BtnFilterEnabled, 1, () => this.BtnFilterEnabled.Checked, Value => this.BtnFilterEnabled.Checked = Value, Value => this.BtnFilterEnabled.Text = Value),
                new ResourcePageFilter(this.BtnFilterDisabled, 2, () => this.BtnFilterDisabled.Checked, Value => this.BtnFilterDisabled.Checked = Value, Value => this.BtnFilterDisabled.Text = Value),
                new ResourcePageFilter(this.BtnFilterCanUpdate, 3, () => this.BtnFilterCanUpdate.Checked, Value => this.BtnFilterCanUpdate.Checked = Value, Value => this.BtnFilterCanUpdate.Text = Value),
                new ResourcePageFilter(this.BtnFilterDuplicate, 4, () => this.BtnFilterDuplicate.Checked, Value => this.BtnFilterDuplicate.Checked = Value, Value => this.BtnFilterDuplicate.Text = Value),
                new ResourcePageFilter(this.BtnFilterLocked, 5, () => this.BtnFilterLocked.Checked, Value => this.BtnFilterLocked.Checked = Value, Value => this.BtnFilterLocked.Text = Value)
            };
        }

        private void RefreshNativeSelectionBar(int Count, ref int Previous, bool Animate)
        {
            LocalResourceUi.RefreshSelectionBar(this.CardSelect, this.TransSelect, Count, ref Previous, "Mod Sidebar", Animate);
        }

        protected override bool DetachSharedLoader => true;

        internal void InitializeNativeLoader()
        {
            LocalResourceUi.ApplySelectionIcons(this.BtnSelectUpdate, this.BtnSelectDelete, this.BtnSelectCancel);
            this.PageLoaderInit(this.Load, this.PanLoad, this.PanAllBack, (FrameworkElement)null, LocalResourceLoaders.LocalResourceLoader, (_) => LoadUIFromLoaderOutput(), AutoRun: false);
        }

        internal void BindMainKey()
        {
            if (_keyOwner != null || ModMain.FrmMain is not { } window) return;
            _keyOwner = window;
            window.KeyDown += FrmMain_KeyDown;
        }

        internal void AdjustFilterMargins()
        {
            foreach (MyRadioButton Button in this.PanFilter.Children)
                Button.LabText.Margin = new Thickness(-2, 0d, 8d, 0d);
        }

        internal MyLocalModItem CreateItem(LocalResourceFile Entry, bool Selected)
        {
            return new MyLocalModItem()
            {
                SnapsToDevicePixels = true,
                Entry = Entry,
                ButtonHandler = McModContent,
                Checked = Selected
            };
        }

        internal void BindRowEvents(MyLocalModItem Item)
        {
            Item.Changed += (Sender, Args) => this.CheckChanged((MyLocalModItem)Sender, Args);
            Item.Click += (Sender, Args) =>
            {
                var Row = (MyLocalModItem)Sender;
                Row.Checked = !Row.Checked;
            };
            Item.MouseRightButtonUp += this.Info_Click;
        }

        private readonly PCLCS.PageMemoryScope _pageMemory = new();
        public void PageOther_Loaded()
        {
            _pageMemory.Enter();
            BindMainKey();
            bool rebuild = _rowsReleased;
            _rowsReleased = false;
            Native.Loaded();
            bool hideUpdates = Settings.Get<bool>("UiHiddenFunctionModUpdate");
            BtnSelectUpdate.Visibility = hideUpdates ? Visibility.Collapsed : Visibility.Visible;
            if (hideUpdates && Filter == FilterType.CanUpdate) Filter = FilterType.All;
            if (rebuild && ModItems.Count == 0 && LocalResourceLoaders.LocalResourceLoader.State == ModBase.LoadState.Finished)
                LoadUIFromLoaderOutput();
            foreach (MyLocalModItem item in ModItems.Values) item.Controller.RefreshFavorite();
            Native.RefreshUI();
        }

        public void ReloadModList(bool ForceReload = false)
        {
            Native.ReloadModList(ForceReload);
        }

        private void RefreshSelf()
        {
            Refresh();
        }

        void IRefreshable.Refresh() => RefreshSelf();
        public static void Refresh()
        {
            NativePage.Refresh(LocalModPageRuntime.CreateHost(null));
        }

        private void LoaderInit()
        {
            Native.Initialize();
        }

        private void Load_Click(object sender, MouseButtonEventArgs e)
        {
            Native.LoadClick();
        }

        public bool LoaderRun(ModLoader.LoaderFolderRunType Type)
        {
            if (Type == ModLoader.LoaderFolderRunType.ForceRun && IsLoaded)
                _refreshOffset = PanBack.VerticalOffset;
            return Native.RunLoader((int)Type);
        }

        private void RefreshModFiles()
        {
            if (PageInstanceLeft.Instance is null || LocalResourceLoaders.LocalResourceLoader.State == ModBase.LoadState.Loading) return;
            LoaderRun(ModLoader.LoaderFolderRunType.ForceRun);
        }

        private void LoadUIFromLoaderOutput()
        {
            if (_rowsReleased) return;
            var loader = LocalResourceLoaders.LocalResourceLoader;
            if (PageInstanceLeft.Instance is not { } instance ||
                !PathUtils.IsSame(loader.Input, System.IO.Path.Combine(instance.PathIndie, "mods"))) return;
            bool sameFolder = PathUtils.IsSame(_displayedModFolder, loader.Input);
            _displayedModFolder = loader.Input;
            if (sameFolder) Native.RefreshFromOutput();
            else Native.LoadUI();
            if (sameFolder && _refreshOffset > 0) PanBack.ScrollToVerticalOffset(_refreshOffset);
            _refreshOffset = 0;
        }

        private void McModContent(MyLocalModItem sender, EventArgs e)
        {
            Native.ItemContent(sender);
        }

        private void SetSelectedLock(bool locked)
        {
            if (!Native.SetSelectedLock(locked)) return;
            foreach (string path in SelectedMods)
                if (ModItems.TryGetValue(path, out var row)) row.Refresh();
            RefreshUI();
        }

        internal bool ToggleUpdateLock(MyLocalModItem row)
        {
            if (!Native.ToggleUpdateLock(row.Entry)) return false;
            row.Refresh();
            RefreshUI();
            return true;
        }

        public void RefreshUI()
        {
            Native.RefreshUI();
        }

        public void RefreshBars()
        {
            Native.RefreshBars();
        }

        private void BtnManageOpen_Click(object sender, EventArgs e)
        {
            Native.OpenFolder();
        }

        private void BtnManageSelectAll_Click(object sender, MouseButtonEventArgs e)
        {
            Native.SelectAll();
        }

        private void BtnManageInstall_Click(object sender, MouseButtonEventArgs e)
        {
            Native.InstallClick();
        }

        public static bool InstallMods(IEnumerable<string> FilePathList)
        {
            return NativePage.Install(LocalModPageRuntime.CreateHost(null), FilePathList, false);
        }

        private void BtnManageDownload_Click(object sender, MouseButtonEventArgs e)
        {
            Native.Download();
        }

        public void CheckChanged(MyLocalModItem sender, ModBase.RouteEventArgs e)
        {
            Native.CheckChanged(sender);
        }

        private void UnselectedAllWithAnimation()
        {
            Native.UnselectAnimated();
        }

        private void FrmMain_KeyDown(object sender, KeyEventArgs e)
        {
            Native.MainKey(e);
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Native.SearchKey(e);
        }

        public FilterType Filter
        {
            get
            {
                return (FilterType)(int)Native.Filter;
            }

            set
            {
                Native.Filter = (LegacyModFilter)(int)value;
            }
        }

        public enum FilterType : int
        {
            All = 0,
            Enabled = 1,
            Disabled = 2,
            CanUpdate = 3,
            Duplicate = 4,
            Locked = 5
        }


        private void ChangeFilter(MyRadioButton sender, bool raiseByMouse)
        {
            Native.FilterChanged(Conversions.ToInteger(sender.Tag));
        }

        private void BtnSelectED_Click(MyIconTextButton sender, ModBase.RouteEventArgs e)
        {
            Native.SelectED(!sender.Equals(this.BtnSelectDisable));
        }

        private void BtnSelectUpdate_Click()
        {
            Native.UpdateSelected();
        }

        public void UpdateMods(IEnumerable<LocalResourceFile> ModList)
        {
            Native.UpdateMods(ModList, false);
        }

        private void BtnSelectDelete_Click()
        {
            Native.DeleteSelected();
        }

        private void BtnSelectCancel_Click()
        {
            Native.CancelSelection();
        }

        public void Info_Click(object sender, EventArgs e)
        {
            Native.Info(sender);
        }

        public void Open_Click(MyIconButton sender, EventArgs e)
        {
            Native.OpenSender(sender);
        }

        public void Delete_Click(MyIconButton sender, EventArgs e)
        {
            Native.DeleteItem((MyLocalModItem)sender.Tag);
        }

        public void ED_Click(MyIconButton sender, EventArgs e)
        {
            Native.ToggleItem((MyLocalModItem)sender.Tag);
        }

        public bool IsSearching
        {
            get
            {
                return Native.IsSearching;
            }
        }

        public void SearchRun()
        {
            Native.SearchRun();
        }
    }
}
