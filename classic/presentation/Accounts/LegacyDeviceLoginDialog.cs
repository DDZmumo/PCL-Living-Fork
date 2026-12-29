using System;
using PCLCS;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLLF.Presentation.Controls;

namespace PCLLF.Presentation.Accounts;

public sealed class LegacyDeviceLoginHost<TConverter> {
    public Func<int> NewUuid = null!;
    public Func<TConverter, JObject> Content = null!;
    public Func<TConverter, bool> IsExited = null!, IsWarn = null!;
    public Action<TConverter, bool> SetExited = null!;
    public Action<TConverter, object> SetResult = null!;
    public Func<Exception> RestartException = null!;
    public Func<string> OAuthClientId = null!;
    public Func<bool> HasWaitingMessages = null!;
    public Func<FrameworkElement> Control = null!, MessagePanel = null!;
    public Func<TranslateTransform> Position = null!;
    public Func<RotateTransform> Rotation = null!;
    public Func<string> Title = null!, Caption = null!;
    public Action<string> SetTitle = null!, SetCaption = null!, SetWebEvent = null!, SetCopyEvent = null!;
    public Func<int, string> ButtonName = null!;
    public Action<int, string> SetButtonName = null!;
    public Action SetLineThickness = null!, RemoveControl = null!, ShowWindowToTop = null!;
    public Action<Action> RunInUi = null!;
    public Action<Action, string> RunInNewThread = null!;
    public Action<string> OpenWebsite = null!, ClipboardSet = null!, LaunchLog = null!;
    public Action<string, LegacyLoginHint> Hint = null!;
    public Func<LegacyLaunchRequest, string> Request = null!;
}
public sealed class LegacyDeviceLoginDialog<TConverter> {
    private readonly LegacyDeviceLoginHost<TConverter> host;
    private readonly CancellationTokenSource stop = new();
    private int completed;
    private readonly int uuid;
    private TConverter converter = default!;
    private JObject data = null!;
    private string userCode = null!, website = null!;
    private ControlAnimations Animations => ControlServices.Current.Animations;
    public LegacyDeviceLoginDialog(LegacyDeviceLoginHost<TConverter> host) { this.host = host; uuid = host.NewUuid(); }
    public void Initialize(TConverter Converter) {
        host.SetButtonName(1, host.ButtonName(1) + host.NewUuid());
        host.SetButtonName(2, host.ButtonName(2) + host.NewUuid());
        host.SetButtonName(3, host.ButtonName(3) + host.NewUuid());
        converter = Converter; host.SetLineThickness(); data = host.Content(Converter); Init();
    }
    public void Loaded() {
        try {
            host.Control().Opacity = 0;
            Animations.Start(new[] { Animations.ColorTo(host.MessagePanel(), Grid.BackgroundProperty, host.IsWarn(converter) ? new ControlColor(140, 80, 0, 0) : new ControlColor(90, 0, 0, 0), new(200)) }, "PanMsg Background");
            Animations.Start(new[] {
                Animations.Opacity(host.Control(), 1, new(120, 60)),
                Animations.Double(delta => host.Position().Y += delta, -host.Position().Y, new(300, 60, ControlEase.OutBack, ControlEasePower.Weak)),
                Animations.Double(delta => host.Rotation().Angle += delta, -host.Rotation().Angle, new(300, 60, ControlEase.OutFluent, ControlEasePower.Weak))
            }, "MyMsgBox " + uuid);
            Logger.Info("已显示 Microsoft 设备授权窗口。");
        } catch (Exception error) { Logger.Error(error, "登录弹窗加载失败", LogBehavior.Toast); }
    }
    private void Close() => Animations.Start(new[] {
        Animations.Code(() => { if (!host.HasWaitingMessages()) Animations.Start(new[] { Animations.ColorTo(host.MessagePanel(), Grid.BackgroundProperty, new ControlColor(0, 0, 0, 0), new(200, ease: ControlEase.OutFluent, power: ControlEasePower.Weak)) }, ""); }, 30),
        Animations.Opacity(host.Control(), -host.Control().Opacity, new(80, 20)),
        Animations.Double(delta => host.Position().Y += delta, 20 - host.Position().Y, new(150, ease: ControlEase.OutFluent)),
        Animations.Double(delta => host.Rotation().Angle += delta, 6 - host.Rotation().Angle, new(150, ease: ControlEase.InFluent, power: ControlEasePower.Weak)),
        Animations.Code(() => {
            var panel = host.Control().Parent as Grid;
            host.RemoveControl();
            if (panel?.Children.Count == 0 && !host.HasWaitingMessages()) panel.Visibility = Visibility.Collapsed;
            host.ShowWindowToTop();
        }, after: true)
    }, "MyMsgBox " + uuid);
    public void CancelClick() => Finished(new OperationCanceledException());
    public static bool ShouldDrag(double PositionY) => PositionY <= 2;
    private void Finished(object Result) {
        if (Interlocked.Exchange(ref completed, 1) != 0) return;
        stop.Cancel();
        if (host.IsExited(converter)) return;
        host.SetResult(converter, Result);
        host.SetExited(converter, true);
        host.RunInUi(Close);
    }
    private void Init() {
        userCode = (string)data["user_code"]!; website = (string)data["verification_uri"]!;
        host.SetTitle(LauncherText.Get("登录 Minecraft"));
        host.SetCaption(LauncherText.Format("登录网页将自动开启，请在网页中输入 {0}（已自动复制）。\r\n\r\n也可以在其他设备上打开 {1} 并输入该代码。请勿将代码发给他人。", userCode, website));
        host.SetWebEvent(website); host.SetCopyEvent(userCode); host.RunInNewThread(WorkThread, "MyMsgLogin");
    }
    private void WorkThread() {
        try {
            if (stop.Token.WaitHandle.WaitOne(2000) || host.IsExited(converter)) return;
            host.OpenWebsite(website);
            if (stop.IsCancellationRequested || host.IsExited(converter)) return;
            host.ClipboardSet(userCode);
            var result = MicrosoftLoginNetwork.PollDevice(data, host.OAuthClientId(), host.Request, stop.Token);
            if (stop.IsCancellationRequested || host.IsExited(converter)) return;
            if (result.Kind == LegacyLaunchDeviceResultKind.Restart) { Finished(host.RestartException()); return; }
            host.Hint(LauncherText.Get("网页登录成功！"), LegacyLoginHint.Green);
            Finished(new[] { result.AccessToken, result.RefreshToken });
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Finished(error); }
    }
}
