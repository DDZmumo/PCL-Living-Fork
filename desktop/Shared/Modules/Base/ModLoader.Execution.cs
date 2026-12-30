// Shared LF ModLoader.cs adapters, original repository LICENCE.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS.Loaders;
#if PCLLF_CLASSIC
using IndicatorState = PCL.MyLoading.MyLoadingState;
#else
using IndicatorState = PCL.LauncherLoadingState;
#endif

namespace PCL
{
    // LF 的公开类型、事件委托、字段和原 UI/调度接线保留；完整加载器算法由 C# 承载。
    public static partial class ModLoader
    {
        // This adapter never crosses into the Core host or its task engines.
        internal sealed class DesktopLoaderHost
        {
            public Action<Action> RunInUi = work => ModBase.RunInUi(work);
            public Action<Action> RunInUiWait = work => ModBase.RunInUiWait(work);
            public Action RefreshExtraDownload = () => ModBase.RunInUi(() => {
                if (!detached) RefreshDownloadButton();
            });
        }

        internal static readonly DesktopLoaderHost Desktop = new();
        private static readonly LegacyLoaderHost<LoaderBase, ModBase.LoadState, IndicatorState> NativeLoaderHost = new()
        {
            Waiting = ModBase.LoadState.Waiting,
            Loading = ModBase.LoadState.Loading,
            Finished = ModBase.LoadState.Finished,
            Failed = ModBase.LoadState.Failed,
            Canceled = ModBase.LoadState.Canceled,
            NewUuid = ModBase.GetUuid,
            Clock = ModBase.GetTimeMs,
            DebugFinishDelay = () => Settings.Get<bool>("SystemDebugDelay"),
            RandomInteger = ModBase.RandomInteger,
            RunInThread = ModBase.RunInThread,
            Kind = NativeLoaderKind,
            IsDownloadInput = input => input is List<ModNet.NetFile>
        };
        private static LegacyLoaderKind NativeLoaderKind(object Loader)
        {
            if (GeneralUtils.IsGenericInstanceOf(Loader, typeof(LoaderTask<, >)))
                return LegacyLoaderKind.Task;
            if (GeneralUtils.IsGenericInstanceOf(Loader, typeof(LoaderCombo<>)))
                return LegacyLoaderKind.Combo;
            if (Loader is LoaderWorker)
                return LegacyLoaderKind.Worker;
            if (Loader is PCL.ModNet.LoaderDownload)
                return LegacyLoaderKind.Download;
            return LegacyLoaderKind.Other;
        }

        public abstract class LoaderBase : LegacyLoaderBase<LoaderBase, ModBase.LoadState, IndicatorState>, PCL.ILoadingTrigger
        {
            protected LoaderBase() : base(NativeLoaderHost)
            {
                StateChanged += PresentState;
            }

            public new bool IsLoader => base.IsLoader;

            private IndicatorState loadingState = IndicatorState.Stop;
            public IndicatorState LoadingState
            {
                get => loadingState;
                set
                {
                    if (loadingState == value) return;
                    var previous = loadingState;
                    loadingState = value;
                    LoadingStateChanged?.Invoke(value, previous);
                }
            }

            private void PresentState(LoaderBase loader, ModBase.LoadState next, ModBase.LoadState previous)
            {
                Desktop.RunInUi(() => {
                    // A restart may overtake the notification. Still deliver
                    // the event without rolling back the current indicator.
                    if (State == next)
                        LoadingState = next == ModBase.LoadState.Loading ? IndicatorState.Run :
                            next == ModBase.LoadState.Failed ? IndicatorState.Error : IndicatorState.Stop;
                    OnStateChangedUi?.Invoke(loader, next, previous);
                });
            }

            public Action<LoaderBase> OnStateChanged { set => OnStateChangedUi += (loader, _, _) => value(loader); }
            public new void OnTaskbarCompletion(Action<LoaderBase> work) =>
                base.OnTaskbarCompletion(loader => loader.ScheduleTaskbarWork(Desktop.RunInUi, () => work(loader)));

            public event OnStateChangedThreadEventHandler OnStateChangedThread;
            public delegate void OnStateChangedThreadEventHandler(LoaderBase Loader, ModBase.LoadState NewState, ModBase.LoadState OldState);
            public event OnStateChangedUiEventHandler OnStateChangedUi;
            public delegate void OnStateChangedUiEventHandler(LoaderBase Loader, ModBase.LoadState NewState, ModBase.LoadState OldState);
            public event PreviewFinishEventHandler PreviewFinish;
            public delegate void PreviewFinishEventHandler(LoaderBase Loader);
            public event PCL.ILoadingTrigger.LoadingStateChangedEventHandler LoadingStateChanged;
            public event PCL.ILoadingTrigger.ProgressChangedEventHandler ProgressChanged;
            protected override void ConnectThreadHandler(Action<LoaderBase, ModBase.LoadState, ModBase.LoadState> Handler)
            {
                OnStateChangedThread += (Loader, NewState, OldState) => Handler(Loader, NewState, OldState);
            }

            protected override void RaiseStateThread(LoaderBase Loader, ModBase.LoadState NewState, ModBase.LoadState OldState)
            {
                OnStateChangedThread?.Invoke(Loader, NewState, OldState);
            }

            protected override void RaiseProgress(double NewProgress, double OldProgress)
            {
                ProgressChanged?.Invoke(NewProgress, OldProgress);
            }

            protected override void RaisePreviewFinishCore(LoaderBase Loader)
            {
                PreviewFinish?.Invoke(Loader);
            }

            protected override void ApplyFileWorkloadGuard(Func<Action, Action> Wrap)
            {
                GuardFileWorkload(Wrap);
            }

            internal virtual void GuardFileWorkload(Func<Action, Action> Wrap)
            {
            }

            public abstract override void Start(object Input = null, bool IsForceRestart = false);
            public abstract override void Cancel();
            public abstract override void Failed(Exception Ex);
        }

        public class LoaderTask<TIn, TOut> : LoaderBase, ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>
        {
            protected internal ThreadPriority ThreadPriority;
            protected internal Action<LoaderTask<TIn, TOut>> LoadDelegate;
            protected internal Func<object> InputDelegate;
            // The launch may already own a stable login snapshot. Other
            // producers still use the original input source when needed.
            public Func<object> PreparedInput { get; init; }
            public int ReloadTimeout = -1;
            public long LastFinishedTime = 0L;
            public Thread LastRunningThread = null;
            internal bool InterruptOnCancel { get; set; } = true;

            public TIn Input = default;
            public TOut Output = default;
            private readonly LegacyLoaderTaskEngine<LoaderTask<TIn, TOut>, TIn, TOut, LoaderBase, ModBase.LoadState, IndicatorState> Native;
            public override bool? HasActiveWorkload => Native.HasActiveWorkload;
            public LoaderTask()
            {
                Native = new LegacyLoaderTaskEngine<LoaderTask<TIn, TOut>, TIn, TOut, LoaderBase, ModBase.LoadState, IndicatorState>(this);
                Native.InputRejected += (error, message) =>
                    Desktop.RunInUi(() => Logger.Instance.HandleBehavior(message, message, LogBehavior.Toast, error));
            }

            public LoaderTask(string Name, Action<LoaderTask<TIn, TOut>> LoadDelegate, Func<TIn> InputDelegate = null, ThreadPriority Priority = ThreadPriority.Normal) : this()
            {
                this.Name = Name;
                this.LoadDelegate = LoadDelegate;
                // VB stores this exact Func<TIn> reference under its erased Func<object> field.
                // Keep the runtime delegate type: LegacyLoaderInput performs the original strict inverse cast.
                this.InputDelegate = global::System.Runtime.CompilerServices.Unsafe.As<Func<TIn>, Func<object>>(ref InputDelegate);
                ThreadPriority = Priority;
            }

            public bool IsCanceled
            {
                get
                {
                    return Native.IsCanceled;
                }
            }

            public bool IsCanceledWithThread(Thread Thread)
            {
                return Native.IsCanceledWithThread(Thread);
            }

            internal Func<bool> CaptureCancellationCheck()
            {
                Thread worker = Thread.CurrentThread;
                return () => IsCanceledWithThread(worker);
            }

            public TIn StartGetInput(TIn Input = default, Func<TIn> InputDelegate = null)
            {
                if (InputDelegate is null && Input is null && PreparedInput?.Invoke() is TIn prepared) return prepared;
                var source = LegacyLoaderInput.Select(Input, this.InputDelegate, InputDelegate);
                if (source is not null) Desktop.RunInUiWait(() => Input = source());
                return Input;
            }

            public bool ShouldStart(ref TIn Input, bool IsForceRestart = false, bool IgnoreReloadTimeout = false)
            {
                return Native.ShouldStart(ref Input, IsForceRestart, IgnoreReloadTimeout);
            }

            protected override bool RecheckComboInput(object input, bool blocked, bool force, Func<bool> ownsRun) =>
                Native.RecheckComboInput(input, blocked, force, ownsRun);
            protected override LegacySharedTaskUpdate ScheduleSharedTask(object input, bool blocked, bool force,
                Action<LoaderBase, ModBase.LoadState, ModBase.LoadState> listener) =>
                Native.UpdateSharedTask(input, blocked, force, listener);

            protected override object ReadTaskOutput()
            {
                return Output;
            }

            protected override void StartFileWorkload(object input) => Native.Start(input, fileWorkload: true);

            public override void Start(object Input = null, bool IsForceRestart = false)
            {
                Native.Start(Input, IsForceRestart);
            }

            public override void Failed(Exception ex)
            {
                Native.Failed(ex);
            }

            public override void Cancel()
            {
                Native.Cancel();
            }

            internal override void GuardFileWorkload(Func<Action, Action> Wrap)
            {
                Native.GuardFileWorkload(Wrap);
            }

            private ThreadPriority CoreThreadPriority
            {
                get
                {
                    return ThreadPriority;
                }

                set
                {
                    ThreadPriority = value;
                }
            }

            ThreadPriority ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreThreadPriority { get => CoreThreadPriority; set => CoreThreadPriority = value; }

            private Action<LoaderTask<TIn, TOut>> CoreLoadDelegate
            {
                get
                {
                    return LoadDelegate;
                }

                set
                {
                    LoadDelegate = value;
                }
            }

            Action<LoaderTask<TIn, TOut>> ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreLoadDelegate { get => CoreLoadDelegate; set => CoreLoadDelegate = value; }

            TIn ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CaptureInput(TIn input) => StartGetInput(input);

            private int CoreReloadTimeout
            {
                get
                {
                    return ReloadTimeout;
                }

                set
                {
                    ReloadTimeout = value;
                }
            }

            int ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreReloadTimeout { get => CoreReloadTimeout; set => CoreReloadTimeout = value; }

            private long CoreLastFinishedTime
            {
                get
                {
                    return LastFinishedTime;
                }

                set
                {
                    LastFinishedTime = value;
                }
            }

            long ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreLastFinishedTime { get => CoreLastFinishedTime; set => CoreLastFinishedTime = value; }

            private Thread CoreLastRunningThread
            {
                get
                {
                    return LastRunningThread;
                }

                set
                {
                    LastRunningThread = value;
                }
            }

            Thread ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreLastRunningThread { get => CoreLastRunningThread; set => CoreLastRunningThread = value; }

            private bool CoreInterruptOnCancel
            {
                get
                {
                    return InterruptOnCancel;
                }

                set
                {
                    InterruptOnCancel = value;
                }
            }

            bool ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreInterruptOnCancel { get => CoreInterruptOnCancel; set => CoreInterruptOnCancel = value; }

            private TIn CoreInput
            {
                get
                {
                    return Input;
                }

                set
                {
                    Input = value;
                }
            }

            TIn ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreInput { get => CoreInput; set => CoreInput = value; }

            private TOut CoreOutput
            {
                get
                {
                    return Output;
                }

                set
                {
                    Output = value;
                }
            }

            TOut ILegacyLoaderTaskData<LoaderTask<TIn, TOut>, TIn, TOut>.CoreOutput { get => CoreOutput; set => CoreOutput = value; }
        }

        public class LoaderWorker : LoaderBase
        {
            public override bool? HasActiveWorkload => State == ModBase.LoadState.Loading || Worker?.Running == true;
            private IWorker _Worker;
            public virtual IWorker Worker
            {
                [MethodImpl(MethodImplOptions.Synchronized)]
                get
                {
                    return _Worker;
                }

                [MethodImpl(MethodImplOptions.Synchronized)]
                set
                {
                    if (_Worker != null)
                    {
                        _Worker.Succeeded -= Worker_Succeeded;
                        _Worker.Canceled -= Cancel;
                        _Worker.Failed -= Failed;
                    }

                    _Worker = value;
                    if (_Worker != null)
                    {
                        _Worker.Succeeded += Worker_Succeeded;
                        _Worker.Canceled += Cancel;
                        _Worker.Failed += Failed;
                    }
                }
            }

            private readonly LegacyLoaderWorkerEngine<LoaderBase, ModBase.LoadState, IndicatorState> Native;
            public LoaderWorker(string Name, IWorker Worker)
            {
                Native = new LegacyLoaderWorkerEngine<LoaderBase, ModBase.LoadState, IndicatorState>(this, () => this.Worker);
                this.Name = Name;
                this.Worker = Worker;
                Native.BindInitialProgress(Worker);
            }

            public override void Start(object Input = null, bool IsForceRestart = false)
            {
                Native.Start(Input, IsForceRestart);
            }

            private void Worker_Succeeded()
            {
                Native.Succeeded();
            }

            public override void Cancel()
            {
                Native.Cancel();
            }

            public override void Failed(Exception Ex)
            {
                Native.Failed(Ex);
            }
        }

        public class LoaderCombo<InputType> : LoaderBase, ILegacyLoaderComboData<LoaderBase, InputType>
        {
            public override bool? HasActiveWorkload {
                get {
                    if (State == ModBase.LoadState.Loading || Native.IsUpdating) return true;
                    bool unknown = false;
                    foreach (LoaderBase child in Loaders) {
                        bool? active = child.HasActiveWorkload;
                        if (active == true) return true;
                        if (active is null) unknown = true;
                    }
                    return unknown ? null : false;
                }
            }
            public List<LoaderBase> Loaders = new List<LoaderBase>();
            public InputType Input;
            private readonly LegacyLoaderComboEngine<LoaderCombo<InputType>, InputType, LoaderBase, ModBase.LoadState, IndicatorState> Native;
            public LoaderCombo(string Name, IEnumerable<LoaderBase> Loaders)
            {
                Native = new LegacyLoaderComboEngine<LoaderCombo<InputType>, InputType, LoaderBase, ModBase.LoadState, IndicatorState>(this);
                Native.Initialize(Name, Loaders);
                StateChanged += (_, next, _) => {
                    if (next is ModBase.LoadState.Finished or ModBase.LoadState.Failed)
                        Desktop.RefreshExtraDownload();
                };
            }

            public override double Progress
            {
                get
                {
                    return Native.Progress;
                }

                set
                {
                    Native.Progress = value;
                }
            }

            public override void InitParent(LoaderBase Parent)
            {
                Native.InitParent(Parent);
            }

            protected override void StartFileWorkload(object input) => Native.Start(input, fileWorkload: true);

            public override void Start(object Input = null, bool IsForceRestart = false)
            {
                Native.Start(Input, IsForceRestart);
            }

            public override void Cancel()
            {
                Native.Cancel();
            }

            public override void Failed(Exception Ex)
            {
                Native.Failed(Ex);
            }

            internal override void GuardFileWorkload(Func<Action, Action> Wrap)
            {
                Native.GuardFileWorkload(Wrap);
            }

            public static void GetLoaderList(object Loader, ref List<LoaderBase> List, bool RequireShow = true)
            {
                LegacyLoaderLists.Append(Loader, ref List, RequireShow, NativeLoaderHost.Kind);
            }

            public void GetLoaderList(ref List<LoaderBase> List, bool RequireShow = true)
            {
                Native.GetLoaderList(ref List, RequireShow);
            }

            public List<LoaderBase> GetLoaderList(bool RequireShow = true)
            {
                return Native.GetLoaderList(RequireShow);
            }

            private List<LoaderBase> CoreLoaders
            {
                get
                {
                    return Loaders;
                }

                set
                {
                    Loaders = value;
                }
            }

            List<LoaderBase> ILegacyLoaderComboData<LoaderBase, InputType>.CoreLoaders { get => CoreLoaders; set => CoreLoaders = value; }

            private InputType CoreInput
            {
                get
                {
                    return Input;
                }

                set
                {
                    Input = value;
                }
            }

            InputType ILegacyLoaderComboData<LoaderBase, InputType>.CoreInput { get => CoreInput; set => CoreInput = value; }
        }
    }
}
