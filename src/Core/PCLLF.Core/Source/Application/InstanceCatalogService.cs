// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using MeloongCore;

namespace PCLCS.Applications;

/// <summary>Logical version-directory identity, independent of localized titles or the game directory.</summary>
public sealed record InstanceCatalogEntry(string Id, string Name, int Card, int State, string? MinecraftVersion,
    bool Starred, bool Managed, Guid? ManagedId) {
    // Resource metadata for local consumers. Keep the headless scan protocol free of private paths.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Logo { get; init; }
}

public sealed record InstanceCatalogSnapshot(string Root, string? SelectedId, IReadOnlyList<InstanceCatalogEntry> Instances);

/// <summary>Cold catalog query. Does not select a launcher instance, publish events, repair a projection or write caches.</summary>
public static partial class InstanceCatalogService {
    public static InstanceCatalogSnapshot Scan(string minecraftFolder, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftFolder);
        var root = Identity(minecraftFolder);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Minecraft root not found.");
        var host = ReadHost(root, cancellationToken);
        var groups = InstanceCatalogReader<CatalogInstance, State, Card>.Read(root, host, new(cancellationToken));
        var selection = InstanceCatalogReader<CatalogInstance, State, Card>.Select(root, groups,
            () => host.ReadIni(Path.Combine(root, "PCL.ini"), "Version", null));
        var entries = new List<InstanceCatalogEntry>();
        foreach (var (card, items) in groups) {
            foreach (var item in items) {
                cancellationToken.ThrowIfCancellationRequested();
                var stamp = item.Config.ContextStamp;
                entries.Add(new(Identity(item.PathVersion), item.Name, (int)card, item.StateCode,
                    item.StateCode == 0 ? null : item.Version.VanillaName, item.IsStar, item.UsesMmcBackend,
                    item.UsesMmcBackend && stamp.InstanceId != Guid.Empty ? stamp.InstanceId : null) { Logo = item.Logo });
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new(selection.Folder, selection.Instance == null ? null : Identity(selection.Instance.PathVersion), entries.AsReadOnly());
    }

    /// <summary>Only the standard instance-owned logo is read, never a path supplied by Setup.ini.</summary>
    public static byte[]? ReadLocalLogo(string version, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        string path = Path.Combine(Identity(version), "PCL", "Logo.png");
        MmcInstancePaths.EnsureNoLinks(path);
        if (!File.Exists(path)) return null;
        using var stream = LauncherWorkspace.OpenRegularFile(path);
        return LauncherContentDownload.ReadImage(stream, token);
    }

    private static string Identity(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(PathUtils.RemoveExtendedPrefix(path)));

    // The engine uses the original numeric card and state codes. No Main enum or window is loaded.
    private enum Card { }
    private enum State { }
    private sealed class CatalogInstance(string path, LegacyMinecraftInstanceHost<CatalogInstance> host)
        : LegacyMcInstance<CatalogInstance, State, Card>(path, () => host, new CatalogContext(path)) {
        // Each enumerated directory is distinct, including names that differ only by case on Unix.
        public override bool Equals(object? other) => ReferenceEquals(this, other);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    private static LegacyMinecraftInstanceHost<CatalogInstance> ReadHost(string root, CancellationToken cancellationToken) {
        var ini = new ConcurrentDictionary<string, IReadOnlyDictionary<string, string>>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string? Read(string file, string key, string? fallback) {
            var values = ini.GetOrAdd(file, path => {
                if (!File.Exists(path)) return LegacyBaseOperations.ParseIni("");
                var text = Path.GetFileName(path) == "Setup.ini"
                    ? MmcIniConfiguration.ReadIni(MmcConfigurationPaths.PhysicalRoot(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!))
                    : LegacyBaseOperations.ReadLegacyText(path);
                return LegacyBaseOperations.ParseIni(text);
            });
            return values.TryGetValue(key, out string? value) ? value : fallback;
        }

        var host = new LegacyMinecraftInstanceHost<CatalogInstance> {
            CatalogOnly = true,
            CatalogToken = cancellationToken,
            SelectedFolder = () => PathUtils.AddSlashSuffix(root),
            ReadIni = Read,
            ReadInteger = (key, instance) => int.TryParse(Read(Path.Combine(instance!.PathVersion, "PCL", "Setup.ini"), key, null),
                out var value) ? value : 0,
            ImagePath = () => "",
            NormalizeResourceUri = value => value,
            LogoForStorage = value => value,
            ReadVersionLogo = (file, fallback) => Read(file, "Logo", fallback)
        };
        host.CreateInstance = value => {
            var path = Path.IsPathFullyQualified(value) ? value : Path.Combine(root, "versions", value);
            return new CatalogInstance(Identity(path), host);
        };
        return host;
    }

    // Read only the ownership stamp. A live InstanceConfigProvider would attach this read
    // to the launcher's pending settings and could flush edits on disposal.
    private sealed class CatalogContext : IInstanceConfigProvider {
        private readonly string physical;
        public string VersionRoot { get; }
        public MmcConfigurationContextStamp ContextStamp { get; }
        public string PreferenceCacheNamespace => MmcConfigurationCoordinator.CacheNamespace(ContextStamp, 0);

        public CatalogContext(string path) {
            VersionRoot = path;
            physical = MmcConfigurationPaths.PhysicalRoot(path);
            ContextStamp = ReadStamp();
        }

        private MmcConfigurationContextStamp ReadStamp() => MmcConfigurationCoordinator.ContextFor(physical,
            MmcConfigurationPaths.ReadManagement(VersionRoot, physical));
        public void AssertAttached() {
            if (ReadStamp() != ContextStamp) throw new IOException("Instance identity changed during catalog read.");
        }
        private static NotSupportedException Unavailable() => new("A catalog scan has no settings session.");
        public void Set<T>(string key, T? value, bool encrypted) => throw Unavailable();
        public void Remove(string key) => throw Unavailable();
        public T? Read<T>(string key, T? defaultValue, bool encrypted) => throw Unavailable();
        public bool HasValue(string key) => throw Unavailable();
        public void DiscardCache() => throw Unavailable();
        public void Save() => throw Unavailable();
        public Task FlushAsync(CancellationToken cancellationToken = default) => throw Unavailable();
        public void EnsurePreferenceCacheInvalidator(Action invalidatePreferenceCache) => throw Unavailable();
        public void Dispose() { }
    }
}
