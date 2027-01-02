// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    /// <summary>Freeze the resource row before the list can refresh or the current instance changes.</summary>
    public PreviewSelection SelectPreview(PreviewConfiguration configuration, WorldPreviewInstance instance,
        InstanceResourceEntryData entry) => new(configuration, instance, entry);
}

public sealed record PreviewConfiguration(string GameRoot, bool ForceCpu, string? SelectedInstanceName = null);
public sealed record WorldPreviewInstance(string Name, string PathVersion, string PathIndie);

/// <summary>Data carried from a save or an Agent query to a fresh explorer in the owning shell.</summary>
public sealed record WorldSeedRequest(long Seed, string? Version, int? SpawnX, int? SpawnZ, WorldPreviewInstance? Instance,
    int? FocusX = null, int? FocusZ = null, int Dimension = 0, string? SaveFolder = null,
    ImmutableArray<string>? EnabledDataPacks = null, PreviewConfiguration? Configuration = null);

/// <summary>One selection per open viewer. A route or a failed navigation never retains the originating view.</summary>
public sealed class PreviewSelection {
    private readonly InstanceResourceEntryData entry;
    private int opening;
    public PreviewConfiguration Configuration { get; }
    public WorldPreviewInstance Instance { get; }
    public string FullPath => entry.FullPath!;
    public string? Name => entry.Name;
    public InstanceResourceEntryData CopyEntry() => Copy(entry);

    internal PreviewSelection(PreviewConfiguration configuration, WorldPreviewInstance instance, InstanceResourceEntryData source) {
        ArgumentException.ThrowIfNullOrWhiteSpace(source.FullPath);
        Configuration = configuration;
        Instance = instance;
        entry = Copy(source);
    }

    private static InstanceResourceEntryData Copy(InstanceResourceEntryData source) => new() {
        Name = source.Name, FullPath = source.FullPath, IsDirectory = source.IsDirectory,
        CreatedUtc = source.CreatedUtc, ModifiedUtc = source.ModifiedUtc, Length = source.Length,
        Description = source.Description, LastPlayedUtc = source.LastPlayedUtc
    };

    public WorldMetadataInfo? ReadSave(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!entry.IsDirectory) throw new InvalidDataException("请选择存档文件夹。");
        Validate("saves");
        var data = WorldMetadataFiles.Read(FullPath, true, EnsureWithin);
        token.ThrowIfCancellationRequested();
        return data;
    }

    public void ValidateSchematic(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (entry.IsDirectory) throw new InvalidDataException("请选择投影文件。");
        Validate("schematics");
    }

    private void Validate(string folder) =>
        InstanceResourceEntryValidator.ValidateEntry(Path.Combine(Instance.PathIndie, folder), entry, EnsureWithin);

    private static void EnsureWithin(string root, string file) {
        if (OperatingSystem.IsWindows()) {
            InstanceResourcePaths.EnsureWithin(root, file, false, PathUtils.RemoveExtendedPrefix);
            return;
        }
        string relative = Path.GetRelativePath(root, file);
        if (Path.IsPathRooted(relative) || relative is "." or ".." || relative.StartsWith("../", StringComparison.Ordinal))
            throw new IOException("资源路径超出了当前目录。");
        MmcInstancePaths.EnsureNoLinks(Path.Combine(DirectoryBinding.Resolve(root), relative));
    }

    public static int Dimension(string? id) => id switch {
        "-1" or "minecraft:the_nether" => -1,
        "1" or "minecraft:the_end" => 1,
        _ => 0
    };

    /// <summary>Only a mounted destination commits a handoff. Rejected and interrupted opens can be retried.</summary>
    public bool TryExplore(WorldMetadataInfo? data, Func<WorldSeedRequest, bool> open, Action close) {
        if (!entry.IsDirectory || data?.Seed is not long seed || Interlocked.CompareExchange(ref opening, 1, 0) != 0)
            return false;
        bool committed = false;
        try {
            var request = new WorldSeedRequest(seed, data.VersionName, data.SpawnX, data.SpawnZ, Instance,
                Dimension: Dimension(data.SpawnDimension), SaveFolder: FullPath, EnabledDataPacks: data.EnabledDataPacks?.ToImmutableArray(),
                Configuration: Configuration);
            if (!open(request)) return false;
            committed = true;
            close();
            return true;
        } finally {
            if (!committed) Volatile.Write(ref opening, 0);
        }
    }
}
