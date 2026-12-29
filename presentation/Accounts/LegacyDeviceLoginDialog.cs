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
    public Action? ClosePresentation;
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
    private TConverter converter = default!;
    private JObject data = null!;
    private string userCode = null!, website = null!;
    public LegacyDeviceLoginDialog(LegacyDeviceLoginHost<TConverter> host) { this.host = host; }
    public void Initialize(TConverter Converter) {
        converter = Converter;
        data = host.Content(Converter);
        Init();
    }
    public void CancelClick() => Finished(new OperationCanceledException());
    public static bool ShouldDrag(double PositionY) => PositionY <= 2;
    private void Finished(object Result) {
        if (Interlocked.Exchange(ref completed, 1) != 0) return;
        stop.Cancel();
        if (host.IsExited(converter)) return;
        host.SetResult(converter, Result);
        host.SetExited(converter, true);
        if (host.ClosePresentation is { } close) host.RunInUi(close);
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
