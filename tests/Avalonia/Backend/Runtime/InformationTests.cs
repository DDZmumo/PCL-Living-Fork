// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class InformationTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("pcllf-information-");
    public void Dispose() => root.Delete(true);

    [Fact]
    public void HelpUsesBundledSnapshotAndLegacySearch()
    {
        var catalog = InformationCatalog.Load(default);
        Assert.Equal("指南", catalog.Categories[0]);
        Assert.Contains(catalog.Entries, item => item.Title == "Minecraft 教程" && item.Icon == "CommandBlock.png");
        Assert.Contains(catalog.Find("Java"), item => item.Title.Contains("Java"));
        Assert.DoesNotContain(catalog.Find("GitHub Desktop"), item => !item.Searchable);
        Assert.DoesNotContain(catalog.Entries, item => item.Id.EndsWith(" - Public.json"));
        Assert.NotNull(catalog.Resolve(@"Minecraft\安装 Mod.json")?.Markup);
        foreach (var topic in catalog.Entries.Where(item => item.Markup != null))
            Assert.NotEmpty(topic.Document().Elements());
        Assert.Throws<OperationCanceledException>(() => InformationCatalog.Load(new(true)));
    }

    [Fact]
    public void AllOfflineNoticesAndCorrespondingSourceAreAvailable()
    {
        foreach (var file in AboutContent.Licenses.SelectMany(item => item.Files).Append(AboutContent.ThirdPartyNotices))
            Assert.NotEmpty(InformationCatalog.LicenseText(file));
        using var fileBytes = new MemoryStream();
        InformationCatalog.SaveSource(fileBytes);
        using var zip = new ZipArchive(fileBytes, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("source-manifest.json"));
        Assert.Contains(zip.Entries, entry => entry.Name.EndsWith(".java"));
    }

    [Fact]
    public async Task LauncherLogRotationExportAndRedactionAreProfileLocal()
    {
        var logs = new DesktopLogs(root.FullName);
        for (int i = 0; i < 6; i++) logs = new DesktopLogs(root.FullName);
        logs.Write("example --accessToken super-secret");
        Assert.Equal(GameRunOutcome.None, logs.Export.ReadLastGameRun().Outcome);
        var entries = logs.Export.ReadLauncherLogs().Files;
        Assert.Equal(5, entries.Count);
        Assert.Equal("本次运行", entries[0].Kind);
        Assert.Equal(root.FullName, logs.Export.GetLogFolder(false));
        string path = Path.Combine(root.FullName, "launcher.zip");
        var result = await logs.Export.ExportLauncherLogsAsync(path, default);
        Assert.True(result.Success, result.Message);
        using var zip = ZipFile.OpenRead(path);
        Assert.NotNull(zip.GetEntry("环境信息.txt"));
        using var reader = new StreamReader(zip.GetEntry(LauncherRuntimePaths.LatestLogName)!.Open());
        var text = await reader.ReadToEndAsync();
        Assert.Contains("example", text);
        Assert.DoesNotContain("super-secret", text);
    }

    [Theory]
    [InlineData(1, false, GameRunOutcome.Crashed)]
    [InlineData(1, true, GameRunOutcome.Abnormal)]
    [InlineData(0, false, GameRunOutcome.Abnormal)]
    public void JournalDistinguishesCrashStopAndExitBeforeReady(int code, bool stopped, GameRunOutcome expected)
    {
        var storage = new DesktopLogs(root.FullName);
        var session = new LauncherSession();
        var launch = session.TryBeginLaunch(new(root.FullName, root.FullName))!;
        session.GameChanged += item => storage.Backend.RecordGameChange(item, root.FullName, "1.20.1", "java", stopped);
        launch.Created(Environment.ProcessId);
        launch.Exited(code);
        launch.EndLaunch();
        Assert.Equal(expected, storage.Export.ReadLastGameRun().Outcome);
    }

    [Fact]
    public void LinuxReopenUsesKernelStartTimeForBothLogRecoveryAndDirectoryLocks()
    {
        if (!OperatingSystem.IsLinux()) return;
        string profile = Path.Combine(root.FullName, "profile");
        var journal = new DesktopLogs(profile);
        string game = Directory.CreateDirectory(Path.Combine(root.FullName, "game")).FullName;
        var session = new LauncherSession();
        session.GameChanged += change => journal.Backend.RecordGameChange(change, game, "fixture", "java");
        var launch = session.TryBeginLaunch(new(game, game))!;
        try
        {
            launch.Created(Environment.ProcessId);
            string path = Path.Combine(profile, "LastGameRun.json");
            var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
            long stamp = (long)json["LinuxStartTicks"]!;
            Assert.True(stamp > 0);
            // Independent .NET hosts have slightly different estimates of boot time.
            json["ProcessStartUtc"] = ((DateTime)json["ProcessStartUtc"]!).AddMilliseconds(7);
            File.WriteAllText(path, json.ToString());
            Assert.Equal(GameRunOutcome.Running, new DesktopLogs(profile).Export.ReadLastGameRun().Outcome);
            Assert.Throws<IOException>(() => InstanceMaintenance.CheckJournal(path, [game]));
            json.Remove("LinuxStartTicks");
            File.WriteAllText(path, json.ToString());
            Assert.Throws<IOException>(() => InstanceMaintenance.CheckJournal(path, [game]));
            json["LinuxStartTicks"] = stamp + 1;
            File.WriteAllText(path, json.ToString());
            InstanceMaintenance.CheckJournal(path, [game]);
            Assert.NotEqual(GameRunOutcome.Running, new DesktopLogs(profile).Export.ReadLastGameRun().Outcome);
        }
        finally { launch.Exited(0); launch.EndLaunch(); }
    }

    [Fact]
    public async Task CrashReviewOnlyExplainsTheSelectedRunAndDoesNotReturnLogContent()
    {
        var journal = new DesktopLogs(Path.Combine(root.FullName, "profile"));
        var game = Directory.CreateDirectory(Path.Combine(root.FullName, "game")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(game, "logs"));
        var session = new LauncherSession();
        session.GameChanged += change => journal.Backend.RecordGameChange(change, game, "fixture", "java");
        var launch = session.TryBeginLaunch(new(game, game))!;
        launch.Created(Environment.ProcessId);
        await File.WriteAllTextAsync(Path.Combine(logs.FullName, "latest.log"),
            "Unrecognized option: -Dprivate=journal-secret\njava.lang.OutOfMemoryError: journal-secret\n");
        await File.WriteAllTextAsync(Path.Combine(logs.FullName, "debug.log"), new string('x', 65537));
        await File.WriteAllTextAsync(Path.Combine(logs.FullName, "unrelated.log"), "Couldn't set pixel format");
        launch.Exited(1);
        launch.EndLaunch();
        var selected = journal.Export.ReadLastGameRun();
        var result = await GameCrashReview.TryReadAsync(journal.Export, selected, default);
        Assert.NotNull(result);
        Assert.Equal(1, result.Read);
        Assert.Equal(1, result.Skipped);
        Assert.Contains(CrashHint.Options, result.Hints);
        Assert.Contains(CrashHint.Memory, result.Hints);
        Assert.DoesNotContain(CrashHint.Graphics, result.Hints);
        Assert.DoesNotContain("journal-secret", System.Text.Json.JsonSerializer.Serialize(result));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GameCrashReview.TryReadAsync(journal.Export, selected, new CancellationToken(true)));
        var edited = selected with { Files = selected.Files.Select(f => f with { FullPath = "unknown" }).ToArray() };
        Assert.Null(await GameCrashReview.TryReadAsync(journal.Export, edited, default));
        var next = session.TryBeginLaunch(new(game, game))!;
        next.Created(Environment.ProcessId);
        Assert.Null(await GameCrashReview.TryReadAsync(journal.Export, selected, default));
        next.Ready();
        next.Exited(0);
        next.EndLaunch();
        Assert.Null(await GameCrashReview.TryReadAsync(journal.Export, journal.Export.ReadLastGameRun(), default));
    }

    [Fact]
    public async Task JournalFollowsTheLastGameAndExportsOnlyItsFiles()
    {
        var storage = new DesktopLogs(Path.Combine(root.FullName, "profile"));
        var game = Directory.CreateDirectory(Path.Combine(root.FullName, "game")).FullName;
        var session = new LauncherSession();
        var launch = session.TryBeginLaunch(new(game, game))!;
        session.GameChanged += item => storage.Backend.RecordGameChange(item, game, "1.20.1", "java");
        launch.Created(Environment.ProcessId);
        Assert.Equal(GameRunOutcome.Running, storage.Export.ReadLastGameRun().Outcome);
        var logs = Directory.CreateDirectory(Path.Combine(game, "logs"));
        await File.WriteAllTextAsync(Path.Combine(logs.FullName, "latest.log"), "game line\n--accessToken secret-assertion");
        await File.WriteAllTextAsync(Path.Combine(logs.FullName, "private.txt"), "do not collect");
        launch.Ready();
        launch.Exited(0);
        launch.EndLaunch();
        var next = new DesktopLogs(Path.Combine(root.FullName, "profile")).Export;
        var run = next.ReadLastGameRun();
        Assert.Equal(GameRunOutcome.Normal, run.Outcome);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal("game", run.InstanceName);
        Assert.Equal("latest.log", Assert.Single(run.Files).Name);
        Assert.Equal(logs.FullName, next.GetLogFolder(true));
        var path = Path.Combine(root.FullName, "game.zip");
        var result = await next.ExportLastGameLogsAsync(path, default);
        Assert.True(result.Success, result.Message);
        using var zip = ZipFile.OpenRead(path);
        Assert.NotNull(zip.GetEntry("运行概况.txt"));
        Assert.Equal(2, zip.Entries.Count);
        using var reader = new StreamReader(zip.GetEntry("logs/latest.log")!.Open(), Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        Assert.Contains("game line", text);
        Assert.DoesNotContain("secret-assertion", text);
    }
}
