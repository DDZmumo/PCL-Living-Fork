using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCLLF.Presentation.Controls;
using PCLLF.Presentation.Dialogs;

namespace PCL;

// The original Grid/XAML and PCL-typed parts are retained; all modal business is the verified C027e controller.
public partial class MyMsgText : Grid {
    private readonly ModMain.MyMsgBoxConverter MyConverter;
    private readonly int Uuid = ModBase.GetUuid();
    private readonly IMessageTextController Native;
    public MyMsgText(ModMain.MyMsgBoxConverter Converter) {
        Native = new MessageTextController<ModMain.MyMsgBoxType, Validate>(new MessageTextParts {
            Root = this, Button1 = () => Btn1, Button2 = () => Btn2, Button3 = () => Btn3,
            Title = () => LabTitle, Line = () => ShapeLine, Position = () => TransformPos, Rotation = () => TransformRotate,
            Caption = () => PanCaption, CaptionText = () => LabCaption
        }, () => MyConverter, MessageDialogPlatform.CreateHost(), () => Uuid);
        // Same relative order as the two original Handles Me.Loaded handlers.
        SizeChanged += OnViewSizeChanged; Loaded += OnContentHostLoaded; Unloaded += OnContentHostUnloaded; Loaded += OnViewLoaded;
        try {
            InitializeComponent(); Native.RenameButtons(); MyConverter = Converter; Native.Initialize();
            if (Converter.Title == "Minecraft 出现错误" && PCLLF.Classic.ClassicFrontend.AgentEnabled?.Invoke() == true)
                AddAgentDiagnosis();
        } catch (Exception error) { Native.InitializationFailed(error); }
    }
    private void AddAgentDiagnosis()
    {
        var button = new MyButton { Text = LauncherText.Get("Agent 审查"), Margin = new Thickness(12, 0, 0, 0),
            ToolTip = LauncherText.Get("让 LivingAgent 结合最新日志和 Mod 环境排查这次崩溃") };
        PanBtn.Margin = new Thickness(8, 0, 8, 0);
        PanBtn.Children.Add(button);
        void Refresh() => button.Visibility = PCLLF.Classic.ClassicFrontend.AgentEnabled?.Invoke() == true
            ? Visibility.Visible : Visibility.Collapsed;
        void OnChanged() => Dispatcher.BeginInvoke(new Action(Refresh));
        Loaded += (_, _) => { Refresh(); PCLLF.Classic.ClassicFrontend.AgentConfigChanged += OnChanged; };
        Unloaded += (_, _) => PCLLF.Classic.ClassicFrontend.AgentConfigChanged -= OnChanged;
        button.Click += (_, _) => {
            if (MyConverter.IsExited || PCLLF.Classic.ClassicFrontend.AgentEnabled?.Invoke() != true) return;
            var owner = ModMain.FrmMain;
            string detail = MyConverter.Text ?? "";
            var repair = LauncherRepairService.ForReport(detail);
            Btn1_Click();
            owner.PageChange(FormMain.PageType.Launch);
            owner.AgentSession?.OpenCrashDiagnosis(detail, repair);
        };
    }

    private void RefreshContentBounds() => Native.RefreshContentBounds();
    private void OnViewSizeChanged(object sender, SizeChangedEventArgs args) => RefreshContentBounds();
    private void OnContentHostLoaded(object sender, RoutedEventArgs args) => Native.ContentHostLoaded();
    private void OnContentHostUnloaded(object sender, RoutedEventArgs args) => Native.ContentHostUnloaded();
    private void OnViewLoaded(object sender, RoutedEventArgs args) => Native.Load();
    public void Btn1_Click() => Native.Button1Click();
    public void Btn2_Click() => Native.Button2Click();
    public void Btn3_Click() => Native.Button3Click();
    private void OnButton1Click(object sender, MouseButtonEventArgs args) => Btn1_Click();
    private void OnButton2Click(object sender, MouseButtonEventArgs args) => Btn2_Click();
    private void OnButton3Click(object sender, MouseButtonEventArgs args) => Btn3_Click();
    private void OnTitleDrag(object sender, MouseButtonEventArgs args) => Native.Drag(args);
}

// Actual legacy body classes, queue and radio interface only. No dialog state/model copies.
internal static class MessageDialogPlatform {
    internal static MessageDialogHost CreateHost() => new() {
        NewUuid = ModBase.GetUuid, MessagePanel = () => ModMain.FrmMain?.PanMsg, HasWaiting = () => ModMain.WaitingMyMsgBox.Any(),
        DragMove = () => ModMain.FrmMain.DragMove(), PixelToWpf = ModBase.GetWPFSize,
        Animations = () => ControlServices.Current.Animations,
        UpdateWidth = body => (body as ModLauncherUpdate.UpdatePromptView)?.PreferredWidth ?? (body as ReleaseNotesView)?.PreferredWidth ?? (body as ReleaseNotesPromptView)?.PreferredWidth,
        ModpackWidth = body => (body as ModpackDialogView)?.PreferredWidth ?? (body as MmcProjectionReviewView)?.PreferredWidth,
        DependenciesWidth = body => (body as ModDependencyCheckView)?.PreferredWidth ?? (body as ModDownloadDependencyView)?.PreferredWidth ??
            (body as IClassicDialogBody)?.PreferredWidth,
        GraphWidth = body => (body as ModDependencyGraphView)?.PreferredWidth ?? (body as ModStarDialog)?.PreferredWidth,
        ImpactsWidth = body => (body as ModDependencyImpactView)?.PreferredWidth,
        VersionSelection = VersionSelection, Radio = Radio
    };
    private static ModalSelectionPort VersionSelection(object body) {
        if (body is IClassicDialogBody content)
            return new(() => content.CanConfirm, handler => content.ConfirmationChanged += (_, _) => handler());
        if (body is MmcPlatformOriginInputView platformInput)
            return new(() => platformInput.CanConfirm, handler => platformInput.ConfirmationChanged += (_, _) => handler());
        if (body is MmcPlatformReleaseSelectView release)
            return new(() => release.CanConfirm, handler => release.ConfirmationChanged += (_, _) => handler());
        if (body is MmcComponentEditorView editor)
            return new(() => editor.CanConfirm, handler => editor.ConfirmationChanged += (_, _) => handler());
        if (body is MmcComponentEditorPreviewView componentPreview)
            return new(() => componentPreview.CanConfirm, handler => componentPreview.ConfirmationChanged += (_, _) => handler());
        if (body is MmcPackageUpdatePreviewView package)
            return new(() => package.CanConfirm, handler => package.ConfirmationChanged += (_, _) => handler());
        if (body is ModpackUpdatePreviewView preview)
            return new(() => preview.CanConfirm, handler => preview.ConfirmationChanged += (_, _) => handler());
        if (body is not ModpackVersionSelectView actual) return null;
        return new(() => actual.Selected is not null, handler => actual.SelectionChanged += (_, _) => handler());
    }
    private static ModalRadioPort Radio(FrameworkElement element) {
        IMyRadio actual = (IMyRadio)element;
        return new(element, handler => actual.Check += (sender, args) => handler((IMyRadio)sender));
    }
}
