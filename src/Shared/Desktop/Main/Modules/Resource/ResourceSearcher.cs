using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCL
{
    public class ResourceSearcher
    {
        public class SearchRequest : ResourceSearchRequestData<ResourceProject, SearchResult>
        {
            private readonly ResourceSearchLabels labels = new();
            internal void CancelLabels() => labels.Cancel();

            internal void ShowLoaderLabel(ResourceProject project, TextBlock target, string suffix = "")
            {
                if (!NeedsLoaderLabel(project)) return;
                target.Text = LauncherText.Get("兼容性待确认") + suffix;
                ApplyLabel(new WeakReference<TextBlock>(target), project.Id, suffix);
            }

            private async void ApplyLabel(WeakReference<TextBlock> row, string projectId, string suffix)
            {
                var value = await labels.ReadAsync(projectId).ConfigureAwait(false);
                if (value is null || labels.Canceled || !row.TryGetTarget(out var target)) return;
                void Apply() { if (!labels.Canceled) target.Text = value + suffix; }
                if (target.Dispatcher.CheckAccess()) Apply();
                else if (!target.Dispatcher.HasShutdownStarted) _ = target.Dispatcher.InvokeAsync(Apply);
            }

            internal void LoadLabels(Func<bool> canceled) => _ = labels.LoadAsync(Engine, this, canceled);
            public SearchRequest(ResourceTypes Type, SearchResult Storage, int TargetResultCount) : base(Type, Storage, TargetResultCount)
            {
            }
            public override bool Equals(object Obj)
            {
                return base.Equals(Obj as SearchRequest);
            }
            public override int GetHashCode()
            {
                return base.GetHashCode();
            }
            public static bool operator ==(SearchRequest Left, SearchRequest Right)
            {
                return EqualityComparer<SearchRequest>.Default.Equals(Left, Right);
            }
            public static bool operator !=(SearchRequest Left, SearchRequest Right)
            {
                return !(Left == Right);
            }
        }
        public class SearchResult : ResourceSearchResultData<ResourceProject>
        {
        }
        private static readonly ResourceSearchEngine<ResourceProject, SearchResult> Engine = new ResourceSearchEngine<ResourceProject, SearchResult>(new ResourceSearchHost<ResourceProject>()
        {
            CreateProject = new Func<JObject, ResourceProject>(Data => new ResourceProject(Data)),
            Request = new Func<string, JToken>(Url => ModDownload.DlModRequest(Url)),
            StartThread = new Func<Action, string, Thread>((Work, Name) => ModBase.RunInNewThread(() => Work(), Name)),
            SimplifyChinese = PCLCS.Platform.WindowsSearchText.SimplifyChinese,
            WikiEntries = new Func<List<WikiEntry>>(() => WikiEntry.All.Value),
            Info = new Action<string>(Message => Logger.Info(Message)),
            Warning = new Action<string>(Message => Logger.Warn(Message)),
            Warn = new Action<Exception, string>((ErrorValue, Message) => Logger.Warn(ErrorValue, Message))
        });
        public static ModLoader.LoaderTask<SearchRequest, int> GetLoader(Func<SearchRequest> InputDelegate,
            Action<SearchRequest, IReadOnlyList<ResourceProject>> ShowAvailable = null)
        {
            SearchRequest previous = null;
            return new ModLoader.LoaderTask<SearchRequest, int>("社区资源获取", task => {
                var input = task.Input;
                var old = Interlocked.Exchange(ref previous, input);
                if (!ReferenceEquals(old, input)) old?.CancelLabels();
                try { Run(task, input, ShowAvailable); }
                catch { input.CancelLabels(); throw; }
            }, InputDelegate) { ReloadTimeout = 60 * 1000 };
        }
        private static void Run(ModLoader.LoaderTask<SearchRequest, int> Task, SearchRequest input, Action<SearchRequest, IReadOnlyList<ResourceProject>> ShowAvailable)
        {
            Thread worker = Thread.CurrentThread;
            bool Canceled() => Task.IsCanceledWithThread(worker);
            Engine.Run(input, new ResourceSearchTask()
            {
                IsCanceled = Canceled,
                Progress = new Func<double>(() => Task.Progress),
                SetProgress = value => { if (!Canceled()) Task.Progress = value; }
            }, ShowAvailable is not null && input.PresentationPageSize > 0
                ? results => { if (!Canceled()) ShowAvailable(input, results); } : null);
            if (ShowAvailable is not null) input.LoadLabels(Canceled);
            else input.CancelLabels();
        }
    }
}
