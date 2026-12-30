using System;
using System.Collections.Generic;
using System.Threading;

namespace PCLCS.Loaders;

// LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983 ModLoader.vb and
// LoaderFileOperation.vb are the behavior source under the LF repository LICENCE.
// PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8 supplies the original loader;
// LF's file guards/late closure/StartIfNeeded/InterruptOnCancel additions remain.
// CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModLoader.cs was reviewed
// as C# organization reference (CE Plain Craft Launcher 2/LICENCE; LF LICENCE). Its Task/Abort
// scheduler and token state do not replace LF's real Thread/identity semantics.
public enum LegacyLoaderKind { Other, Task, Combo, Worker, Download }
public enum LegacyLoaderFolderRunType { RunOnUpdated, ForceRun, UpdateOnly }

public sealed class LegacyLoaderHost<TLoader, TState, TLoadingState> {
    public TState Waiting = default!, Loading = default!, Finished = default!, Failed = default!, Canceled = default!;
    public Func<int> NewUuid = null!;
    public Func<long> Clock = () => Environment.TickCount64;
    public Func<bool> DebugFinishDelay = () => false;
    public Func<int, int, int> RandomInteger = null!;
    public Action<Action> RunInThread = work => work();
    public Func<object, LegacyLoaderKind> Kind = null!;
    public Func<object, bool> IsDownloadInput = null!;
}

/// <summary>Selects the legacy input source without invoking or scheduling it.</summary>
public static class LegacyLoaderInput {
    public static Func<T>? Select<T>(T input, Func<object?>? stored, Func<T>? supplied = null) {
        // VB casts the stored delegate itself, even when a non-default value
        // will suppress the read. Never box or convert the delegate's result.
        var source = supplied ?? (Func<T>?)(object?)stored;
        return input is null || (default(T) is not null && input.Equals(default(T))) ? source : null;
    }
}

public interface ILegacyLoaderTaskData<TTask, TIn, TOut> {
    ThreadPriority CoreThreadPriority { get; set; }
    Action<TTask>? CoreLoadDelegate { get; set; }
    // A plain task already has its full input. Adapters may capture a typed
    // snapshot here, before the scheduler rechecks cancellation and ownership.
    TIn CaptureInput(TIn input) => input;
    int CoreReloadTimeout { get; set; }
    long CoreLastFinishedTime { get; set; }
    Thread? CoreLastRunningThread { get; set; }
    bool CoreInterruptOnCancel { get; set; }
    TIn CoreInput { get; set; }
    TOut CoreOutput { get; set; }
}
public interface ILegacyLoaderComboData<TLoader, TIn> {
    List<TLoader> CoreLoaders { get; set; }
    TIn CoreInput { get; set; }
}
