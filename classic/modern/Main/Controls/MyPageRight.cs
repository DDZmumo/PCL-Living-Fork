using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.VisualBasic.CompilerServices;
using PCLLF.Presentation.Controls;

namespace PCL
{

    public class MyPageRight : MyPageRightView
    {
        static MyPageRight()
        {
            PresentationRuntime.EnsureConfigured();
        }
        private static new readonly DependencyProperty PanScrollProperty = MyPageRightView.PanScrollProperty;
        public new enum PageStates
        {
            Empty,
            LoaderWait,
            LoaderEnter,
            LoaderStayForce,
            LoaderStay,
            LoaderExit,
            ContentEnter,
            ContentStay,
            ContentExit,
            PageExit
        }
        public PageStates PageState
        {
            get
            {
                return (PageStates)(int)NativePageState;
            }
            set
            {
                NativePageState = (MyPageRightView.PageStates)(int)value;
            }
        }
        public new event PageEnterEventHandler PageEnter;

        public new delegate void PageEnterEventHandler();
        public new event PageExitEventHandler PageExit;

        public new delegate void PageExitEventHandler();
        protected override void OnPageEnter()
        {
            PageEnter?.Invoke();
        }
        protected override void OnPageExit()
        {
            PageExit?.Invoke();
        }
        protected override bool UseProjectedNavigation => ModMain.FrmMain?.GlassShellActive == true;
        protected override void UiPost(Action Work)
        {
            ModBase.RunInUi(Work);
        }
        protected override void UiWait(Action Work)
        {
            ModBase.RunInUiWait(Work);
        }
        private volatile bool loaderBindingsReleased;
        private Action detachLoaders;
        internal void ReleaseLoaderBindings()
        {
            loaderBindingsReleased = true;
            var detach = detachLoaders;
            detachLoaders = null;
            detach?.Invoke();
            // A preview-finish callback may be waiting for an animation which was retired with this window.
            if (PageState is PageStates.PageExit or PageStates.ContentExit) PageState = PageStates.Empty;
        }

        // Instance views observe the shared loader only while mounted. Other panels keep
        // their existing in-window caches until the shell hands off to its replacement.
        protected virtual bool DetachSharedLoader => false;
        private void TrackLoader(Action attach, Action detach)
        {
            if (loaderBindingsReleased) return;
            if (!DetachSharedLoader) {
                attach();
                detachLoaders += detach;
                return;
            }
            bool attached = false;
            void Attach(object sender, RoutedEventArgs args) {
                if (attached || loaderBindingsReleased) return;
                attached = true;
                attach();
            }
            void Detach(object sender, RoutedEventArgs args) {
                if (!attached) return;
                attached = false;
                detach();
            }
            Loaded += Attach;
            Unloaded += Detach;
            if (IsLoaded) Attach(this, null);
            detachLoaders += () => {
                Loaded -= Attach;
                Unloaded -= Detach;
                Detach(this, null);
            };
        }

        private void ConnectLoader(PageLoaderBinding binding, MyLoading indicator, ModLoader.LoaderBase loader)
        {
            binding.ConnectPreviewFinish = callback => {
                void Finish(ModLoader.LoaderBase _) { if (!loaderBindingsReleased) callback(); }
                TrackLoader(() => loader.PreviewFinish += Finish, () => loader.PreviewFinish -= Finish);
            };
            binding.ConnectState = callback => {
                void Changed(ModLoader.LoaderBase _, ModBase.LoadState next, ModBase.LoadState old) {
                    if (!loaderBindingsReleased) callback((PageLoaderState)(int)next, (PageLoaderState)(int)old);
                }
                TrackLoader(() => loader.OnStateChangedUi += Changed, () => loader.OnStateChangedUi -= Changed);
            };
            binding.SetLoadingState = () => TrackLoader(() => indicator.State = loader, indicator.DetachLoadingTrigger);
            binding.ConnectClick = callback => indicator.Click += (_, _) => callback();
        }

        public void PageLoaderInit<TIn, TOut>(MyLoading LoaderUi, FrameworkElement PanLoader, FrameworkElement PanContent, FrameworkElement PanAlways, ModLoader.LoaderTask<TIn, TOut> RealLoader, Action<ModLoader.LoaderTask<TIn, TOut>> FinishedInvoke = null, Func<TIn> InputInvoke = null, bool AutoRun = true, bool ProjectContent = false)
        {
            var Binding = new PageLoaderBinding()
            {
                Original = RealLoader,
                ReadState = new Func<PageLoaderState>(() => (PageLoaderState)(int)RealLoader.State),
                Start = new Action<object, bool>((Input, Force) => RealLoader.Start(Input, IsForceRestart: Force)),
                ProjectContent = ProjectContent,
                UsesStartGetInput = true,
                InitialInput = new Func<object>(() => RealLoader.StartGetInput(default, InputInvoke)),
                StartGetInput = new Func<object, object>(Input => NewLateBinding.LateGet(RealLoader, null, "StartGetInput", new[] { Input, InputInvoke }, null, null, null)),
                InputInvoke = InputInvoke is null ? null : new Func<object>(() => InputInvoke()),
                Finished = FinishedInvoke is null ? null : new Action(() => { if (!loaderBindingsReleased) FinishedInvoke(RealLoader); })
            };
            ConnectLoader(Binding, LoaderUi, RealLoader);
            InitializeLoader(Binding, PanLoader, PanContent, PanAlways, AutoRun);
        }
        public void PageLoaderInit<TIn>(MyLoading LoaderUi, FrameworkElement PanLoader, FrameworkElement PanContent, FrameworkElement PanAlways, ModLoader.LoaderCombo<TIn> RealLoader, Action<ModLoader.LoaderCombo<TIn>> FinishedInvoke = null, Func<TIn> InputInvoke = null, bool AutoRun = true)
        {
            var Binding = new PageLoaderBinding()
            {
                Original = RealLoader,
                ReadState = new Func<PageLoaderState>(() => (PageLoaderState)(int)RealLoader.State),
                Start = new Action<object, bool>((Input, Force) => RealLoader.Start(Input, IsForceRestart: Force)),
                UsesStartGetInput = false,
                InputInvoke = InputInvoke is null ? null : new Func<object>(() => InputInvoke()),
                Finished = FinishedInvoke is null ? null : new Action(() => { if (!loaderBindingsReleased) FinishedInvoke(RealLoader); })
            };
            ConnectLoader(Binding, LoaderUi, RealLoader);
            InitializeLoader(Binding, PanLoader, PanContent, PanAlways, AutoRun);
        }
        public new void PageLoaderRestart(object Input = null, bool IsForceRestart = true)
        {
            base.PageLoaderRestart(Input, IsForceRestart);
        }
        public new void TriggerEnterAnimation(params FrameworkElement[] Elements)
        {
            base.TriggerEnterAnimation(Elements);
        }
        public new void TriggerExitAnimation(params FrameworkElement[] Elements)
        {
            base.TriggerExitAnimation(Elements);
        }
        internal new IEnumerable<FrameworkElement> GetAllAnimControls(FrameworkElement Element, bool IgnoreInvisibility = false)
        {
            return base.GetAllAnimControls(Element, IgnoreInvisibility);
        }
    }
}
