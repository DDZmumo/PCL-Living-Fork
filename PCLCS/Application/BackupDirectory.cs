// SPDX-License-Identifier: MPL-2.0
// Per-operation revalidation from 58ee3737 macOS/Core/Paths.cs.
namespace PCLCS.Applications;

/// <summary>Pin a directory that may be created lazily, retaining its nearest existing parent until then.</summary>
internal sealed class BackupDirectory {
    private readonly string path;
    private DirectoryBinding bound;
    private readonly object gate = new();

    internal BackupDirectory(string path) {
        this.path = Full(path);
        bound = DirectoryBinding.Capture(ExistingParent());
    }

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    internal static bool Same(string left, string right) => string.Equals(Full(left), Full(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string ExistingParent() {
        MmcInstancePaths.EnsureNoLinks(path);
        string current = path;
        while (!Directory.Exists(current)) {
            if (File.Exists(current)) throw new IOException("备份目录被同名文件占用。");
            current = Path.GetDirectoryName(current) ?? throw new DirectoryNotFoundException("备份目录不可用。");
        }
        return current;
    }

    internal bool Matches(string current) => Same(path, current);

    internal void Validate(string? current = null) {
        lock (gate) {
            if (current != null && !Same(path, current)) throw new IOException("备份位置已改变，请刷新后重试。");
            bound.Validate();
            if (!Same(bound.LogicalPath, path)) {
                var existing = ExistingParent();
                if (!Same(bound.LogicalPath, existing)) bound = DirectoryBinding.Capture(existing);
            } else MmcInstancePaths.EnsureNoLinks(path);
        }
    }

    internal static string MinecraftRoot(string version) {
        string? versions = Path.GetDirectoryName(Full(PathUtils.RemoveExtendedPrefix(version)));
        if (!string.Equals(Path.GetFileName(versions), "versions", StringComparison.OrdinalIgnoreCase))
            throw new IOException("版本必须位于 Minecraft 的 versions 目录中。");
        return PathUtils.AddSlashSuffix(Path.GetDirectoryName(versions!)!);
    }
}

/// <summary>Own the version and save roots selected at admission, including the disk isolation setting.</summary>
internal sealed class BackupTarget {
    private readonly DirectoryBinding version, game;
    private readonly BackupDirectory? saves;
    private readonly (string? Current, string? Legacy) isolation;

    internal BackupTarget(string versionPath, string gameFolder, bool worlds = false) {
        version = DirectoryBinding.Capture(versionPath);
        game = DirectoryBinding.Capture(gameFolder);
        isolation = ReadIsolation(version.LogicalPath);
        if (worlds) saves = new(Path.Combine(game.LogicalPath, "saves"));
    }

    internal static (string? Current, string? Legacy) ReadIsolation(string versionPath) {
        var settings = ReadSetup(versionPath);
        return (settings?.GetValueOrDefault("VersionArgumentIndieV2"), settings?.GetValueOrDefault("VersionArgumentIndie"));
    }

    internal static IReadOnlyDictionary<string, string>? ReadSetup(string versionPath) {
        string setup = Path.Combine(versionPath, "PCL", "Setup.ini");
        MmcInstancePaths.EnsureNoLinks(setup);
        if (Directory.Exists(setup)) throw new IOException("版本隔离设置文件被同名目录占用。");
        if (!File.Exists(setup)) return default;
        if (new FileInfo(setup).Length > MmcManagementReader.MaximumDocumentBytes)
            throw new InvalidDataException("实例设置超过读取上限。");
        return LegacyBaseOperations.ParseIni(LegacyBaseOperations.ReadLegacyText(setup));
    }

    internal void Validate(string versionPath, string gameFolder, bool checkIsolation = true) {
        version.Validate();
        game.Validate();
        version.Validate(versionPath);
        game.Validate(gameFolder);
        saves?.Validate();
        if (checkIsolation && isolation != ReadIsolation(version.LogicalPath))
            throw new IOException("版本隔离设置已更改，请重新选择实例。");
    }
}
