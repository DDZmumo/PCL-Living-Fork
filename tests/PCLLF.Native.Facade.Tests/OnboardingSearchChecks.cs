// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// Controlled completions deliberately ignore cancellation. No installation or external requests.
internal sealed class OnboardingSearchChecks : IOnboardingBackend {
    private readonly List<TaskCompletionSource<IReadOnlyList<OnboardingGameVersion>>> games = [];
    private readonly List<TaskCompletionSource<IReadOnlyList<OnboardingModpack>>> packs = [];
    private readonly List<TaskCompletionSource<IReadOnlyList<OnboardingLoaderVersion>>> loaders = [];
    private static Task<IReadOnlyList<T>> Pending<T>(List<TaskCompletionSource<IReadOnlyList<T>>> list) {
        var completion = new TaskCompletionSource<IReadOnlyList<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        list.Add(completion);
        return completion.Task;
    }
    public Task<IReadOnlyList<OnboardingGameVersion>> SearchGameVersionsAsync(string query, bool snapshots, CancellationToken token) => Pending(games);
    public Task<IReadOnlyList<OnboardingModpack>> SearchModpacksAsync(string query, CancellationToken token) => Pending(packs);
    public Task<IReadOnlyList<OnboardingLoaderVersion>> ListLoaderVersionsAsync(OnboardingLoader loader, string version, CancellationToken token) => Pending(loaders);
    public string SuggestInstanceName(OnboardingGameVersion game, OnboardingLoaderVersion? loader) => game.Id;
    internal OnboardingProgress Progress { get; set; } = new(OnboardingStep.Install);
    public OnboardingProgress ReadProgress() => Progress;
    public void SaveProgress(OnboardingProgress value) => Progress = value;
    internal OnboardingAccount Account { get; set; } = new(false, "", "离线登录", null);
    public OnboardingAccount ReadAccount() => Account;
    public Task<OnboardingResult> SignInMicrosoftAsync(Action<OnboardingDeviceCode> show, CancellationToken token) => throw new NotSupportedException();
    public Task<OnboardingResult> SignInOfflineAsync(string playerName, CancellationToken token) => throw new NotSupportedException();
    public Task<OnboardingResult> SignInExternalAsync(string server, string username, string password, CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<OnboardingGameVersion>> ListGameVersionsAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<OnboardingModpack>> ListModpacksAsync(CancellationToken token) => throw new NotSupportedException();
    public IOnboardingInstall InstallGame(OnboardingGameVersion version) => throw new NotSupportedException();
    public IOnboardingInstall InstallGame(OnboardingGameVersion version, OnboardingLoaderVersion? loader, string? name) => throw new NotSupportedException();
    public IOnboardingInstall InstallModpack(OnboardingModpack pack) => throw new NotSupportedException();

    internal static void Run() {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try { Exercise(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void Exercise() {
        var backend = new OnboardingSearchChecks();
        using var view = new GlassLauncherView();
        using var flow = (GlassOnboardingFlow)Activator.CreateInstance(typeof(GlassOnboardingFlow), Native.Flags, null,
            [FileTaskShell.Install(), view, backend, backend.ReadProgress()], null)!;
        var root = (Grid)Native.Call(typeof(GlassOnboardingFlow), "NewPageRoot", flow)!;
        Native.Set(flow, "_pageRoot", root);
        var page = (Grid)Native.Call(typeof(GlassOnboardingFlow), "InstallPage", flow)!;
        var window = new Window { Content = page, Width = 1000, Height = 800, Top = -30000, Left = -30000,
            ShowActivated = false, ShowInTaskbar = false };
        IEnumerable<T> Find<T>() => GlassFeedbackChecks.Visuals(page).OfType<T>();
        bool Has(string name) => Find<TextBlock>().Any(block => block.Text == name);
        void Click(string name) => Find<Button>().Single(b => AutomationProperties.GetName(b) == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try {
            window.Show();
            window.UpdateLayout();
            var field = Find<GlassSearchField>().Single();
            Find<TextBox>().Single(box => box.Parent == field).Text = "new";
            backend.games[0].SetResult([new("old", "stale-game", "", true)]);
            VisualAssetChecks.Observe(70);
            Native.Check(!Has("stale-game"), "An old result appeared during the search delay.");
            field.Submit();
            backend.games[^1].SetResult([new("new", "new-game", "", true)]);
            VisualAssetChecks.Pump(() => Has("new-game"), "latest version");
            Click("Fabric"); Click("Forge"); Click("Fabric");
            backend.loaders[2].SetResult([new(OnboardingLoader.Fabric, "latest", true, "")]);
            VisualAssetChecks.Pump(() => Find<ComboBox>().Any(box => box.Items.Count == 1), "current loader");
            backend.loaders[0].SetResult([new(OnboardingLoader.Fabric, "stale", true, "")]);
            backend.loaders[1].SetResult([]);
            VisualAssetChecks.Observe(80);
            Native.Check(Find<ComboBox>().Single().Items.Count == 1, "A previous loader request appended stale rows.");
            Find<OnboardingKit.Segmented>().Single().Select(1);
            VisualAssetChecks.Pump(() => Find<GlassSearchField>().Count() == 1 && Find<GlassSearchField>().Single() != field, "switch to packs");
            Find<GlassSearchField>().Single().Submit();
            backend.packs[^1].SetResult([new("new", "new-pack", "", "", null)]);
            VisualAssetChecks.Pump(() => Has("new-pack"), "latest modpack");
            backend.packs[0].SetResult([new("old", "stale-pack", "", "", null)]);
            int requests = backend.games.Count;
            field.Submit();
            VisualAssetChecks.Observe(80);
            Native.Check(Has("new-pack") && !Has("stale-pack") && requests == backend.games.Count, "A retired tab changed the active search.");
        } finally {
            window.Content = null;
            window.Close();
            VisualAssetChecks.Drain();
        }
    }
}
