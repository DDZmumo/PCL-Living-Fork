// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using PCLCS.Applications;

// Activated only in the isolated test child process. The actual Headless Main
// runs after this hook and must discover the instance committed by the session.
internal static class StartupHook {
    public static void Initialize() {
        string root = Environment.GetEnvironmentVariable("PCLLF_ARCH_TEST_ROOT") ?? throw new InvalidOperationException();
        CheckThread();
        // A collectible plugin can disappear before ProcessExit. Record it at load time.
        var loaded = new ConcurrentDictionary<string, byte>();
        AppDomain.CurrentDomain.AssemblyLoad += (_, e) => loaded.TryAdd(e.LoadedAssembly.GetName().Name!, 0);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) loaded.TryAdd(assembly.GetName().Name!, 0);
        // A message pump, Dispatcher or synchronization context is never installed.
        // The parent bounds the entire process so a blocking callback fails the test.
        Task.Run(() => Exercise(root)).GetAwaiter().GetResult();
        CheckThread();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => {
            CheckThread();
            File.WriteAllText(Path.Combine(root, "proof.json"), JsonSerializer.Serialize(new {
                entry = Assembly.GetEntryAssembly()!.Location,
                core = typeof(LauncherSession).Assembly.Location,
                id = typeof(LauncherSession).Assembly.ManifestModule.ModuleVersionId,
                loaded = loaded.Keys.Order().ToArray()
            }));
        };
    }

    private static void CheckThread() {
        if (SynchronizationContext.Current != null || TaskScheduler.Current != TaskScheduler.Default)
            throw new InvalidOperationException("Business work acquired a synchronization context or a custom scheduler.");
    }

    private static async Task Exercise(string root) {
        CheckThread();
        var session = new LauncherSession();
        foreach (var service in new object[] { session, session.Accounts, session.Tasks, session.Instances, session.Platform })
            if (service.GetType().Assembly != typeof(LauncherSession).Assembly)
                throw new InvalidOperationException("A default session service came from a different assembly.");
        using (var first = session.Accounts.Begin(new(AccountProvider.Offline, "Before"))) {
            var account = session.Accounts.AuthorizeOffline("After", new Version(20, 0, 3));
            if (account.Name != "After" || !first.Token.IsCancellationRequested ||
                session.Accounts.ReadSnapshot()?.Task is not { State: ApplicationTaskState.Succeeded, IsSettled: true })
                throw new InvalidOperationException("Account replacement did not settle successfully without an attached UI.");
        }
        try {
            session.Accounts.AuthorizeOffline("Bad\"Name", new Version(20, 0, 3));
            throw new InvalidOperationException("Invalid offline identity was accepted.");
        } catch (ArgumentException) {
            if (session.Accounts.ReadSnapshot()?.Task is not { State: ApplicationTaskState.Failed, IsSettled: true })
                throw new InvalidOperationException("Account rejection was classified as cancellation.");
        }
        var workspace = LauncherWorkspace.Create(Path.Combine(root, "game"));
        var installer = new InstanceInstaller(session, workspace);
        var plan = installer.Prepare("local", Path.Combine(root, "local.zip"), null, default);
        var result = installer.Apply(plan, false, default);
        var entry = InstanceCatalogService.Scan(workspace.Root).Instances.Single();
        if (entry.Id != result.Target || entry.State == 0) throw new InvalidOperationException("Missing installed instance.");
        var launch = session.TryBeginLaunch(new(entry.Id, entry.Id)) ?? throw new InvalidOperationException("Launch admission failed.");
        if (!launch.RequestCancellation() || launch.RequestCancellation()) throw new InvalidOperationException("Duplicate cancellation.");
        launch.EndLaunch();
        await launch.Settled;
        await Task.Yield();
        CheckThread();
        if (session.Launching != null || !session.TryBeginCleanup()) throw new InvalidOperationException("Session retained a lease.");
        session.EndCleanup();
    }
}
