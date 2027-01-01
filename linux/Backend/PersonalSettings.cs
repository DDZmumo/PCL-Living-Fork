// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    public bool PersonalSync { get; set; }
    public HashSet<string> PersonalExcluded { get; set; } = PersonalOptionsCatalog.Items
        .Where(item => item.Setting == "LaunchPersonalOptionsAudio").Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
    internal Func<bool>? PersonalBusy { get; set; }
}

public sealed partial class GameSettings
{
    public bool PersonalIndependent { get; set; }
}

/// <summary>One target for preview, explicit transfers and the lifetime of a launched game.</summary>
public sealed class DesktopPersonalSettings : IPersonalOptionsInstance
{
    private static readonly object Gate = new();
    private readonly WorkspaceData data;
    private readonly Instance? game;
    private readonly PersonalOptionsFlow flow;
    private readonly PersonalOptionsManagement management;
    private DirectoryBinding? versionDirectory;
    private DirectoryBinding? dataDirectory;
    private PersonalOptionsSessionData? prepared;
    private Instance Game => game ?? throw new IOException("请先选择一个游戏实例。");
    string IPersonalOptionsInstance.VersionPath => Game.Folder;
    string IPersonalOptionsInstance.GameFolder => Game.Data;
    bool IPersonalOptionsInstance.SyncEnabled => Enabled;
    bool IPersonalOptionsInstance.VersionValid => InstanceService.SupportedRelease(Game.Version);
    int IPersonalOptionsInstance.VanillaMajor => Version.Parse(Game.Version).Minor;
    private bool Enabled => data.PersonalSync && game is { HasDataDirectory: true } && !data.For(game).PersonalIndependent;

    public DesktopPersonalSettings(WorkspaceData data, Instance? game)
        : this(data, game, Path.Combine(DesktopPaths.Data, "personal")) { }

    internal DesktopPersonalSettings(WorkspaceData data, Instance? game, string root)
    {
        this.data = data;
        this.game = game;
        // Never adopt another shell's profile or untrusted process journals. The desktop
        // already owns the child process and retains this session until it has exited.
        var store = new LocalGameDataStore(() => root, (parent, path) =>
        {
            string relative = Path.GetRelativePath(parent, path).Replace(Path.DirectorySeparatorChar, '/');
            if (relative == "options-sessions")
            {
                CloneService.NoLinks(path);
                if (Path.Exists(path)) throw new IOException("个人设置会话目录异常，已跳过同步。");
                return;
            }
            if (relative.StartsWith("options-sessions/", StringComparison.Ordinal) &&
                prepared != null && relative == "options-sessions/" + prepared.Id + ".json")
            {
                CloneService.NoLinks(path);
                if (Path.Exists(path)) throw new IOException("个人设置会话文件已变化。");
                return;
            }
            if (relative != "personal-options.json") throw new IOException("个人设置路径无效。");
            CheckFile(path);
            CheckFile(path + ".pcl-backup");
        });
        management = new(store, Gate, Selected, Busy, _ => { });
        flow = new(store, Gate, () => false, path => CloneService.Same(path, Game.Folder) ? this :
            throw new IOException("个人设置目标已变化。"), Selected, _ => { }, CloneService.Same,
            (error, message) => System.Diagnostics.Trace.TraceWarning("{0} {1}", message, error.Message),
            () => new PersonalOptionsSessionData(), existingOnly: true, keepIndependent: _ =>
            {
                // A game edit belongs to this instance. Only an explicit user action
                // can replace the global profile, even when the game exits normally.
                data.For(Game).PersonalIndependent = true;
                data.Save();
            });
    }

    private bool Busy() => data.PersonalBusy?.Invoke() == true;
    private bool Selected(string key) => PersonalOptionsCatalog.Contains(key) &&
        data.PersonalExcluded?.Contains(PersonalOptionsRules.CanonicalKey(key)) == false;

    private static void CheckFile(string path, long maximum = 4L << 20)
    {
        CloneService.NoLinks(path);
        if (!Path.Exists(path)) return;
        if (Directory.Exists(path)) throw new IOException("个人设置文件被同名目录占用。");
        using var input = LauncherWorkspace.OpenRegularFile(path);
        if (input.Length > maximum) throw new IOException("个人设置文件过大。");
    }

    private JObject ValidateInstance()
    {
        var target = Game;
        if (!target.HasDataDirectory || !InstanceService.SupportedRelease(target.Version)) throw new IOException("此实例不支持个人设置同步。");
        var folder = LibraryFiles.Child(target.Root, "versions/" + LibraryFiles.Leaf(target.Id));
        CloneService.NoLinks(folder);
        (versionDirectory ??= DirectoryBinding.Capture(folder)).Validate(target.Folder);
        (dataDirectory ??= DirectoryBinding.Capture(target.Data)).Validate();
        InstalledGameService.VerifyOrdinaryInstance(folder, default);
        CheckFile(Path.Combine(folder, target.Id + ".json"), 16L << 20);
        CheckFile(Path.Combine(folder, "PCL", "Setup.ini"));
        var metadata = LaunchPlan.ValidateIsolation(target);
        CheckFile(Path.Combine(target.Data, "options.txt"));
        CheckFile(Path.Combine(target.Data, "options.txt.pcl-backup"));
        return metadata;
    }

    public JObject Profile()
    {
        var profile = management.Profile();
        if (profile["values"] is not (null or JObject)) throw new IOException("个人方案格式异常。");
        return profile;
    }

    public PersonalOptionsPreview Preview()
    {
        lock (Gate)
        {
            ValidateInstance();
            return management.Preview(this);
        }
    }

    public void Import()
    {
        lock (Gate)
        {
            if (Busy()) throw new IOException("请先关闭游戏并等待实例任务完成。");
            ValidateInstance();
            _ = Profile();
            flow.ImportFrom(this, PersonalOptionsCatalog.Contains, Game.Id);
        }
    }

    public void Edit(IEnumerable<PersonalOptionEdit> changes, bool global)
    {
        lock (Gate)
        {
            if (global) management.EditValues(changes);
            else
            {
                ValidateInstance();
                management.EditInstanceValues(this, changes);
            }
        }
    }

    public int Transfer(PersonalOptionsPreview preview, bool writeBack)
    {
        lock (Gate)
        {
            ValidateInstance();
            return management.Transfer(this, preview, writeBack);
        }
    }

    internal static bool ApplyFirstLanguage(Instance game, CancellationToken token)
    {
        if (!game.HasDataDirectory) return false;
        lock (Gate)
        {
            token.ThrowIfCancellationRequested();
            var metadata = DesktopGameProfile.Reopen(game, token);
            var path = LibraryFiles.Child(game.Data, "options.txt");
            if (!File.Exists(path)) path = LibraryFiles.Child(game.Data, "config/yosbr/options.txt");
            CheckFile(path);
            CheckFile(path + ".pcl-backup");
            if (PersonalOptionsFiles.Read(path) is { } raw)
            {
                var current = PersonalOptionsRules.Parse(PersonalOptionsRules.Decode(raw)).GetValueOrDefault("lang");
                if (!string.IsNullOrWhiteSpace(current) && current != "none") return false;
            }
            token.ThrowIfCancellationRequested();
            PersonalOptionsFiles.ApplyDefaultLanguage(game.Data, true, metadata.Minecraft, static _ => { },
                () => metadata.Metadata["world_version"]?.Value<int?>());
            return true;
        }
    }

    internal bool Prepare()
    {
        lock (Gate)
        {
            if (!Enabled || !flow.HasProfile()) return false;
            var metadata = ValidateInstance();
            CheckFile(Path.Combine(Game.Data, "config", "yosbr", "options.txt"));
            prepared = flow.Prepare(this, () => metadata["world_version"] is { Type: JTokenType.Integer } version ? (int?)version : null);
            return prepared != null;
        }
    }

    internal void Finish()
    {
        lock (Gate)
        {
            if (prepared == null) return;
            try
            {
                ValidateInstance();
                flow.Finish(prepared);
            }
            finally { prepared = null; }
        }
    }
}
