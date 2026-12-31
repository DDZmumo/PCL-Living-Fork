// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

/// <summary>A keybinding editor belongs to the version, data directory and options snapshot that it displayed.</summary>
public sealed class DesktopKeybindings
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Defaults = InstanceKeybindingReader.DefaultBindings(() => new())
        .ToDictionary(entry => entry.Key!, entry => entry.Normalized!, StringComparer.Ordinal);
    private readonly Instance instance;
    private readonly DirectoryBinding version;
    private readonly DirectoryBinding data;
    private readonly string? snapshot;
    private readonly bool modern;
    public IReadOnlyList<InstanceKeybindingData> Entries { get; }

    public static DesktopKeybindings Read(Instance instance, CancellationToken token) => new(instance, token);

    private DesktopKeybindings(Instance game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!game.HasDataDirectory || !Version.TryParse(game.Version, out var minecraft) || minecraft.Major != 1)
            throw new IOException("无法确定此版本的按键格式，请在游戏内修改。");
        instance = game;
        modern = minecraft.Minor >= 13;
        version = DirectoryBinding.Capture(Child(game.Root, "versions/" + Leaf(game.Id)));
        data = DirectoryBinding.Capture(game.Data);
        ValidateTarget(token);
        snapshot = OptionsSnapshot();
        _ = Child(game.Data, "mods");
        Entries = InstanceKeybindingReader.ReadBindings(game.Data, token, EnsureWithin,
            (error, message) => System.Diagnostics.Trace.TraceWarning("{0} · {1}", message, error.GetType().Name),
            title => title.ReplaceLineEndings(" "), () => new());
        if (!modern)
            foreach (var entry in Entries.Where(item => !item.Saved))
                entry.Value = PersonalOptionsRules.BindingForVersion(entry.Value, false);
        ValidateTarget(token);
        CheckSnapshot();
    }

    private static void EnsureWithin(string folder, string file)
    {
        string path = Child(folder, Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'));
        if (!File.Exists(path)) return;
        using var stream = LauncherWorkspace.OpenRegularFile(path);
        if (path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && stream.Length < 22)
            throw new IOException("模组文件不完整。");
    }

    private void ValidateTarget(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        version.Validate(instance.Folder);
        data.Validate(instance.Data);
        CloneService.NoLinks(instance.Folder);
        try { InstalledGameService.VerifyOrdinaryInstance(instance.Folder, token); }
        catch (InvalidOperationException e) { throw new IOException(e.Message, e); }
        var path = Child(instance.Folder, instance.Id + ".json");
        using var file = LauncherWorkspace.OpenRegularFile(path);
        if (file.Length > 16 << 20) throw new IOException("版本配置文件过大。");
        var setup = Child(instance.Folder, "PCL/Setup.ini");
        if (File.Exists(setup))
        {
            using var stream = LauncherWorkspace.OpenRegularFile(setup);
            if (stream.Length > MmcManagementReader.MaximumDocumentBytes) throw new IOException("实例设置文件过大。");
        }
        var json = InstanceService.Read(instance.Folder, instance.Id);
        if ((string?)json["id"] != instance.Version || json["inheritsFrom"] != null ||
            (string?)json["pcllfFabric"] != instance.Fabric ||
            InstanceCatalogService.ResolveInstanceIsolation(instance.Folder, (bool?)json["pcllfIsolated"]) != instance.Isolated)
            throw new IOException("版本配置或隔离设置已变化，请重新选择实例。");
    }

    private string? OptionsSnapshot()
    {
        var path = Child(instance.Data, "options.txt");
        if (Directory.Exists(path)) throw new IOException("游戏设置文件已被同名目录占用。");
        if (!File.Exists(path)) return null;
        using var stream = LauncherWorkspace.OpenRegularFile(path);
        if (stream.Length > 4 << 20) throw new IOException("游戏设置文件过大。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.Length != bytes.Length) throw new IOException("读取时游戏设置已变化，请刷新。");
        return LocalGameDataStore.Hash(bytes);
    }

    private void CheckSnapshot()
    {
        if (snapshot != OptionsSnapshot()) throw new IOException("游戏设置已变化，请刷新后再修改按键。");
    }

    public InstanceKeybindingViewResult<InstanceKeybindingData> View(string? query, bool conflictsOnly) =>
        InstanceKeybindingView.BuildView(Entries, query?.Trim() ?? "", conflictsOnly);

    public string? Default(InstanceKeybindingData entry) =>
        Defaults.GetValueOrDefault(PersonalOptionsRules.CanonicalKey(entry.Key!));

    public sealed class Change
    {
        internal readonly DesktopKeybindings Owner;
        internal readonly string Key, Value;
        internal readonly string? Previous;
        public IReadOnlyList<InstanceKeybindingData> Conflicts { get; }

        internal Change(DesktopKeybindings owner, InstanceKeybindingData entry, string value,
            IReadOnlyList<InstanceKeybindingData> conflicts)
        {
            Owner = owner;
            Key = entry.Key!;
            Previous = entry.Saved ? entry.Value : null;
            Value = value;
            Conflicts = conflicts;
        }
    }

    public Change Prepare(InstanceKeybindingData entry, string input, bool restoreDefault = false)
    {
        if (!Entries.Contains(entry) || entry.Key == null || entry.Key.Any(char.IsControl) ||
            !Regex.IsMatch(input, @"\Akey\.(keyboard|mouse)\.[a-z0-9.]+\z"))
            throw new IOException("按键值无效。");
        bool clear = input == "key.keyboard.unknown";
        string previous = entry.Value ?? "";
        int separator = previous.IndexOf(':');
        if (restoreDefault && Default(entry) != input) throw new IOException("此项没有可恢复的默认按键。");
        if (!restoreDefault && !clear && separator > 0) input += previous[separator..];
        if (input.Any(char.IsControl) || input.Length > 4096) throw new IOException("按键修饰符无效。");
        string? normalized = PersonalOptionsRules.NormalizeBinding(input);
        string encoded = PersonalOptionsRules.BindingForVersion(input, modern)
            ?? throw new IOException("此游戏版本无法使用这个按键。");
        var conflicts = Entries.Where(other => !clear && other != entry && other.Normalized == normalized).ToArray();
        return new(this, entry, encoded, conflicts);
    }

    /// <summary>The UI holds JobAccess.Update throughout this non-interruptible Core commit.</summary>
    public void Save(Change change, CancellationToken token, Func<bool>? busy = null)
    {
        token.ThrowIfCancellationRequested();
        if (change.Owner != this) throw new IOException("按键列表已刷新，请重新选择。");
        lock (Gate)
        {
            ValidateTarget(token);
            CheckSnapshot();
            _ = Child(instance.Data, "options.txt.pcl-backup");
            token.ThrowIfCancellationRequested();
            InstanceKeybindingFiles.Save(instance.Data, change.Key, change.Previous, change.Value, Gate,
                () => busy?.Invoke() == true, EnsureWithin, _ => { });
        }
    }
}
