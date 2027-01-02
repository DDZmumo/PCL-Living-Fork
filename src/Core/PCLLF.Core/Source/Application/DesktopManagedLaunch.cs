// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace PCLCS.Applications;

/// <summary>The adopted projection the user actually saw in the installed-instance list.</summary>
public sealed record DesktopManagedSelection(string Root, string Instance, Guid Id, long Generation,
    string PrimarySha256, string GameRootLeaf);

/// <summary>Live launch data. Never part of the installed instance, the plan or a saved account.</summary>
public sealed class DesktopManagedLogin(AccountProvider provider, MmcRuntimeAccountSnapshot account,
    LaunchAccess access, Action revalidate) {
    internal AccountProvider Provider => provider;
    internal MmcRuntimeAccountSnapshot Account => account;
    internal Action Revalidate => revalidate;
    internal LaunchAccess Access => access;
    public string? Server { internal get; init; }
    public string? Metadata { internal get; init; }
    // Open only after package-command consent. No URL, PID or Java agent from a pack.
    public Func<CancellationToken, Task<LocalSkinServiceProcess?>>? OpenLocalSkin { internal get; init; }
    public Action? OnSkinUnavailable { internal get; init; }
    public bool Fullscreen { internal get; init; }
    public bool MaximizeWindow { internal get; init; }
    public Action<bool>? OnWindowResolved { internal get; init; }
    public bool DisableJavaWrapper { internal get; init; }
    public bool DisableKeybindPatch { internal get; init; }
    public ImmutableArray<string> ExtraJvm { internal get; init; } = [];
    public ImmutableArray<string> ExtraGame { internal get; init; } = [];
    public Action<LaunchLifetime>? OnReserved { internal get; init; }
    public Func<string, Version, CancellationToken, Task>? ReviewBeforeLaunch { internal get; init; }
    // One launch only. Never import a trust decision from a pack, Setup.ini or another desktop.
    public Func<MmcCommandReview, CancellationToken, Task<bool>>? ReviewPackageCommands { internal get; init; }
    public Func<string, string>? Redact { get; internal set; }
    public GameOutputSink? Output { internal get; init; }
    public override string ToString() => "Desktop managed login [redacted]";
}

public sealed partial class InstalledGameService {
    // The ordinary headless APIs must still require the empty-workspace marker.
    // Desktop admission only grants access to the single adopted MMC projection.
    private sealed class ManagedScope(LauncherWorkspace? workspace, DesktopManagedSelection? selection,
        DirectoryBinding? root) {
        public string Root => workspace?.Root ?? root!.PhysicalPath;
        public bool Desktop => selection != null;
        public void Validate() {
            if (workspace != null) workspace.Validate();
            else root!.Validate();
        }

        public void Check(string path) {
            if (workspace != null) { workspace.Check(path); return; }
            var folder = Path.Combine(Root, "versions", selection!.Instance);
            string relative = Path.GetRelativePath(folder, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("路径超出已选择的 MMC 实例。");
            MmcInstancePaths.EnsureNoLinks(path);
        }

        public void VerifyWorld(string game, string world) =>
            QuickPlayWorldRules.WorldPath(game, world, (_, path) => Check(Path.Combine(path, "level.dat")));

        public MmcMutableRuntimeAuthority Authority => workspace != null
            ? MmcMutableRuntimeAuthority.ForWorkspace(workspace) : MmcMutableRuntimeAuthority.Default;
        public MmcJavaPinStore Pins => new(workspace != null ? workspace.Resolve("runtime", ".pcllf-mmc-pins")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "runtime", ".pcllf-mmc-pins"));

        public static (ManagedScope Scope, MmcInstanceInspection Inspection) DesktopSelection(DesktopManagedSelection expected, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            string id = expected.Instance;
            if (!Path.IsPathFullyQualified(expected.Root) || string.IsNullOrWhiteSpace(id) || id is "." or ".." ||
                id.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || id.EndsWith('.') || id.EndsWith(' ') ||
                id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || expected.Id == Guid.Empty)
                throw new InvalidDataException("无效的 MMC 实例路径或身份。");
            MmcInstancePaths.EnsureNoLinks(expected.Root);
            var scope = new ManagedScope(null, expected, DirectoryBinding.Capture(expected.Root));
            var path = Path.Combine(scope.Root, "versions", id);
            scope.Check(path);
            var folder = DirectoryBinding.Capture(path);
            var inspection = MmcInstanceInspector.Read(path);
            scope.Validate();
            folder.Validate();
            if (!inspection.IsConsistent || inspection.Definition?.InstanceId != expected.Id ||
                inspection.Definition.Generation != expected.Generation || inspection.PrimarySha256 != expected.PrimarySha256 ||
                inspection.Paths?.GameRootLeaf != expected.GameRootLeaf || !PathUtils.IsSame(inspection.Paths.InstanceRoot, path))
                throw new IOException("MMC 实例身份或已发布环境已更改，请刷新实例列表。");
            return (scope, inspection);
        }
    }

    public static Task<ManagedGamePlan> InspectDesktopManagedAsync(LauncherSession session,
        DesktopManagedSelection selection, CancellationToken token) {
        var (scope, inspection) = ManagedScope.DesktopSelection(selection, token);
        return InspectManagedCoreAsync(session, scope, inspection, token);
    }

    public static Task<LaunchSummary> LaunchDesktopManagedAsync(LauncherSession session, DesktopManagedSelection selection,
        InstalledGameOptions options, DesktopManagedLogin login, bool planOnly, CancellationToken token) {
        ValidateOptions(options);
        if (options.Instance != selection.Instance || string.IsNullOrWhiteSpace(options.JavaPath) ||
            login.Provider is not (AccountProvider.Microsoft or AccountProvider.Offline or AccountProvider.Auth) || login.Provider == AccountProvider.Auth && login.Server == null ||
            login.Provider != AccountProvider.Auth && login.Server != null ||
            login.OpenLocalSkin != null && login.Provider != AccountProvider.Offline)
            throw new InvalidDataException("请重新选择启动实例、账号和 Java。");
        if (login.Access is not (LaunchAccess.Demo or LaunchAccess.Proceed)) throw new OperationCanceledException(token);
        login.Revalidate();
        var (scope, inspection) = ManagedScope.DesktopSelection(selection, token);
        return LaunchManagedCoreAsync(session, scope, options, inspection, planOnly, token, login);
    }

    // Use only LF's reviewed, embedded agent. Never accept a path or agent from instance metadata.
    public static MmcInstanceLaunchSupportInput AuthenticationSupport() {
        using var stream = typeof(InstalledGameService).Assembly.GetManifestResourceStream(@"Launch\authlib-injector.jar")
            ?? throw new IOException("缺少外置登录组件。");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        const string hash = "9c7f4343e6c82034958ffb48c14a2cb0c85928be7283103ce17da00c6d5a7b10";
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
            throw new IOException("外置登录组件校验失败。");
        return new("authlib-injector.jar", bytes, hash);
    }
}
