using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>LF's existing Java settings, worker and download services. Presentation concerns stay in the caller.</summary>
public sealed class LegacyJavaHost<TInstance> where TInstance : class {
    public Func<string, TInstance?, string> ReadString = null!;
    public Func<string, TInstance, int> ReadInteger = null!;
    public Action<string, int, TInstance> WriteInteger = null!;
    public Func<TInstance, IConfigProvider> Config = null!;
    public Func<TInstance, McVersion> Version = null!;
    public Func<TInstance, string> VersionPath = null!;
    public Func<TInstance, string> InstanceName = null!;
    public Func<TInstance, string> VersionDisplayName = null!;
    public Func<TInstance, DateTime> ReleaseTime = null!;
    public Func<TInstance, JObject?> JsonObject = null!;
    public Func<TInstance, JObject?> JsonVersion = null!;
    public Func<bool> IsNideLogin = null!;
    // Read the original mutable WithEvents worker at the time of each operation.
    public Func<RedoableWorker> RefreshWorker = null!;
    public Func<Platform.IJavaDiscovery?>? JavaDiscovery;
    public Func<IEnumerable<string>, IEnumerable<string>, IEnumerable<string>> VersionListOrder = null!;
    public Func<IEnumerable<string>, IEnumerable<string>, IEnumerable<string>> SourceOrder = null!;
    public Func<IEnumerable<string>, string> RequestJson = null!;
    public Func<LegacyJavaDownloadPlan, LegacyJavaDownloadOperation> CreateDownload = null!;
}

public enum JavaCatalogChange {
    MigrationStarted, MigrationFinished, PreferenceReset, ListUpdated, ImportRejected, Imported, Removed, Searched
}

public enum JavaSelectionIssueKind {
    MissingInFolder, Unspecified, Removed, NotUsable, IncompatibleArchitecture,
    ManuallyRemoved, NoCompatibleDownload, IncompleteInstallation
}

/// <summary>Only outcome data. A caller may present, collect, or ignore this diagnostic.</summary>
public sealed record JavaSelectionIssue(JavaSelectionIssueKind Kind, string Title, string Message) {
    public bool RequiresNewSelection => Kind is JavaSelectionIssueKind.MissingInFolder or JavaSelectionIssueKind.Unspecified
        or JavaSelectionIssueKind.Removed or JavaSelectionIssueKind.NotUsable or JavaSelectionIssueKind.IncompatibleArchitecture;
}

/// <summary>The original Mojang windows-x64 component and its manifest entry.</summary>
public sealed class LegacyJavaRuntime {
    public string ComponentName = null!;
    public JObject Java = null!;
    public Version JavaVersion = null!;
    internal string BaseDirectory {
        get {
            if (string.IsNullOrWhiteSpace(ComponentName) || ComponentName is "." or ".." ||
                ComponentName.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new InvalidDataException("Java 组件名称无效。");
            return PathUtils.AddSlashSuffix(Path.Combine(Paths.AppData, ".minecraft", "runtime", ComponentName));
        }
    }
}

/// <summary>One original raw manifest download, retaining source order, size and SHA-1 checks.</summary>
public sealed class LegacyJavaDownloadFile {
    public IEnumerable<string> Sources = null!;
    public string Destination = null!;
    public long ActualSize;
    public string Hash = null!;
}

public sealed class LegacyJavaDownloadPlan {
    public string BaseDirectory = null!;
    public List<LegacyJavaDownloadFile> Files = [];
    internal string Bin => Path.Combine(BaseDirectory, "bin");
    internal string Executable => Path.Combine(Bin, "java.exe");
    internal bool IncludesExecutable {
        get {
            string path = Executable;
            return Files.Exists(file => PathUtils.IsSame(file.Destination, path));
        }
    }
    internal Java? InstalledJava { get; private set; }

    // Called with the same maintenance lease that covered the manifest download,
    // after all writers have stopped. Never run an unlisted, leftover executable.
    public Task ProbeInstalledAsync(CancellationToken token) => ProbeInstalledAsync(token, null);

    internal async Task ProbeInstalledAsync(CancellationToken token, Func<string, CancellationToken, Task<string>>? runProbe) {
        token.ThrowIfCancellationRequested();
        InstalledJava = null;
        if (!IncludesExecutable || !File.Exists(Executable)) return;
        MmcJavaPinStore.ValidateMaintenanceTarget(BaseDirectory);
        var java = new Java(Bin);
        if (await (runProbe == null ? java.CheckAsync(token) : java.CheckAsync(token, runProbe)).ConfigureAwait(false))
            InstalledJava = java;
    }

    /// <summary>Cleanup after download writers have drained and while the Java maintenance lease is held.</summary>
    public void Incomplete() {
        Logger.Warn($"由于 Java 下载未完成，清理未下载完成的 Java 文件夹：{BaseDirectory}");
        DirectoryUtils.Delete(BaseDirectory);
    }
}

/// <summary>Primitive operations on the original LoaderCombo; cancellation remains unconditional after waiting.</summary>
public sealed class LegacyJavaDownloadOperation {
    public Action<CancellationToken, ProgressProvider?> Wait = null!;
    public Action Cancel = null!;
}
