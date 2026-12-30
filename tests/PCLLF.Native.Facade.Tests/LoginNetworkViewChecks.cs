// SPDX-License-Identifier: MPL-2.0
extern alias classic;
extern alias classicPresentation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Presentation.Accounts;
using PCLLF.Wpf.Glass;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class LoginNetworkViewChecks {
    private static readonly MicrosoftLoginProbe[] Failed = [
        new("xsts.auth.xboxlive.com", null, LoginFailureKind.Refused, true, 10),
        new("login.microsoftonline.com", 200, null, false, 87),
        new("login.live.com", 302, null, false, 75),
        new("user.auth.xboxlive.com", 405, null, false, 98),
        new("api.minecraftservices.com", 401, null, false, 62)
    ];
    private static readonly MicrosoftLoginProbe[] Healthy = [
        .. Failed[1..4], new("xsts.auth.xboxlive.com", 403, null, false, 51), Failed[4]
    ];

    internal static void Run(GlassLauncherView view) {
        var failure = (MicrosoftLoginFailure)Activator.CreateInstance(typeof(MicrosoftLoginFailure), Native.Flags, null,
            [MicrosoftLoginStage.Xsts, LoginFailureKind.Refused, 3, null, null], null)!;
        CheckClassic(failure);
        CheckClosing(failure, old: true);
        CheckClosing(failure, old: false);
        CheckClassicDeviceCancel();
        CheckDevicePromptDisposal();
        string? directory = Environment.GetEnvironmentVariable("PCLLF_LOGIN_NETWORK_PREVIEW");
        if (string.IsNullOrEmpty(directory)) directory = null;
        else Directory.CreateDirectory(directory);
        CheckModern(view, failure, directory, dark: true);
        if (directory != null) {
            using var light = new GlassLauncherView();
            light.SetState(new GlassLauncherViewState { UseDarkText = true });
            CheckModern(light, failure, directory, dark: false);
            string active = LauncherText.Active, selected = LauncherText.Selected;
            try {
                LauncherText.Initialize(LauncherText.English);
                var english = (MicrosoftLoginFailure)Activator.CreateInstance(typeof(MicrosoftLoginFailure), Native.Flags, null,
                    [MicrosoftLoginStage.Xsts, LoginFailureKind.Refused, 3, null, null], null)!;
                CheckModern(light, english, directory, dark: false, narrow: true);
            } finally {
                LauncherText.Initialize(active);
                LauncherText.Select(selected);
            }
        }
        Console.WriteLine("PASS modern and classic login diagnosis, retry, report, standalone checks, unload and device login cancellation.");
    }

    private static JObject Challenge() => new() {
        ["user_code"] = "TEST", ["device_code"] = "fixture-device", ["verification_uri"] = "https://www.microsoft.com/link",
        ["interval"] = 1, ["expires_in"] = 60
    };

    private static void CheckClassicDeviceCancel() {
        bool exited = false, activated = false;
        object? result = null;
        int closeRequests = 0;
        var prompt = new classicPresentation::PCLLF.Presentation.Accounts.LegacyDeviceLoginDialog<MicrosoftDeviceChallenge>(new() {
            NewUuid = () => 1, Content = data => data,
            ButtonName = _ => "Button", SetButtonName = (_, _) => { }, SetLineThickness = () => { },
            SetTitle = _ => { }, SetCaption = _ => { }, SetWebEvent = _ => { }, SetCopyEvent = _ => { },
            RunInNewThread = (_, _) => { },
            IsExited = _ => exited, SetExited = (_, value) => exited = value, SetResult = (_, value) => result = value,
            RunInUi = _ => closeRequests++, ShowWindowToTop = () => activated = true
        });
        try {
            MicrosoftLoginNetwork.AuthorizeDevice(Challenge(), "fixture", _ => throw new Exception("Unexpected HTTP"), challenge => {
                prompt.Initialize(challenge);
                prompt.CancelClick();
                prompt.CancelClick();
            }, default);
            throw new Exception("Cancel did not reach the device flow.");
        } catch (OperationCanceledException) { }
        Native.Check(exited && result is OperationCanceledException && closeRequests == 1 && !activated,
            "Cancel must queue one close and defer focus restoration until the classic exit animation finishes.");
    }

    private static void CheckDevicePromptDisposal() {
        // Drive the same Core HTTP loop used by both launchers. Neither
        // dialog receives a transport or an OAuth token any longer.
        var pending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = new TaskCompletionSource<MicrosoftDeviceChallenge>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task worker = Task.Run(() => {
            try {
                MicrosoftLoginNetwork.AuthorizeDevice(Challenge(), "fixture-client", data => {
                    pending.TrySetResult(data.Cancellation);
                    data.Cancellation.WaitHandle.WaitOne(5000);
                    data.Cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException("Device authorization was not canceled.");
                }, value => shown.TrySetResult(value), stop.Token);
                throw new Exception("A dismissed prompt authorized an account.");
            } catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        });
        VisualAssetChecks.Pump(() => shown.Task.IsCompleted, "Missing challenge.", 4000);
        var request = new ModMain.MyMsgBoxConverter { Type = ModMain.MyMsgBoxType.Login, Content = shown.Task.Result };
        using var dialog = Native.Dialog(request);
        var prompt = Native.Get(dialog, "_deviceLogin")!;
        var host = (LegacyDeviceLoginHost<ModMain.MyMsgBoxConverter>)Native.Get(prompt, "host")!;
        Task? presenter = null;
        host.RunInNewThread = (work, _) => presenter = Task.Run(work);
        host.OpenWebsite = host.ClipboardSet = _ => { };
        host.Hint = (_, _) => { };
        Native.Call(typeof(GlassMessageDialog), "StartDeviceLogin", dialog, dialog, new RoutedEventArgs(FrameworkElement.LoadedEvent));
        VisualAssetChecks.Pump(() => pending.Task.IsCompleted, "Device authorization did not start polling.", 8000);
        var token = pending.Task.Result;
        Native.Check(token.CanBeCanceled && !token.IsCancellationRequested && !request.IsExited, "Expected a live device authorization.");
        dialog.Dispose();
        Native.Check(token.IsCancellationRequested && request.IsExited && request.Result is OperationCanceledException,
            "Disposing the dialog did not cancel the active device request.");
        VisualAssetChecks.Pump(() => worker.IsCompleted && presenter?.IsCompleted == true, "The disposed device prompt kept polling.", 2000);
        worker.GetAwaiter().GetResult();
        presenter!.GetAwaiter().GetResult();
        Native.Check(request.Result is OperationCanceledException, "Late device polling changed the canceled result.");
    }

    private static void CheckClassic(MicrosoftLoginFailure failure) {
        int calls = 0;
        Task<IReadOnlyList<MicrosoftLoginProbe>> Probe(MicrosoftLoginStage stage, CancellationToken token) {
            calls++;
            token.ThrowIfCancellationRequested();
            Native.Check(stage == MicrosoftLoginStage.Xsts, "The UI did not preserve the failing endpoint.");
            return Task.FromResult<IReadOnlyList<MicrosoftLoginProbe>>(Failed);
        }
        var body = new classic::PCL.MicrosoftLoginDialog(failure, Probe);
        body.Measure(new Size(430, double.PositiveInfinity));
        string Summary() => string.Join(" ", Text(body));
        CheckFailure(Summary(), calls);
        var task = body.DiagnoseAsync();
        VisualAssetChecks.Pump(() => task.IsCompleted, "The login diagnostic did not finish.", 3000);
        task.GetAwaiter().GetResult();
        Native.Check(calls == 1 && Summary().Contains("已收到响应") && Summary().Contains("使用代理") &&
            Summary().Contains("HTTP 401"), "The classic login diagnostic lost service reachability or proxy context.");
        Native.Check(!Summary().Contains("Refused"), "Classic login diagnosis displayed the raw failure kind.");
        CheckReport(body.ReportText(), Failed, failure);
        // The classic host disables its outer scrollbar and constrains the entire body.
        var viewport = new Rect(0, 0, 370, 305);
        body.MaxHeight = viewport.Height;
        body.Measure(viewport.Size);
        body.Arrange(viewport);
        body.UpdateLayout();
        foreach (string action in new[] { "MicrosoftLogin.Diagnose", "MicrosoftLogin.Copy" }) {
            var button = GlassFeedbackChecks.Visuals(body).OfType<FrameworkElement>()
                .Single(element => AutomationProperties.GetAutomationId(element) == action);
            var bounds = button.TransformToAncestor(body).TransformBounds(new Rect(button.RenderSize));
            Native.Check(button.Visibility == Visibility.Visible && button.IsEnabled && bounds.Width > 0 &&
                bounds.Height > 0 && viewport.Contains(bounds), $"The classic diagnosis clipped {action} at {bounds}.");
        }
    }

    private static void CheckFailure(string summary, int calls) =>
        Native.Check(calls == 0 && summary.Contains("XSTS") && summary.Contains("拒绝") &&
            !summary.Contains("详细错误信息") && !summary.Contains("System.") && !summary.Contains("Refused"),
            "The failure view displayed a stack trace, lost the summary or started a network check without a click.");

    private static void CheckClosing(MicrosoftLoginFailure failure, bool old) {
        int starts = 0;
        CancellationToken observed = default;
        async Task<IReadOnlyList<MicrosoftLoginProbe>> Blocked(MicrosoftLoginStage _, CancellationToken token) {
            starts++;
            observed = token;
            await Task.Delay(Timeout.Infinite, token);
            return [];
        }
        FrameworkElement closing = old ? new classic::PCL.MicrosoftLoginDialog(failure, Blocked) :
            new MicrosoftLoginDialog(failure, Blocked);
        Task Start() => (Task)Native.Call(closing.GetType(), "DiagnoseAsync", closing)!;
        var inflight = Start();
        Native.Check(Start().IsCompleted && starts == 1, "Multiple checks ran at once.");
        closing.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        VisualAssetChecks.Pump(() => inflight.IsCompleted, "Closing did not cancel the check.", 2000);
        Native.Check(observed.IsCancellationRequested && inflight.IsCompletedSuccessfully, "Canceled check updated a closed dialog.");
    }

    private static void CheckModern(GlassLauncherView view, MicrosoftLoginFailure failure, string? directory, bool dark, bool narrow = false) {
        var stage = new Grid { Resources = view.Resources };
        stage.SetResourceReference(Panel.BackgroundProperty, "GlassMainBrush");
        GlassMaterial.SetIsEnabled(stage, true);
        GlassMaterial.SetFallbackColor(stage, GlassTheme.For(dark).Main);
        var window = new Window { Content = stage, Width = narrow ? 525 : 820, Height = narrow ? 480 : 710, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Top = -30000, Left = -30000 };
        try {
            window.Show();
            Exercise(failure);
            Exercise(null);
        } finally {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }

        void Exercise(MicrosoftLoginFailure? problem) {
            var calls = new List<MicrosoftLoginStage>();
            var first = new TaskCompletionSource<IReadOnlyList<MicrosoftLoginProbe>>();
            var retry = new TaskCompletionSource<IReadOnlyList<MicrosoftLoginProbe>>();
            Task<IReadOnlyList<MicrosoftLoginProbe>> Probe(MicrosoftLoginStage step, CancellationToken token) {
                token.ThrowIfCancellationRequested();
                calls.Add(step);
                return problem == null ? Task.FromResult<IReadOnlyList<MicrosoftLoginProbe>>(Healthy) :
                    calls.Count == 1 ? first.Task : retry.Task;
            }
            var copies = new List<string>();
            var body = new MicrosoftLoginDialog(problem, Probe, copies.Add);
            using var dialog = Native.Dialog(new ModMain.MyMsgBoxConverter {
                Title = LauncherText.Get(problem == null ? "登录网络诊断" : "正版登录失败"), Text = "", Button1 = "确定", ContentFactory = () => body
            });
            stage.Children.Add(dialog);
            try {
                VisualAssetChecks.Pump(() => body.IsLoaded, "Login dialog did not load.");
                window.UpdateLayout();
                Button FindButton(string id) => GlassFeedbackChecks.Visuals(dialog).OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "MicrosoftLogin." + id);
                var diagnose = FindButton("Diagnose");
                var copy = FindButton("Copy");
                foreach (var button in new[] { diagnose, copy }) {
                    var label = GlassFeedbackChecks.Visuals(button).OfType<TextBlock>().First();
                    Native.Check(label.Foreground is SolidColorBrush foreground && button.Foreground is SolidColorBrush owner &&
                        foreground.Color == owner.Color, "Footer label did not follow the current palette.");
                }
                void CheckCopy(MicrosoftLoginProbe[] probes) {
                    int before = copies.Count;
                    int requests = calls.Count;
                    Click(copy);
                    Native.Check(calls.Count == requests && copies.Count == before + 1 && copies[^1] == body.ReportText(),
                        "Copy repeated a check or did not send the current report.");
                    CheckReport(copies[^1], probes, problem);
                }
                if (problem == null) {
                    Native.Check(calls.SequenceEqual([MicrosoftLoginStage.DeviceCode]), "Standalone diagnosis did not run once on load.");
                    CheckCopy(Healthy);
                    Capture("login-healthy");
                    return;
                }
                if (!narrow) CheckFailure(VisibleText(body), calls.Count);
                else Native.Check(VisibleText(body).Contains("Connection refused"), "English error was missing.");
                Native.Check(Math.Abs(diagnose.TranslatePoint(new Point(), dialog).Y - copy.TranslatePoint(new Point(), dialog).Y) < 2,
                    "The diagnostic and copy commands wrapped onto separate rows.");
                CheckCopy([]);
                Capture("login-error");
                Click(diagnose);
                Native.Check(!diagnose.IsEnabled && !copy.IsEnabled && body.DiagnoseAsync().IsCompleted &&
                    calls.SequenceEqual([MicrosoftLoginStage.Xsts]), "Duplicate or misdirected checks while diagnosis is running.");
                Capture("login-checking");
                first.SetResult(Failed);
                VisualAssetChecks.Pump(() => diagnose.IsEnabled && copy.IsEnabled, "Login diagnosis did not finish.");
                window.UpdateLayout();
                CheckCopy(Failed);
                Native.Check(!VisibleText(body).Contains("Refused"), "Modern login diagnosis displayed the raw failure kind.");
                VisualAssetChecks.Drain();
                Capture("login-diagnosis");
                foreach (var probe in Failed) {
                    var row = GlassFeedbackChecks.Visuals(body).OfType<Expander>()
                        .Single(item => AutomationProperties.GetAutomationId(item) == "MicrosoftLogin.Probe." + probe.Host);
                    Native.Check(!row.IsExpanded, $"Technical details for {probe.Host} were expanded by default.");
                    row.IsExpanded = true;
                    window.UpdateLayout();
                    string details = VisibleText(row);
                    Native.Check(details.Contains(probe.Host) && details.Contains(probe.Route) &&
                        (probe.Status == null || details.Contains($"HTTP {probe.Status}")), $"Missing details for {probe.Host}.");
                    if (probe.Failure != null) Capture("login-diagnosis-details");
                    row.IsExpanded = false;
                }
                Native.Check(calls.Count == 1, "Reading or copying a result repeated the network check.");
                Click(diagnose);
                window.UpdateLayout();
                Native.Check(!diagnose.IsEnabled && !copy.IsEnabled &&
                    GlassFeedbackChecks.Visuals(body).OfType<Expander>().Count() == Failed.Length,
                    "Retry collapsed the old results or left report commands enabled.");
                retry.SetResult(Healthy);
                VisualAssetChecks.Pump(() => diagnose.IsEnabled && copy.IsEnabled, "Login recheck did not finish.");
                window.UpdateLayout();
                Native.Check(calls.SequenceEqual([MicrosoftLoginStage.Xsts, MicrosoftLoginStage.Xsts]),
                    "Retry did not run exactly once for the original service.");
                CheckCopy(Healthy);
                Native.Check(VisibleText(body).Contains(LauncherText.Get("登录站点均有响应")),
                    "The recovered state kept the previous failure headline.");
                Capture("login-recovered");
            } finally { stage.Children.Remove(dialog); }
        }

        void Capture(string name) {
            if (directory == null) return;
            window.UpdateLayout(); VisualAssetChecks.Observe(650); VisualAssetChecks.Drain();
            var image = new RenderTargetBitmap((int)stage.ActualWidth, (int)stage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(stage);
            VisualAssetChecks.Save(image, Path.Combine(directory, name + (narrow ? "-narrow.png" : dark ? ".png" : "-light.png")));
        }
    }

    private static void Click(Button button) {
        Native.Check(button.IsVisible && button.IsEnabled && button.ActualWidth > 0 && button.ActualHeight > 0,
            $"Unavailable login action: {AutomationProperties.GetAutomationId(button)}.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void CheckReport(string report, MicrosoftLoginProbe[] probes, MicrosoftLoginFailure? failure) {
        Native.Check(!report.Contains("System.") && (failure == null ? !report.Contains("Refused") :
            report.Contains("xsts.auth.xboxlive.com:443") && report.Contains("Refused")), "Report leaked a stack or lost the original cause.");
        string[] lines = report.Split('\n').Where(line => Failed.Any(p => line.StartsWith(p.Host + " ", StringComparison.Ordinal))).ToArray();
        Native.Check(lines.Length == probes.Length, "Report kept stale probes or dropped a service.");
        foreach (var probe in probes)
            Native.Check(lines.Count(line => line.Contains(probe.Host) && line.Contains(probe.Result) && line.Contains(probe.Route) &&
                line.Contains($"{probe.ElapsedMs} ms") && (probe.Status == null || line.Contains($"HTTP {probe.Status}"))) == 1,
                $"Incorrect login report line for {probe.Host}.");
    }

    private static string VisibleText(DependencyObject root) => string.Join(" ", GlassFeedbackChecks.Visuals(root)
        .OfType<TextBlock>().Where(block => block.IsVisible).Select(block => block.Text));

    private static IEnumerable<string> Text(DependencyObject root) {
        if (root is TextBlock text) yield return text.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var label in Text(child)) yield return label;
    }
}
