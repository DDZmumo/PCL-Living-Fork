using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using MeloongCore;

namespace PCLCS;

// Behavior: LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 ModWatcher.vb/ModCrash.vb.
// PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8 is the upstream source. LF's
// exactly-once stopped callbacks, healthy-run checks, recent changes and links stay.
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModWatcher.cs and CrashAnalysis/
// (Logs/CrashLogPreparer.cs, Presentation/CrashResultFormatter.cs, CrashFileIo.cs)
// were reviewed for C# organization only (CE Plain Craft Launcher 2/LICENCE; LF LICENCE). CE's
// revised classification, detection and presentation policies are not imported.
// Repository LF LICENCE applies; mechanical initial syntax conversion used
// ICSharpCode.CodeConverter 10.0.1.923, followed by explicit typed LF adaptation.
/// <summary>Sources for a crash analysis. Display and navigation belong to the caller.</summary>
public sealed class LegacyCrashHost<TInstance, TChanges> where TInstance : class where TChanges : class {
    public Func<string> RequestTaskTempFolder = null!;
    public Func<string>? TempPath;
    public Func<string> LauncherIssuesUrl = () => string.Empty;
    public Func<int>? NewUuid;
    public Func<TInstance, TChanges>? BuildRecentChanges;
    public Func<string, TChanges, string> AppendRecentAnalysis = null!;
    public Func<TChanges, bool> HasBaseline = null!;
    public Func<TChanges, int, string> ChangesText = null!;
    public Func<string, char, string> FilterUserName = LegacyMinecraftText.FilterUserName;
    public Func<string, char, string>? FilterAccessToken;
}
public interface ILegacyWatcherData<TInstance, TLoader, TState> {
    Process CoreGameProcess { get; set; }
    TInstance CoreInstance { get; set; }
    TLoader CoreLoader { get; set; }
    TState CoreState { get; set; }
    List<string> CoreWaitingLog { get; set; }
    ConcurrentQueue<string> CoreLatestLog { get; set; }
}
public class LegacyWatcherHost<TWatcher, TInstance, TLoader, TState>
    where TWatcher : ILegacyWatcherData<TInstance, TLoader, TState> {
    public TState Loading = default!, Running = default!, Crashed = default!, Ended = default!, Canceled = default!;
    public Func<List<TWatcher>> ReadWatchers = null!;
    public Action<List<TWatcher>> WriteWatchers = null!;
    public Action<bool> WriteHasRunningMinecraft = null!;
    public Action<string, LogLevel> LaunchLog = null!;
    public Action<Action, string> RunInNewThread = null!;
    public Action<bool, bool>? ActivityChanged;
    public bool SharedActivity;
    public Action<Applications.LaunchLifetime?, TInstance, Applications.GameNotice>? PublishGameNotice;
    public Func<int> WindowType = null!;
    public Func<TLoader, Process> LoaderInput = null!;
    public Func<TLoader, bool> LoaderCanceled = null!;
    public Action<TLoader, double> LoaderProgress = null!;
    public Action<TInstance, Process, bool> ProcessStopped = null!;
    public Action? VerifiedGameExit;
    public Action<string, string?, bool> MarkHealthy = null!;
    public Func<TInstance, DateTime> ReleaseTime = null!;
    public Func<TInstance, string> InstancePath = null!, IndiePath = null!, InstanceName = null!;
    public Func<string> BasePath = null!;
    public Action<Action<IntPtr, int>, int> EnumWindows = null!;
    public Func<IntPtr, StringBuilder, int, int> GetClassName = null!, GetWindowText = null!;
    public Action<IntPtr, string> SetWindowText = null!;
    public Action<IntPtr, uint> ShowWindow = null!;
    public Func<IntPtr, bool> IsWindowVisible = null!;
    public Func<IntPtr, int> GetWindowProcessId = null!;
}
