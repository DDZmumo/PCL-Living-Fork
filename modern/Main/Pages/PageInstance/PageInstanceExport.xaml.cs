using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using global::System.Windows.Documents;
using System.Windows.Documents;
using System.Windows.Automation;
using System.Windows.Input;
using global::System.Windows.Media;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using MeloongCore;
using MeloongCore.Extensions;
using MeloongCore.Wpf;
using MeloongCore.Wpf.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using ExportController = global::PCLCS.ModpackExportPageController<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::System.Windows.Controls.CheckBox, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion, global::PCL.ModLoader.LoaderCombo<global::System.String>>;
using ExportPipeline = global::PCLCS.ModpackExportPipeline<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion>;
using ExportRequest = global::PCLCS.ModpackExportRequest<global::PCL.ModMinecraft.McInstance>;
using ThrottleDebounce;

namespace PCL
{
    public class ExportOption : global::PCLCS.ModpackExportOptionData
    {
    }

    public partial class PageInstanceExport : global::PCL.IRefreshable
    {
        private TextBlock _nameHint, _versionHint;
        private GlassExportGroups _groups;
        private global::System.String CurrentInstance;
        private global::System.String[] SubOptionBlackList;
        private global::System.Collections.Generic.List<global::System.String> _RulesOverrides;
        private global::System.Collections.Generic.List<global::System.String> ExtraFiles;
        private global::System.String ConfigPackPath;
        private const global::System.String Sperator = "==============================================================";
        private global::PCLCS.ModpackExportPageController<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::System.Windows.Controls.CheckBox, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion, global::PCL.ModLoader.LoaderCombo<global::System.String>> PageController;
        private readonly global::PCLCS.ModpackExportPipeline<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion> Pipeline;
        private global::PCLCS.ModpackExportPageController<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::System.Windows.Controls.CheckBox, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion, global::PCL.ModLoader.LoaderCombo<global::System.String>> Controller
        {
            get
            {
                if (this.IsMmcExport) throw new global::System.InvalidOperationException("MMC 导出必须使用专用后端。");
                if (this.PageController is null)
                    this.PageController = new global::PCLCS.ModpackExportPageController<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::System.Windows.Controls.CheckBox, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion, global::PCL.ModLoader.LoaderCombo<global::System.String>>(this.CreateView(), this.CreateState(), this.CreateHost());
                return this.PageController;
            }
        }

        // Keep a normalized snapshot, never the user's file path or an open decoder.
        private byte[] _packIconPng;

        private void UseInstanceIcon()
        {
            _packIconPng = null;
            PackIconPreview.Source = GlassShellRuntime.LoadInstanceIcon(ExportOwner?.Logo, ExportOwner?.PathVersion)
                ?? GlassShellRuntime.LoadInstanceIcon(ModBase.PathImage + "Blocks/Grass.png");
            BtnResetPackIcon.Visibility = Visibility.Collapsed;
        }

        private void ResetPackIcon(object sender, RoutedEventArgs args) => UseInstanceIcon();

        private void PickPackIcon(object sender, RoutedEventArgs args)
        {
            string file = MeloongCore.Wpf.Dialogs.SelectFile(LauncherText.Get("选择整合包图标"), false, "",
                new[] { (new[] { "png", "jpg", "jpeg", "bmp" }, LauncherText.Get("图片文件")) }).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(file)) return;
            try { SetPackIcon(file); }
            catch (Exception error) {
                MeloongCore.Logger.Warn(error, "读取整合包图标失败");
                ModMain.Hint(LauncherText.Get("无法读取整合包图标，请选择有效的 PNG、JPEG 或 BMP 图片。"), ModMain.HintType.Red);
            }
        }

        internal void SetPackIcon(string file)
        {
            var (bitmap, png) = ExportVisuals.DecodeIcon(file);
            _packIconPng = png;
            PackIconPreview.Source = bitmap;
            BtnResetPackIcon.Visibility = Visibility.Visible;
        }

        private void EditPackPolicy(object sender, System.Windows.RoutedEventArgs args)
        {
            if (!IsMmcExport) Controller.EditPolicy();
        }

        public PageInstanceExport() : this(global::PCL.LauncherInstanceContext.Instance, false, global::System.Guid.Empty)
        {
        }

        internal PageInstanceExport(global::PCL.ModMinecraft.McInstance owner, global::System.Guid expectedInstanceId = default)
            : this(owner, true, expectedInstanceId)
        {
        }

        private PageInstanceExport(global::PCL.ModMinecraft.McInstance owner, global::System.Boolean managed, global::System.Guid expectedInstanceId)
        {
            this.CaptureExportOwner(owner, managed, expectedInstanceId);
            this.CurrentInstance = "";
            this.SubOptionBlackList = new[]
            {
                "Quark Programmer Art.zip",
                "+ EuphoriaPatches_",
                "PCL2 Skin.zip"
            };
            this._RulesOverrides = (global::System.Collections.Generic.List<global::System.String>)null;
            this.ExtraFiles = (global::System.Collections.Generic.List<global::System.String>)null;
            this.ConfigPackPath = (global::System.String)null;
            if (!this.IsMmcExport)
                this.Pipeline = new global::PCLCS.ModpackExportPipeline<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion>(global::PCL.PageInstanceExport.CreatePipelineHost());
            InitializeComponent();
            GlassDialogControls.Callout(HintJava);
            if (!IsMmcExport) _groups = new GlassExportGroups(PanOptions);
            GlassPageLayout.PreserveRowSize(IdentityFields);
            GlassPageLayout.PreserveCard(ExportBar);
            // The action bar stays outside the scroll viewport and follows the card column,
            // including when a vertical scrollbar appears or the window is resized.
            CardOptions.SizeChanged += (_, e) => {
                if (e.WidthChanged) ExportBar.Width = Math.Max(0, e.NewSize.Width - 48);
            };
            ExportGlyph.Data = Geometry.Parse(InstanceSidebarIcons.Export);
            AutomationProperties.SetName(BtnExport, ExportCaption.Text);
            UseInstanceIcon();
            AttachScroll(PanBack);
            _nameHint = AttachPlaceholder(TextExportName, "");
            _versionHint = AttachPlaceholder(TextExportVersion, "");
            TextExportName.TextChanged += (_, _) => UpdateExportPreview();
            TextExportVersion.TextChanged += (_, _) => UpdateExportPreview();
            Loaded += (_, _) => { PageInstanceExport_Loaded(); RefreshJavaInfo(); UpdateExportPreview(); };
            TextExportName.GotKeyboardFocus += (_, _) => TextExportName_GotFocus();
            BtnAdvancedExport.Click += (_, _) => ExportConfig();
            BtnAdvancedImport.Click += (_, _) => ImportConfig();
            BtnAdvancedHelp.Click += (_, _) => BtnAdvancedHelp.RaiseCustomEvent();
            BtnExport.Click += (_, _) => StartExport();
            // The new presentation invokes this button directly instead of the old card's mouse event.
            this.BtnOverrideCancel.Click += (_, _) => { if (!this.IsMmcExport && this.CanUseOrdinaryExport()) this.Controller.OptionsMouseDown(); };
            if (IsMmcExport) InitializeMmcExport();
            else {
                SetupShareChoices();
                AddExportConfigDismissal();
                PageInstanceExport_Initialized(this, EventArgs.Empty);
            }
            UpdateExportPreview();
        }

        private void SetupShareChoices()
        {
            // BringIntoView on the first frame only sees the collapsed height. Follow the
            // reveal until its bottom is visible, without scrolling the header off-screen.
            PackPolicySlot.SizeChanged += (_, args) => {
                if (!PackPolicySlot.IsExpanded || args.NewSize.Height <= args.PreviousSize.Height || !PackPolicySlot.IsVisible) return;
                double top = PackPolicySlot.TranslatePoint(new Point(), PanBack).Y;
                double overflow = top + args.NewSize.Height + 12 - PanBack.ViewportHeight;
                if (top > 0 && overflow > 0) PanBack.ScrollToVerticalOffset(PanBack.VerticalOffset + Math.Min(top, overflow));
            };
            ShareChoices.SizeChanged += (_, args) => {
                if (args.WidthChanged) ShareChoices.Columns = args.NewSize.Width < 520 ? 1 : 3;
            };
            // Configuration imports set the two flags separately. Reflect those changes without
            // rewriting either flag, including the saved mode when PCL is not bundled.
            bool syncing = false;
            void Reflect()
            {
                if (syncing) return;
                var selected = CheckOptionsPcl.IsChecked != true ? SharePack :
                    CheckOptionsModpackMode.IsChecked == true ? ShareManaged : ShareLauncher;
                syncing = true;
                try { selected.IsChecked = true; }
                finally { syncing = false; }
                if (selected != ShareManaged) PackPolicySlot.Content = null;
                ModrinthDetail.Text = CheckAdvancedInclude.IsChecked == true
                    ? LauncherText.Get("已选择直接打包资源文件，可在高级选项中关闭。")
                    : CheckAdvancedModrinth.IsChecked == true
                        ? LauncherText.Get("默认保存为 MRPACK。未在 Modrinth 托管的资源会直接打包。")
                        : LauncherText.Get("默认保存为 ZIP。资源可从 Modrinth 和 CurseForge 下载。");
                UpdateExportPreview();
            }
            foreach (var choice in new[] { SharePack, ShareLauncher, ShareManaged }) {
                AutomationProperties.SetHelpText(choice, (string)choice.Tag);
                choice.Checked += (_, _) => {
                    if (syncing) return;
                    syncing = true;
                    try {
                        CheckOptionsPcl.IsChecked = choice != SharePack;
                        if (choice != SharePack) CheckOptionsModpackMode.IsChecked = choice == ShareManaged;
                    } finally { syncing = false; }
                    Reflect();
                };
            }
            void IncludeChanged(object sender, RoutedEventArgs args)
            {
                Controller.IncludeChanged();
                Reflect();
            }
            CheckAdvancedInclude.Checked += IncludeChanged;
            CheckAdvancedInclude.Unchecked += IncludeChanged;
            foreach (var check in new[] { CheckOptionsPcl, CheckOptionsModpackMode, CheckAdvancedModrinth }) {
                check.Checked += (_, _) => Reflect();
                check.Unchecked += (_, _) => Reflect();
            }
            Reflect();
        }

        private void UpdateExportPreview()
        {
            string name = string.IsNullOrEmpty(TextExportName.Text) ? _nameHint.Text : TextExportName.Text;
            string version = TextExportVersion.Text;
            bool bundled = !IsMmcExport && CheckOptionsPcl.IsChecked == true;
            bool fixedPath = !IsMmcExport && !string.IsNullOrWhiteSpace(ConfigPackPath) &&
                !ConfigPackPath.EndsWith("\\") && !ConfigPackPath.EndsWith("/");
            if (IsMmcExport) {
                name = string.IsNullOrWhiteSpace(name) ? ExportOwner?.Name ?? "" : name.Trim();
                name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                version = version.Trim();
            }
            string stem = name + (version.Length == 0 ? "" : (IsMmcExport ? "-" : " ") + version);
            string formats = IsMmcExport || bundled ? "ZIP" : CheckAdvancedModrinth.IsChecked == true ? "MRPACK / ZIP" : "ZIP / MRPACK";
            ExportPreview.Text = fixedPath ? Path.GetFileName(ConfigPackPath) :
                string.IsNullOrWhiteSpace(stem) ? LauncherText.Get("整合包名称") : stem;
            ExportPreview.ToolTip = fixedPath ? ConfigPackPath : ExportPreview.Text;
            string detail = IsMmcExport ? LauncherText.Get("导出前核对文件清单") :
                bundled ? CheckOptionsModpackMode.IsChecked == true ? LauncherText.Get("随包启动器 · 整合包模式") : LauncherText.Get("随包启动器") :
                LauncherText.Get("不含启动器");
            ExportSummary.Text = (fixedPath ? LauncherText.Get("使用配置文件指定的路径") : formats) + "  ·  " + detail;
        }

        private global::PCLCS.ModpackExportPageView<global::System.Windows.Controls.CheckBox> CreateView()
        {
            return new global::PCLCS.ModpackExportPageView<global::System.Windows.Controls.CheckBox>()
            {
                Name = TextExportName,
                Version = TextExportVersion,
                NameHint = new Func<global::System.String>(() => _nameHint.Text),
                SetNameHint = Value => { _nameHint.Text = Value; UpdateExportPreview(); },
                SetVersionHint = new Action<global::System.String>(Value => _versionHint.Text = Value),
                Basic = CheckOptionsBasic,
                Java = CheckOptionsJava,
                Launcher = CheckOptionsPcl,
                PolicySummary = text => {
                    var policy = Controller.Policy;
                    bool defaults = !policy.UpdateProtected && ModpackPolicy.Rules.All(rule => policy[rule.Feature] == rule.Default);
                    LabPackPolicy.Text = LauncherText.Get(defaults ? "固定游戏版本和加载器，修改模组前提醒" : "已应用自定义规则");
                    LabPackPolicy.ToolTip = text;
                },
                PolicyPanel = WorkbenchPackPolicyPanel.Shared,
                PolicySlot = PackPolicySlot,
                Custom = CheckOptionsPclCustom,
                ModpackMode = CheckOptionsModpackMode,
                Isolation = CheckAdvancedVersionIsolation,
                IncludeAssets = CheckAdvancedInclude,
                Modrinth = CheckAdvancedModrinth,
                ShaderSettings = CheckOptionsShaderPackSettings,
                Options = PanOptions,
                ReadOptions = _groups.ReadOptions,
                RefreshGroups = RefreshExportGroups,
                ResourcePacks = PanOptionsResourcePacks,
                Saves = PanOptionsSaves,
                Shaders = PanOptionsShaderPacks,
                OverrideCancel = BtnOverrideCancel,
                CardOptions = CardOptions,
                HintOptiFine = HintOptiFine,
                HintJava = HintJava,
                Export = BtnExport,
                CardInlines = new Func<global::System.Windows.Documents.InlineCollection>(() => LabOptionsTitle.Inlines),
                ScrollHome = new Action(() => PanBack.ScrollToTop()),
                // Remember the standalone choice in the UI, but never apply or save a hidden download restriction.
                Checked = check => check.IsChecked == true && (check != CheckAdvancedModrinth ||
                    (CheckOptionsPcl.IsChecked != true && CheckAdvancedInclude.IsChecked != true)),
                SetChecked = new Action<global::System.Windows.Controls.CheckBox, global::System.Boolean>((Check, Value) => Check.IsChecked = Value),
                Inlines = new Func<global::System.Windows.Controls.CheckBox, global::System.Windows.Documents.InlineCollection>(CheckInlines),
                CreateCheck = data => {
                    var option = GlassDialogControls.Check(data.Title, data.DefaultChecked);
                    option.Tag = data;
                    return option;
                },
                Gray = new Func<global::System.Windows.Media.Brush>(() => (Brush)FindResource("GlassPresentationSecondary")),
                SetJavaHint = new Action<global::System.String, global::System.Boolean>((Text, Red) =>
                {
                    GlassDialogControls.UpdateNotice(HintJava, Text, Red ? DialogTone.Error : DialogTone.Warning);
                })
            };
        }

        private void RefreshExportGroups(string root, IReadOnlyList<string> entries)
        {
            _groups.Reload(root, entries);
            // The controller can supply labels before the page inherits its final wallpaper palette.
            foreach (var check in _groups.ReadOptions(false)) {
                if (check.Content is not TextBlock label) continue;
                foreach (var detail in label.Inlines.OfType<Run>().Skip(1))
                    detail.SetResourceReference(TextElement.ForegroundProperty, "GlassPresentationSecondary");
            }
        }

        private static InlineCollection CheckInlines(CheckBox check)
        {
            if (check.Content is not TextBlock content) {
                content = new TextBlock { Text = check.Content?.ToString() ?? "", TextWrapping = TextWrapping.Wrap };
                check.Content = content;
                BindingOperations.SetBinding(check, AutomationProperties.NameProperty,
                    new Binding(nameof(TextBlock.Text)) { Source = content });
            }
            return content.Inlines;
        }

        private void AddExportConfigDismissal()
        {
            if (Settings.Get<bool>("HintExportConfig")) {
                HintExportConfiguration.Visibility = Visibility.Collapsed;
                return;
            }
            var caption = HintExportConfiguration.Child;
            HintExportConfiguration.Child = null;
            var dismiss = GlassControls.Command(LauncherText.Get("关闭"), size: GlassControls.Size.Compact);
            var notice = new DockPanel();
            DockPanel.SetDock(dismiss, Dock.Right);
            dismiss.Margin = new Thickness(8, 0, 0, 0);
            notice.Children.Add(dismiss);
            notice.Children.Add(caption);
            HintExportConfiguration.Child = notice;
            dismiss.Click += (_, _) => {
                Settings.Set("HintExportConfig", true);
                HintExportConfiguration.Visibility = Visibility.Collapsed;
            };
        }

        private global::PCLCS.ModpackExportPageState CreateState()
        {
            return new global::PCLCS.ModpackExportPageState()
            {
                CurrentInstance = new Func<global::System.String>(() => this.CurrentInstance),
                SetCurrentInstance = new Action<global::System.String>(Value => this.CurrentInstance = Value),
                BlackList = new Func<global::System.String[]>(() => this.SubOptionBlackList),
                Rules = new Func<global::System.Collections.Generic.List<global::System.String>>(() => this._RulesOverrides),
                SetRules = new Action<global::System.Collections.Generic.List<global::System.String>>(Value => this._RulesOverrides = Value),
                Extra = new Func<global::System.Collections.Generic.List<global::System.String>>(() => this.ExtraFiles),
                SetExtra = new Action<global::System.Collections.Generic.List<global::System.String>>(Value => this.ExtraFiles = Value),
                PackPath = new Func<global::System.String>(() => this.ConfigPackPath),
                SetPackPath = Value => { ConfigPackPath = Value; UpdateExportPreview(); }
            };
        }

        private global::PCLCS.ModpackExportPageHost<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::PCL.ModLoader.LoaderCombo<global::System.String>> CreateHost()
        {
            return new global::PCLCS.ModpackExportPageHost<global::PCL.ModMinecraft.McInstance, global::PCL.ExportOption, global::PCL.ModLoader.LoaderCombo<global::System.String>>()
            {
                Instance = new Func<global::PCL.ModMinecraft.McInstance>(() => this.ExportOwner ?? global::PCL.LauncherInstanceContext.Instance),
                Name = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.Name),
                VersionFolder = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathVersion),
                GameRoot = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathIndie),
                VersionDescription = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.VersionDisplayName()),
                Version = new Func<global::PCL.ModMinecraft.McInstance, global::PCLCS.McVersion>(Instance => Instance.Version),
                Modable = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean>(Instance => Instance.Modable),
                JavaType = new Func<global::PCL.ModMinecraft.McInstance, global::System.Int32>(Instance => global::PCL.Settings.Get<int>("VersionArgumentJavaV2", Instance)),
                JavaWorker = new Func<global::MeloongCore.RedoableWorker<global::PCLCS.Java>>(() => global::PCL.LauncherInstanceContext.CurrentJavaWorker),
                Ui = new Action<global::System.Action>(Work => global::PCL.ModBase.RunInUi(() => Work())),
                AdjustAnimation = new Action<global::System.Int32>(Value => global::PCL.ModAnimation.AniControlEnabled += Value),
                Animation = new Func<global::System.Int32>(() => global::PCL.ModAnimation.AniControlEnabled),
                ReleaseBuild = new Func<global::System.Boolean>(() => (global::PCL.ModBase.BuildType == global::PCL.ModBase.BuildTypes.Release)),
                ModpackEnabled = new Func<global::System.Boolean>(() => ModModpackMode.Enabled && (ModModpackMode.Policy?.Locked(global::PCLCS.PackFeature.Export) ?? true)),
                SetHelpEvent = new Action<global::System.String>(Value => global::PCL.CustomEventService.SetEventData(this.BtnAdvancedHelp, Value)),
                CreateOption = new Func<global::PCL.ExportOption>(() => new global::PCL.ExportOption()),
                TaskNames = new Func<global::System.Collections.Generic.IEnumerable<global::System.String>>(() => global::PCL.ModLoader.LoaderTaskbar.Select(Loader => Loader.Name)),
                ShowTasks = new Action(() => global::PCL.ModMain.FrmMain.PageChange((global::PCL.FormMain.PageStackData)global::PCL.FormMain.PageType.TaskManager)),
                TempFolder = new Func<global::System.String>(() => global::PCL.ModMain.RequestTaskTempFolder()),
                ReadConfigPath = new Func<global::System.String>(() => global::PCL.Settings.Get<string>("CacheExportConfig")),
                WriteConfigPath = new Action<global::System.String>(Value => global::PCL.Settings.Set("CacheExportConfig", Value)),
                SaveFile = new Func<global::System.String, global::System.String, global::System.String, global::System.Collections.Generic.List<(global::System.String Extension, global::System.String Display)>, global::System.String>((Title, Name, Initial, Filters) => global::MeloongCore.Wpf.Dialogs.SaveFile(Title, Name, Initial, Filters)),
                SelectConfig = new Func<global::System.String, global::System.String, global::System.String>((Title, Initial) => global::MeloongCore.Wpf.Dialogs.SelectFile(Title, false, Initial, new[] { (new[] { "txt" }, "整合包导出配置") }).FirstOrDefault()),
                Confirm = new Func<global::System.String, global::System.String, global::System.String, global::System.String, global::System.Int32>((Caption, Title, Button1, Button2) => global::PCL.ModMain.MyMsgBox(Caption, Title, Button1, Button2)),
                ErrorDisplay = new Func<global::System.Exception, global::System.String>(ErrorValue => ErrorValue.GetDisplay(true)),
                Info = new Action<global::System.String>(Message => global::MeloongCore.Logger.Info(Message)),
                HintGreen = new Action<global::System.String>(Message => global::PCL.ModMain.Hint(Message, global::PCL.ModMain.HintType.Green)),
                Explorer = new Action<global::System.String>(FileName => global::PCL.ModBase.OpenExplorer(FileName)),
                Warn = new Action<global::System.Exception, global::System.String>((ErrorValue, Message) => global::MeloongCore.Logger.Warn(ErrorValue, Message)),
                ErrorAlert = new Action<global::System.Exception, global::System.String>((ErrorValue, Message) => global::MeloongCore.Logger.Error(ErrorValue, Message, global::MeloongCore.LogBehavior.Alert)),
                ErrorToast = new Action<global::System.Exception, global::System.String>((ErrorValue, Message) => global::MeloongCore.Logger.Error(ErrorValue, Message, global::MeloongCore.LogBehavior.Toast)),
                CreateCombo = this.CreateExportLoader,
                StartCombo = new Action<global::PCL.ModLoader.LoaderCombo<global::System.String>>(Loader => Loader.Start()),
                AddTaskbar = new Action<global::PCL.ModLoader.LoaderCombo<global::System.String>>(Loader => global::PCL.ModLoader.LoaderTaskbarAdd(Loader)),
                RefreshDownload = new Action(() => global::PCL.ModMain.FrmMain.RefreshTaskButton()),
                RibbleDownload = new Action(() => global::PCL.ModMain.FrmMain.RefreshTaskButton(pulse: true)),
                QuoteLeft = new Func<global::System.Char>(() => global::PCL.ModBase.vbLQ),
                QuoteRight = new Func<global::System.Char>(() => global::PCL.ModBase.vbRQ)
            };
        }

        private static global::PCLCS.ModpackExportHost<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion> CreatePipelineHost()
        {
            return new global::PCLCS.ModpackExportHost<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion>()
            {
                VersionFolder = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathVersion),
                Info = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.Info),
                Version = new Func<global::PCL.ModMinecraft.McInstance, global::PCLCS.McVersion>(Instance => Instance.Version),
                SelectedMinecraftFolder = new Func<global::System.String>(() => global::PCL.ModMinecraft.McFolderSelected),
                Executable = new Func<global::System.String>(() => global::PCL.ModBase.PathExe),
                ExecutableName = new Func<global::System.String>(() => global::PCL.ModBase.LauncherExecutableName),
                BaseFolder = new Func<global::System.String>(() => global::MeloongCore.Paths.Base),
                CreateLocal = new Func<global::System.String, global::PCL.LocalResourceFile>(FileName => new global::PCL.LocalResourceFile(FileName)),
                SelectJava = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean, global::System.Threading.CancellationToken, global::MeloongCore.ProgressProvider, global::PCLCS.Java>((Instance, Prompt, Token, Progress) => global::PCL.ModJava.SelectOrDownloadJava(Instance, Prompt, Token, Progress)),
                WriteStringIni = (file, key, value) => ModBase.WriteIni(file, key, value),
                WriteBoolIni = new Action<global::System.String, global::System.String, global::System.Boolean>((FileName, Key, Value) => global::PCL.ModBase.WriteIni(FileName, Key, Conversions.ToString(Value))),
                ConfigureIsolation = new Action<global::System.String, global::System.Boolean, global::System.Collections.Generic.List<global::System.String>>((Folder, Enabled, Dirs) => global::PCL.ExportedVersionIsolation.ConfigureExport(Folder, Enabled, Dirs)),
                ConfigureMode = new Action<global::System.String, global::System.Boolean, global::System.Boolean>((Folder, Include, Enabled) => global::PCL.ModModpackMode.ConfigureExport(Folder, Include, Enabled)),
                Request = new Func<global::System.String, global::System.Net.Http.HttpMethod, global::System.String, global::System.String, global::Newtonsoft.Json.Linq.JToken>((Url, Method, Body, ContentType) => global::PCL.ModDownload.DlModRequest(Url, Method, Body, ContentType)),
                StartThread = new Func<global::System.Action, global::System.String, global::System.Threading.Thread>((Work, Name) => global::PCL.ModBase.RunInNewThread(() => Work(), Name)),
                Confirm = new Func<global::System.String, global::System.String, global::System.String, global::System.String, global::System.Int32>((Caption, Title, Button1, Button2) => global::PCL.ModMain.MyMsgBox(Caption, Title, Button1, Button2)),
                InfoLog = new Action<global::System.String>(Message => global::MeloongCore.Logger.Info(Message)),
                HintRed = new Action<global::System.String>(Message => global::PCL.ModMain.Hint(Message, global::PCL.ModMain.HintType.Red)),
                Explorer = new Action<global::System.String>(FileName => global::PCL.ModBase.OpenExplorer(FileName)),
                Warn = new Action<global::System.Exception, global::System.String>((ErrorValue, Message) => global::MeloongCore.Logger.Warn(ErrorValue, Message))
            };
        }

        // 三个原类型 Loader，只把实际 Input/Output/取消/进度面适配到 C#。
        private global::PCL.ModLoader.LoaderCombo<global::System.String> CreateExportLoader(global::PCLCS.ModpackExportRequest<global::PCL.ModMinecraft.McInstance> Request)
        {
            Request.IconPng = _packIconPng;
            var Copy = new global::PCL.ModLoader.LoaderTask<global::System.Int32, global::System.Collections.Generic.List<global::PCL.LocalResourceFile>>(Request.CopyStepName, Loader => this.Pipeline.Copy(Request, new global::PCLCS.ModpackExportCopyTask<global::PCL.LocalResourceFile>() { Output = new Func<global::System.Collections.Generic.List<global::PCL.LocalResourceFile>>(() => Loader.Output), SetOutput = new Action<global::System.Collections.Generic.List<global::PCL.LocalResourceFile>>(Value => Loader.Output = Value), Progress = new Func<global::System.Double>(() => Loader.Progress), SetProgress = new Action<global::System.Double>(Value => Loader.Progress = Value), Cancellation = new Func<global::System.Threading.CancellationToken>(() => Loader.CreateCancellationToken()), ProgressProvider = new Func<global::System.Double, global::System.Double, global::MeloongCore.ProgressProvider>((Start, Finish) => Loader.CreateSyncProgressProvider(Start, Finish)) }))
            {
                ProgressWeight = Request.CopyWeight
            };
            var Online = new global::PCL.ModLoader.LoaderTask<global::System.Collections.Generic.List<global::PCL.LocalResourceFile>, global::System.Collections.Generic.Dictionary<global::PCL.LocalResourceFile, global::System.Collections.Generic.List<global::System.String>>>(Request.OnlineStepName, Loader => this.Pipeline.Online(Request, new global::PCLCS.ModpackExportOnlineTask<global::PCL.LocalResourceFile>() { Input = new Func<global::System.Collections.Generic.List<global::PCL.LocalResourceFile>>(() => Loader.Input), Output = new Func<global::System.Collections.Generic.Dictionary<global::PCL.LocalResourceFile, global::System.Collections.Generic.List<global::System.String>>>(() => Loader.Output), SetOutput = new Action<global::System.Collections.Generic.Dictionary<global::PCL.LocalResourceFile, global::System.Collections.Generic.List<global::System.String>>>(Value => Loader.Output = Value), IsCanceled = new Func<global::System.Boolean>(() => Loader.IsCanceled), Progress = new Func<global::System.Double>(() => Loader.Progress), SetProgress = new Action<global::System.Double>(Value => Loader.Progress = Value) }))
            {
                Show = Request.ShowOnline,
                ProgressWeight = Request.OnlineWeight
            };
            var Archive = new global::PCL.ModLoader.LoaderTask<global::System.Collections.Generic.Dictionary<global::PCL.LocalResourceFile, global::System.Collections.Generic.List<global::System.String>>, global::System.Int32>(Request.ArchiveStepName, Loader => this.Pipeline.Archive(Request, new global::PCLCS.ModpackExportArchiveTask<global::PCL.LocalResourceFile>() { Input = new Func<global::System.Collections.Generic.Dictionary<global::PCL.LocalResourceFile, global::System.Collections.Generic.List<global::System.String>>>(() => Loader.Input), SetProgress = new Action<global::System.Double>(Value => Loader.Progress = Value) }))
            {
                ProgressWeight = Request.ArchiveWeight
            };
            return new global::PCL.ModLoader.LoaderCombo<global::System.String>(Request.LoaderName, new global::PCL.ModLoader.LoaderBase[] { Copy, Online, Archive })
            {
                OnStateChanged = global::PCL.ModDownloadLib.LoaderStateChangedHintOnly
            };
        }

        private void PageInstanceExport_Initialized(global::System.Object sender, global::System.EventArgs e)
        {
            if (!this.IsMmcExport) this.Controller.Initialized();
        }

        private void PageInstanceExport_Loaded()
        {
            if (this.IsMmcExport) this.RefreshMmcExport();
            else if (this.CanUseOrdinaryExport()) this.Controller.Loaded();
        }

        public void RefreshAll()
        {
            if (this.IsMmcExport) this.RefreshMmcExport();
            else if (this.CanUseOrdinaryExport()) this.Controller.RefreshAll();
        }

        void global::PCL.IRefreshable.Refresh() => this.RefreshAll();
        private void ReloadAllSubOptions()
        {
            this.Controller.ReloadAllSubOptions();
        }

        private void ReloadSubOptions(global::System.Windows.Controls.StackPanel Panel, global::System.Boolean AcceptCompressedFile, global::System.Boolean AcceptFolder, params global::System.String[] Folders)
        {
            this.Controller.ReloadSubOptions(Panel, AcceptCompressedFile, AcceptFolder, Folders);
        }

        private void RefreshAllOptionsUI()
        {
            this.Controller.RefreshOptions();
        }

        private global::System.Collections.Generic.IEnumerable<global::System.String> StandardizeLines(global::System.Collections.Generic.IEnumerable<global::System.String> Raw, global::System.Boolean AddSuffixStarToFolderPath)
        {
            return global::PCLCS.ModpackExportPipeline<global::PCL.ModMinecraft.McInstance, global::PCL.LocalResourceFile, global::PCL.ResourceProject, global::PCL.ResourceVersion>.StandardizeLines(Raw, AddSuffixStarToFolderPath);
        }

        private global::System.Collections.Generic.IEnumerable<global::System.Windows.Controls.CheckBox> GetAllOptions(global::System.Boolean IncludeHidden)
        {
            return this.Controller.AllOptions(IncludeHidden);
        }

        private global::PCL.ExportOption GetExportOption(global::System.Windows.Controls.CheckBox CheckBox)
        {
            return this.Controller.GetOption(CheckBox);
        }

        private global::System.Collections.Generic.List<global::System.String> RulesOverrides
        {
            get
            {
                return this.Controller.RulesOverrides;
            }

            set
            {
                this.Controller.RulesOverrides = value;
            }
        }

        private global::System.Collections.Generic.IEnumerable<global::System.String> GetAllRules()
        {
            return this.Controller.Rules();
        }

        private global::System.Collections.Generic.IEnumerable<global::System.String> GetExtraFileLines()
        {
            return this.Controller.ExtraFiles();
        }

        private void ResetConfigOverrides()
        {
            this.Controller.ResetConfigOverrides();
        }

        private void CardOptions_MouseLeftButtonDown()
        {
            if (!this.IsMmcExport && this.CanUseOrdinaryExport()) this.Controller.OptionsMouseDown();
        }

        private void ExportConfig()
        {
            if (!this.IsMmcExport && this.CanUseOrdinaryExport()) this.Controller.ExportConfig();
        }

        private void ImportConfig()
        {
            if (!this.IsMmcExport && this.CanUseOrdinaryExport()) this.Controller.ImportConfig();
        }

        private void StartExport()
        {
            if (this.IsMmcExport) this.StartMmcExport();
            else if (this.CanUseOrdinaryExport()) this.Controller.StartExport();
        }

        private void RefreshJavaInfo()
        {
            if (!this.IsMmcExport && this.CanUseOrdinaryExport()) this.Controller.RefreshJavaInfo();
        }

        private void TextExportName_GotFocus()
        {
            if (this.IsMmcExport)
            {
                if (this.TextExportName.Text == "") this.TextExportName.Text = _nameHint.Text;
            }
            else if (this.CanUseOrdinaryExport()) this.Controller.NameGotFocus();
        }
    }
}
