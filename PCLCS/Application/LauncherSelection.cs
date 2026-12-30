// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
using System.Diagnostics;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public LauncherSelection Selection { get; } = new();
}

/// <summary>The logical directory is stable across shells. No Main type, config provider or window is retained.</summary>
public sealed record LauncherInstance(string Path) {
    internal InstancePresentation? Presentation { get; init; }
}

public sealed record LauncherFolder(string Location, string? Name, int Type);
public sealed record LauncherCard(int Type, IReadOnlyList<LauncherInstance> Instances);

public sealed record LauncherSelectionSnapshot {
    public long Generation { get; internal init; }
    public string? Folder { get; internal init; }
    public string? InstancePath => Selected?.Path;
    public IReadOnlyList<LauncherCard> Cards { get; internal init; } = [];
    internal LauncherInstance? Selected { get; init; }
    // The modpack folder temporarily replaces the effective folder without erasing the ordinary preference.
    internal string? FolderCache { get; init; }
}

/// <summary>One selection writer per session. Readers see the last complete commit during persistence.</summary>
public sealed class LauncherSelection {
    private readonly object gate = new();
    private LauncherSelectionSnapshot committed = new();
    private IReadOnlyList<LauncherFolder> folders = [];
    private long scanGeneration, folderScanGeneration;
    private bool publishingFolders, forceRefresh;
    private volatile bool firstLoad = true;
    private volatile Write? pending;

    // Existing engine callbacks read their own staged values. Other threads cannot observe a
    // partially applied catalog or block behind persistence, logging or presentation callbacks.
    private sealed class Write(LauncherSelectionSnapshot before, long scanId) {
        internal readonly long ScanId = scanId;
        internal bool ClearRefresh;
        internal readonly Thread Owner = Thread.CurrentThread;
        internal LauncherSelectionSnapshot Value = before;
        internal Action? AfterCommit;
    }

    private Write? Local => pending is { } write && write.Owner == Thread.CurrentThread ? write : null;
    public LauncherSelectionSnapshot ReadSnapshot() => Local?.Value ?? Volatile.Read(ref committed);
    public IReadOnlyList<LauncherFolder> Folders => Volatile.Read(ref folders);
    internal void StoreFolders(IReadOnlyList<LauncherFolder> value) => Volatile.Write(ref folders, value);
    public bool IsPublishing { get { lock (gate) return pending != null || publishingFolders; } }
    public event Action? Changed;

    public bool FirstLoad {
        get => firstLoad;
        set => AfterCommit(() => firstLoad = value);
    }

    public bool ForceRefresh {
        get { lock (gate) return forceRefresh; }
        set {
            lock (gate) {
                if (value) { ++scanGeneration; forceRefresh = true; }
                else if (Local is { } write) write.ClearRefresh = true;
                else forceRefresh = false;
            }
        }
    }

    internal bool TryChange(Action apply, Func<bool>? accept = null, CatalogScan? scan = null) {
        Write write;
        lock (gate) {
            if (pending != null || scan != null && !IsCurrent(scan)) return false;
            if (scan != null) ++scanGeneration;
            pending = write = new(committed, scanGeneration);
        }
        bool succeeded = false, notify = false;
        try {
            if (accept?.Invoke() == false) return false;
            apply();
            succeeded = true;
        } finally {
            lock (gate) {
                // A refresh requested during cache publication belongs to the next scan.
                if (succeeded && write.ClearRefresh && write.ScanId == scanGeneration) forceRefresh = false;
                if (succeeded && !ReferenceEquals(committed, write.Value)) {
                    notify = !ReferenceEquals(committed.Selected, write.Value.Selected) ||
                        !string.Equals(committed.Folder, write.Value.Folder, StringComparison.Ordinal);
                    write.Value = write.Value with { Generation = committed.Generation + 1 };
                    Volatile.Write(ref committed, write.Value);
                }
            }
            // Settle the adapter's account and recent-world context before admitting another
            // writer, without holding a monitor around callbacks or blocking concurrent readers.
            try { if (succeeded) Notify(write.AfterCommit); }
            finally { lock (gate) pending = null; }
        }
        if (notify) Notify(Changed);
        return true;
    }

    private static void Notify(Action? observers) {
        if (observers == null) return;
        foreach (Action listener in observers.GetInvocationList()) {
            try { listener(); }
            catch (Exception error) { Trace.TraceWarning("Instance observer: {0}", error.GetType().Name); }
        }
    }

    internal void AfterCommit(Action callback) {
        if (Local is { } write) write.AfterCommit += callback;
        else callback();
    }

    private void Update(Func<LauncherSelectionSnapshot, LauncherSelectionSnapshot> update) {
        if (Local is { } write) write.Value = update(write.Value);
        else if (!TryChange(() => Update(update))) throw new InvalidOperationException("正在更改实例选择。");
    }

    internal void StoreInstance(LauncherInstance? value) => Update(state => state with { Selected = value });
    internal void StoreCards(IReadOnlyList<LauncherCard> value) => Update(state => state with { Cards = value });
    internal void StoreFolder(string? folder, bool remember) => Update(state => {
        var cache = remember ? folder : state.FolderCache;
        if (state.Folder == folder && state.FolderCache == cache) return state;
        return state with { Folder = folder, FolderCache = cache, Selected = null, Cards = [] };
    });

    /// <summary>Apply a completed edit only while its original version is still selected.
    /// The operation already owns persistence. A retired shell must not replay UI selection here.</summary>
    public bool TryRefresh(string originalPath, LauncherInstance replacement) {
        ArgumentNullException.ThrowIfNull(replacement);
        if (string.IsNullOrWhiteSpace(originalPath) || string.IsNullOrWhiteSpace(replacement.Path) ||
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(replacement.Path)) is not { } parent) return false;
        bool Current() {
            var snapshot = ReadSnapshot();
            if (snapshot.Selected is not { } selected || !SamePath(selected.Path, originalPath) ||
                snapshot.Folder is not { Length: > 0 } folder || !SamePath(parent, Path.Combine(folder, "versions"))) return false;
            var previous = selected.Presentation?.Identity;
            return previous?.Kind != MmcConfigurationContextKind.Managed || previous == replacement.Presentation?.Identity;
        }
        return TryChange(() => {
            var version = replacement with { };
            Update(snapshot => snapshot with {
                Selected = version,
                Cards = snapshot.Cards.Select(card => new LauncherCard(card.Type,
                    card.Instances.Select(item => SamePath(item.Path, originalPath) ? version : item).ToList().AsReadOnly()))
                    .ToList().AsReadOnly()
            });
        }, Current);
    }

    /// <summary>Resolve an editor route without changing launch selection or trusting an arbitrary path from navigation.</summary>
    public LauncherInstance? ResolveEditor(string? path) {
        var state = ReadSnapshot();
        if (string.IsNullOrWhiteSpace(path) || state.Folder is not { Length: > 0 } root ||
            !Path.IsPathFullyQualified(path)) return null;
        try {
            var candidate = Path.TrimEndingDirectorySeparator(PathUtils.RemoveExtendedPrefix(path));
            var versions = Path.GetFullPath(Path.Combine(root, "versions"));
            if (!SamePath(candidate, Path.GetFullPath(candidate)) ||
                Path.GetDirectoryName(candidate) is not { } parent || !SamePath(parent, versions) ||
                !Directory.Exists(candidate) || File.GetAttributes(versions).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint) ||
                File.Exists(Path.Combine(candidate, ".pclignore")) || MmcImportVisibility.IsPrivateReservation(candidate) ||
                MmcInstanceLifecycleVisibility.IsCompletedQuarantine(candidate)) return null;
            if (state.Selected is { } selected && SamePath(selected.Path, candidate)) return selected;
            return state.Cards.SelectMany(card => card.Instances).FirstOrDefault(item => SamePath(item.Path, candidate))
                ?? new LauncherInstance(candidate);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            return null;
        }
    }

    internal CatalogScan? BeginScan(string folder, Func<bool> canPublish) {
        lock (gate) {
            if (pending != null || committed.Folder is null || !SamePath(committed.Folder, folder)) return null;
            return new(this, ++scanGeneration, committed.Generation, canPublish);
        }
    }

    internal FolderScan? BeginFolderScan(Func<bool> canPublish) {
        lock (gate) return publishingFolders ? null : new(this, ++folderScanGeneration, canPublish);
    }

    internal void InvalidateScans() {
        lock (gate) {
            if (pending != null || publishingFolders) throw new InvalidOperationException("正在保存实例选择，请稍后再切换界面。");
            ++scanGeneration;
            ++folderScanGeneration;
        }
    }

    // Folder discovery is independent of an instance scan. Retiring its writer cannot
    // cancel the instance scan in a newly selected root, or resurrect a removed root.
    internal sealed class FolderScan(LauncherSelection owner, long id, Func<bool> canPublish) {
        internal bool IsCurrent => canPublish() && Interlocked.Read(ref owner.folderScanGeneration) == id;
        internal void Publish(Action apply) {
            lock (owner.gate) {
                if (owner.publishingFolders || owner.folderScanGeneration != id) return;
                owner.publishingFolders = true;
                ++owner.folderScanGeneration;
            }
            try { if (canPublish()) apply(); }
            finally { lock (owner.gate) owner.publishingFolders = false; }
        }
    }

    private bool IsCurrent(CatalogScan scan) =>
        scan.Id == scanGeneration && scan.SelectionGeneration == committed.Generation;

    // Only the version directory belongs to the catalog. A game's save directory
    // can be shared, isolated, or determined by a managed instance's layout.
    internal static bool ContainsVersion(string? folder, string version) {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !Path.IsPathFullyQualified(version))
            return false;
        string root = Path.GetFullPath(PathUtils.RemoveExtendedPrefix(folder));
        string path = Path.GetFullPath(PathUtils.RemoveExtendedPrefix(version));
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is { } parent &&
            SamePath(parent, Path.Combine(root, "versions"));
    }

    internal static bool SamePath(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public sealed class CatalogScan {
        private readonly LauncherSelection owner;
        private readonly Func<bool> canPublish;
        internal long Id { get; }
        internal long SelectionGeneration { get; }
        internal CatalogScan(LauncherSelection owner, long id, long selectionGeneration, Func<bool> canPublish) {
            this.owner = owner; Id = id; SelectionGeneration = selectionGeneration; this.canPublish = canPublish;
        }
        public bool IsCurrent {
            get {
                if (!canPublish()) return false;
                lock (owner.gate) return owner.IsCurrent(this);
            }
        }
        public bool Publish(Action apply) => owner.TryChange(apply, canPublish, this);
    }
}
