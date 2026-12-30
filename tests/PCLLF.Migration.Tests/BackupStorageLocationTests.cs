using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

internal static class BackupStorageLocationTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("backup storage redirected profile offers guarded empty-folder recovery", RedirectedProfile);
        yield return ("backup storage linked saved root and category stay protected", LinkedBackupDirectory);
        yield return ("backup storage default preserves legacy stores without creating config", Legacy);
        yield return ("backup storage moves both stores verifies bytes and keeps other personal data", RoundTrip);
        yield return ("backup storage refuses occupied nested relative and unavailable locations", Guards);
        yield return ("backup destination preflight rejects drive roots and occupied folders without writes", DestinationPreflight);
        yield return ("backup storage cancellation preserves source and empties owned staging", Cancel);
        yield return ("backup storage detects source edits before commit", SourceChanged);
        yield return ("backup storage config failure rolls back published copies", PersistFailure);
        yield return ("backup storage rejects malformed and stale config without falling back", BadConfig);
        yield return ("backup storage imports legacy JSON once and gives dedicated preferences priority", DedicatedPreference);
        yield return ("backup storage preference write failure preserves source and rolls back copies", PreferenceFailure);
        yield return ("backup storage uncertain preference commits keep both complete data copies", UncertainPreference);
        yield return ("storage migration binds the picker destination across confirmation and launch", BoundDestination);
        yield return ("storage migration refuses same-name source and profile replacements", BoundSource);
        yield return ("storage migration verifies idle games, pending journals and final progress-time writes", LateChanges);
        yield return ("storage preference and its selected external directory remain authoritative across both frontends", SessionOwnership);
        yield return ("storage migration admission is exclusive until final verification and failure cleanup", OperationScope);
    }
    private static void Link(string path, string target) {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(path, target); return; }
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                "New-Item -ItemType Junction -Path $env:LF_LINK -Target $env:LF_TARGET -ErrorAction Stop | Out-Null" }
        };
        start.Environment["LF_LINK"] = path;
        start.Environment["LF_TARGET"] = target;
        using var process = System.Diagnostics.Process.Start(start)!;
        if (!process.WaitForExit(15000) || process.ExitCode != 0) throw new Exception("Could not create test junction.");
    }
    private static BackupStorageLinkException Blocked(BackupStorageLocation location, string path) {
        try { location.CheckedRoot(); throw new Exception("Linked source accepted."); }
        catch (BackupStorageLinkException error) {
            Equal(path, error.BlockedPath);
            Equal(true, error.Message.Contains(path, StringComparison.Ordinal));
            return error;
        }
    }
    private static void RedirectedProfile() {
        using Fixture f = new(); f.Seed();
        f.Directory("original");
        Directory.Move(f.Profile, Path.Combine(f.Root, "original", "GameData"));
        string link = Path.Combine(f.Root, "redirected");
        Link(link, f.Directory("original"));
        try {
            string profile = Path.Combine(link, "GameData");
            var preference = new Preference();
            Throws(() => new BackupStorageLocation(profile, preference));
            var settings = BackupStorageLocation.OpenForSettings(profile, preference);
            var error = Blocked(settings, link);
            Equal(f.Target, settings.ValidateRecovery(f.Target, error));
            Equal(0, preference.Writes);
            Throws(() => settings.UseEmptyFolder(Path.Combine(link, "target"), error, CancellationToken.None));
            try { settings.UseEmptyFolder(f.Target, error, new CancellationToken(true)); throw new Exception("Cancellation ignored."); }
            catch (OperationCanceledException) { }
            f.Put("target/keep", "foreign");
            Throws(() => settings.UseEmptyFolder(f.Target, error, CancellationToken.None));
            Equal(0, preference.Writes);
            preference.Value = f.Directory("concurrent");
            Throws(() => settings.UseEmptyFolder(f.Directory("empty"), error, CancellationToken.None));
            Equal(0, preference.Writes);
            preference.Value = null;
            string next = f.Directory("new");
            settings.UseEmptyFolder(next, error, CancellationToken.None);
            Equal(next, new BackupStorageLocation(profile, preference).Root);
            Equal(0, Directory.GetFileSystemEntries(next).Length);
            Equal("world", File.ReadAllText(Path.Combine(f.Root, "original/GameData/world-backups/game/points/one/world.zip")));
            Equal("object", File.ReadAllText(Path.Combine(f.Root, "original/GameData/environment-history/version/objects/hash")));
        } finally { Directory.Delete(link); }
    }
    private static void LinkedBackupDirectory() {
        using Fixture f = new();
        string link = Path.Combine(f.Profile, "world-backups");
        string other = f.Directory("other");
        Link(link, other);
        var preference = new Preference { Value = f.Profile };
        var settings = new BackupStorageLocation(f.Profile, preference);
        var error = Blocked(settings, link);
        Throws(() => settings.MoveTo(f.Target, CancellationToken.None));
        var saved = new Preference { Value = link };
        var blocked = BackupStorageLocation.OpenForSettings(f.Profile, saved);
        blocked.UseEmptyFolder(f.Target, Blocked(blocked, link), CancellationToken.None);
        Equal(f.Target, saved.Value);
        Directory.Delete(link);
        Throws(() => settings.UseEmptyFolder(f.Target, error, CancellationToken.None));
        Equal(0, preference.Writes);
    }
    private static void DestinationPreflight() {
        using Fixture f = new(); f.Seed(); var store = new BackupStorageLocation(f.Profile);
        Equal(f.Target, store.ValidateDestination(f.Target));
        string occupied = f.Directory("occupied"); f.Put("occupied/keep.txt", "foreign");
        try { store.ValidateDestination(occupied); throw new Exception("Occupied destination accepted."); }
        catch (IOException error) { Equal(true, error.Message.Contains("空文件夹", StringComparison.Ordinal)); }
        try { store.ValidateDestination(Path.GetPathRoot(f.Root)!); throw new Exception("Drive root accepted."); }
        catch (IOException error) { Equal(true, error.Message.Contains("根目录", StringComparison.Ordinal) && error.Message.Contains("PCLLF-Backups", StringComparison.Ordinal)); }
        Equal(f.Profile, store.Root); Equal(false, File.Exists(Path.Combine(f.Profile, "backup-storage.json")));
        Equal("foreign", File.ReadAllText(Path.Combine(occupied, "keep.txt")));
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
    }
    private static void Legacy() {
        using Fixture f = new(); var store = new BackupStorageLocation(f.Profile);
        Equal(f.Profile, store.Root); Equal(false, File.Exists(Path.Combine(f.Profile,"backup-storage.json")));
    }
    private static void RoundTrip() {
        using Fixture f = new(); f.Seed(); string personal=f.Put("profile/personal-options.json","personal");
        var store=new BackupStorageLocation(f.Profile); List<double> progress=new();
        var result=store.MoveTo(f.Target,CancellationToken.None,progress.Add);
        Equal(2,result.Files); Equal(true,result.CleanupComplete); Equal(f.Target,store.Root);
        Equal(f.Target,new BackupStorageLocation(f.Profile).Root);
        Equal("world",File.ReadAllText(Path.Combine(f.Target,"world-backups/game/points/one/world.zip")));
        Equal("object",File.ReadAllText(Path.Combine(f.Target,"environment-history/version/objects/hash")));
        Equal(true,Directory.Exists(Path.Combine(f.Target,"world-backups/game/empty")));
        Equal(false,Directory.Exists(Path.Combine(f.Profile,"world-backups")));
        Equal(false,Directory.Exists(Path.Combine(f.Profile,"environment-history")));
        Equal("personal",File.ReadAllText(personal)); Equal(true,progress.Count>0);
        string again=f.Directory("again");store.MoveTo(again,CancellationToken.None);
        Equal(again,new BackupStorageLocation(f.Profile).Root);
        Equal(false,Directory.Exists(Path.Combine(f.Target,"world-backups")));
    }
    private static void Guards() {
        using Fixture f=new();f.Seed();var store=new BackupStorageLocation(f.Profile);
        f.Put("target/foreign.txt","keep");Throws(()=>store.MoveTo(f.Target,CancellationToken.None));
        Equal("keep",File.ReadAllText(Path.Combine(f.Target,"foreign.txt")));
        Throws(()=>store.MoveTo(f.Directory("profile/inside"),CancellationToken.None));
        Throws(()=>store.MoveTo(f.Root,CancellationToken.None));Throws(()=>store.MoveTo("relative",CancellationToken.None));
        Equal(0,store.MoveTo(f.Profile,CancellationToken.None).Files);Equal(f.Profile,store.Root);
    }
    private static void Cancel() {
        using Fixture f=new();f.Seed();f.Put("profile/world-backups/game/large.bin",new string('x',400000));
        var store=new BackupStorageLocation(f.Profile);using CancellationTokenSource cancel=new();
        try {store.MoveTo(f.Target,cancel.Token,_=>cancel.Cancel());throw new Exception("Expected cancellation.");}
        catch(OperationCanceledException) { }
        Equal(f.Profile,store.Root);Equal(true,File.Exists(Path.Combine(f.Profile,"world-backups/game/large.bin")));
        Equal(0,Directory.EnumerateFileSystemEntries(f.Target).Count());
    }
    private static void SourceChanged() {
        using Fixture f=new();f.Seed();var store=new BackupStorageLocation(f.Profile);
        Throws(()=>store.MoveTo(f.Target,CancellationToken.None,beforeCommit:()=>f.Put("profile/world-backups/game/points/one/world.zip","new progress")));
        Equal(f.Profile,store.Root);Equal("new progress",File.ReadAllText(Path.Combine(f.Profile,"world-backups/game/points/one/world.zip")));
        Equal(0,Directory.EnumerateFileSystemEntries(f.Target).Count());
    }
    private static void PersistFailure() {
        using Fixture f=new();f.Seed();var store=new BackupStorageLocation(f.Profile);
        Throws(()=>store.MoveTo(f.Target,CancellationToken.None,beforeCommit:()=>f.Directory("profile/backup-storage.json")));
        Equal(f.Profile,store.Root);Equal(true,File.Exists(Path.Combine(f.Profile,"world-backups/game/points/one/world.zip")));
        Equal(0,Directory.EnumerateFileSystemEntries(f.Target).Count());
    }
    private static void BadConfig() {
        using Fixture f=new();f.Put("profile/backup-storage.json","bad-json");Throws(()=>new BackupStorageLocation(f.Profile));
        f.Put("profile/backup-storage.json",new JObject(new JProperty("schema",1),new JProperty("root",f.Target)).ToString());
        var store=new BackupStorageLocation(f.Profile);
        f.Put("profile/backup-storage.json","external edit");Throws(()=>store.MoveTo(f.Directory("other"),CancellationToken.None));
        Equal(f.Target,store.Root);Equal("external edit",File.ReadAllText(Path.Combine(f.Profile,"backup-storage.json")));
    }
    private static void DedicatedPreference() {
        using Fixture f=new();f.Seed();
        string json=new JObject(new JProperty("schema",1),new JProperty("root",f.Profile)).ToString();
        f.Put("profile/backup-storage.json",json);var preference=new Preference();
        var store=new BackupStorageLocation(f.Profile,preference);
        Equal(f.Profile,preference.Value);Equal(1,preference.Writes);
        store.MoveTo(f.Target,CancellationToken.None);
        Equal(f.Target,preference.Value);Equal(json,File.ReadAllText(Path.Combine(f.Profile,"backup-storage.json")));
        f.Put("profile/backup-storage.json","obsolete invalid JSON");
        Equal(f.Target,new BackupStorageLocation(f.Profile,preference).Root);
    }
    private static void PreferenceFailure() {
        using Fixture f=new();f.Seed();var preference=new Preference { Fail=true };
        var store=new BackupStorageLocation(f.Profile,preference);
        Throws(()=>store.MoveTo(f.Target,CancellationToken.None));
        Equal(f.Profile,store.Root);Equal<string?>(null,preference.Value);Equal(0,Directory.EnumerateFileSystemEntries(f.Target).Count());
        Equal(true,File.Exists(Path.Combine(f.Profile,"world-backups/game/points/one/world.zip")));
    }
    private static void UncertainPreference() {
        using Fixture f=new();f.Seed();var preference=new Preference { Uncertain=true };
        var store=new BackupStorageLocation(f.Profile,preference);
        Throws(()=>store.MoveTo(f.Target,CancellationToken.None));
        Equal(true,File.Exists(Path.Combine(f.Profile,"world-backups/game/points/one/world.zip")));
        Equal(true,File.Exists(Path.Combine(f.Target,"world-backups/game/points/one/world.zip")));
        Equal(f.Target,new BackupStorageLocation(f.Profile,preference).Root);
    }
    private static void BoundDestination() {
        using Fixture f = new();
        f.Seed();
        var source = new BackupStorageLocation(f.Profile);
        var plan = source.PrepareChange(f.Target);
        Directory.Move(f.Target, Path.Combine(f.Root, "retired"));
        f.Directory("target");
        var session = new LauncherSession();
        using var admission = session.Backups.TryBeginChange()!;
        Throws(() => session.Backups.Change(admission, plan, new(), new(), () => { }, default));
        Equal(f.Profile, source.CheckedRoot());
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        Equal("world", File.ReadAllText(Path.Combine(f.Profile, "world-backups/game/points/one/world.zip")));
        Equal(false, File.Exists(Path.Combine(f.Profile, "backup-storage.json")));
    }

    private static void BoundSource() {
        using Fixture f = new();
        f.Seed();
        var source = new BackupStorageLocation(f.Profile);
        Throws(() => source.MoveTo(f.Target, default, beforeCommit: () => {
            Directory.Move(f.Profile, Path.Combine(f.Root, "first"));
            f.Seed();
            f.Put("profile/unrelated", "keep");
        }));
        Throws(() => source.CheckedRoot());
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        Equal("keep", File.ReadAllText(Path.Combine(f.Profile, "unrelated")));
        foreach (string folder in new[] { "first", "profile" })
            Equal("world", File.ReadAllText(Path.Combine(f.Root, folder, "world-backups/game/points/one/world.zip")));
    }

    private static void LateChanges() {
        using Fixture f = new();
        f.Seed();
        var source = new BackupStorageLocation(f.Profile);
        string journal = f.Put("profile/world-backups/game/transactions/restore.json", "{}");
        Throws(() => source.MoveTo(f.Target, default));
        Equal("{}", File.ReadAllText(journal));
        File.Delete(journal);
        Throws(() => source.MoveTo(f.Target, default, value => {
            if (value >= .9) f.Put("profile/world-backups/game/points/one/world.zip", "later");
        }));
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        Equal("later", File.ReadAllText(Path.Combine(f.Profile, "world-backups/game/points/one/world.zip")));
        string game = f.Directory("minecraft"), version = f.Directory("minecraft/versions/active");
        Throws(() => BackupApplicationService.VerifyIdle([game], f.Target, path => path == game, _ => false, default));
        Throws(() => BackupApplicationService.VerifyIdle([game], f.Target, _ => false, path => path == version, default));
        Throws(() => BackupApplicationService.VerifyIdle([game], f.Directory("minecraft/owned"), _ => false, _ => false, default));
        BackupApplicationService.VerifyIdle([game], f.Target, _ => false, _ => false, default);
    }

    private static void SessionOwnership() {
        using Fixture f = new();
        f.Seed();
        var session = new LauncherSession();
        var preference = new Preference();
        var source = session.Backups.Location(f.Profile, () => preference);
        var same = session.Backups.Location(f.Profile + Path.DirectorySeparatorChar, () => throw new Exception("second resolver"));
        Equal(source, same);
        var independent = new LauncherSession();
        Equal(false, ReferenceEquals(source, independent.Backups.Location(f.Profile, () => preference)));
        var stalePlan = independent.Backups.Location(f.Profile, () => preference).PrepareChange(f.Target);
        _ = independent.Backups.Location(f.Directory("second-profile"), () => null);
        using (var lease = independent.Backups.TryBeginChange()!)
            Throws(() => independent.Backups.Change(lease, stalePlan, new(), new(), () => { }, default));
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        source.MoveTo(f.Target, default);
        Equal(f.Target, same.CheckedRoot());
        preference.Value = f.Directory("replacement");
        Throws(() => same.CheckedRoot());
        preference.Value = f.Target;
        Directory.Move(f.Target, Path.Combine(f.Root, "retired"));
        f.Directory("target");
        Throws(() => source.CheckedRoot());
        Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        Equal("object", File.ReadAllText(Path.Combine(f.Root, "retired/environment-history/version/objects/hash")));
    }

    private static void OperationScope() {
        using Fixture f = new();
        f.Seed();
        var session = new LauncherSession();
        var store = session.Backups.Location(f.Profile, () => null);
        var plan = store.PrepareChange(f.Target);
        string version = f.Directory("minecraft/versions/instance");
        using (var active = session.Instances.TryReserve(InstanceOperation.Snapshot, version)) {
            Equal(true, active != null);
            Equal(true, session.Backups.TryBeginChange() == null);
        }
        using (var admission = session.Backups.TryBeginChange()!) {
            Equal(true, session.Backups.IsChanging);
            Equal(false, session.IsCleaning);
            Equal(false, session.TryBeginCleanup());
            int checks = 0;
            Throws(() => session.Backups.Change(admission, plan, new(), new(), () => {
                Equal(true, session.Instances.TryReserve(InstanceOperation.Launch, version) == null);
                if (++checks == 2) throw new IOException("late game session");
            }, default));
            Equal(2, checks);
            Equal(f.Profile, store.CheckedRoot());
            Equal(0, Directory.GetFileSystemEntries(f.Target).Length);
        }
        Equal(false, session.Instances.IsAnyLocked);
        var expired = session.Backups.TryBeginChange()!;
        expired.Dispose();
        using var replacement = session.Backups.TryBeginChange()!;
        Throws(() => session.Backups.Change(expired, plan, new(), new(), () => { }, default));
        var result = session.Backups.Change(replacement, plan, new(), new(), () => { }, default);
        Equal(true, result.CleanupComplete);
        Equal("world", File.ReadAllText(Path.Combine(f.Target, "world-backups/game/points/one/world.zip")));
        Equal(f.Target, store.CheckedRoot());
    }

    private sealed class Preference:IBackupStoragePreference {
        internal string? Value;internal int Writes;internal bool Fail,Uncertain;
        public string? Read()=>Value;
        public void Write(string value,string? expected) {
            if(Value!=expected||Fail)throw new IOException("simulated preference failure");
            Value=value;Writes++;
            if(Uncertain)throw new BackupStoragePreferenceUncertainException(new IOException("simulated uncertain write"));
        }
    }
    private static void Equal<T>(T expected,T actual) {if(!Equals(expected,actual))throw new Exception($"Expected [{expected}], got [{actual}].");}
    private static void Throws(Action work) {try{work();}catch(IOException){return;}throw new Exception("Expected guarded failure.");}
    private sealed class Fixture:IDisposable {
        internal string Root {get;}=Path.Combine(Path.GetTempPath(),"PCLLF-BackupStorage-"+Guid.NewGuid().ToString("N"));
        internal string Profile=>Path.Combine(Root,"profile");internal string Target=>Path.Combine(Root,"target");
        internal Fixture(){Directory("profile");Directory("target");}
        internal string Directory(string relative){string path=Owned(relative);System.IO.Directory.CreateDirectory(path);return path;}
        internal string Put(string relative,string text){string path=Owned(relative);System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,text,new UTF8Encoding(false));return path;}
        internal void Seed(){Put("profile/world-backups/game/points/one/world.zip","world");Directory("profile/world-backups/game/empty");Put("profile/environment-history/version/objects/hash","object");}
        private string Owned(string relative){string path=Path.GetFullPath(Path.Combine(Root,relative));if(!path.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.Ordinal))throw new Exception("Unsafe fixture path.");return path;}
        public void Dispose(){string prefix=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;if(!Root.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(Root),@"\APCLLF-BackupStorage-[a-f0-9]{32}\z"))throw new Exception("Unsafe fixture cleanup.");System.IO.Directory.Delete(Root,true);}
    }
}
