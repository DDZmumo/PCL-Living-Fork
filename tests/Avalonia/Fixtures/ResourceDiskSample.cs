// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.TestFixtures;

/// <summary>Identical archives, local names, platform replies and filesystem assertions for both desktop clients.</summary>
internal sealed class ResourceDiskSample : IDisposable
{
    private enum Scenario { Single, Batch, Cancel, Corrupt, NoSpace, LockDuring, FileInUse }
    internal const string Version = "1.20.1";
    private readonly Scenario scenario;
    private readonly CancellationTokenSource stop = new();
    private FileStream? busy;
    private int writes;
    private readonly byte[] before = Zip("original"), after = Zip("updated");
    private readonly string game;
    internal string Id => scenario.ToString();
    internal string Folder => Path.Combine(game, "resourcepacks");
    private static readonly string[] Names = ["本地 A.zip", "本地 B.zip", "本地 C.zip"];
    private string Local(int index) => Path.Combine(Folder, Names[index]);
    internal bool Single => scenario == Scenario.Single;
    internal bool Success => scenario is Scenario.Single or Scenario.Batch;
    internal CancellationToken Token => stop.Token;
    private const string Options = "resourcePacks:[\"vanilla\",\"file/本地 A.zip\",\"file/本地 B.zip\"]\n";

    private static byte[] Zip(string label)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("pack.mcmeta", CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{\"pack\":{\"pack_format\":15,\"description\":\"" + label + "\"}}");
        }
        return bytes.ToArray();
    }

    private ResourceDiskSample(string root, Scenario mode)
    {
        scenario = mode;
        game = Path.Combine(root, "versions", Id);
        if (Directory.Exists(game)) throw new IOException("Fixture workspace must be new.");
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(game, "options.txt"), Options);
        // Three copies have the same hash. Locking one must not hide or overwrite the other two.
        for (int i = 0; i < Names.Length; i++) File.WriteAllBytes(Local(i), before);
        ResourceUpdateLocks.SetLocked([Local(2)], true);
    }

    internal JObject Match(bool latest, bool sha512)
    {
        var bytes = latest ? after : before;
        string id = latest ? "next" : "installed";
        var version = JObject.FromObject(new
        {
            id, project_id = "project", name = id, version_number = latest ? "2" : "1", version_type = "release",
            date_published = latest ? "2025-02-01T00:00:00Z" : "2025-01-01T00:00:00Z",
            downloads = 3, game_versions = new[] { Version }, loaders = new[] { "minecraft" },
            dependencies = Array.Empty<object>(),
            files = new[] { new { filename = id + ".zip", size = bytes.Length, primary = true,
                url = "https://cdn.modrinth.com/data/project/versions/" + id + "/" + id + ".zip",
                hashes = new { sha1 = Convert.ToHexStringLower(SHA1.HashData(bytes)),
                    sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes)) } } }
        });
        var key = sha512 ? SHA512.HashData(before) : SHA1.HashData(before);
        return new JObject { [Convert.ToHexStringLower(key)] = version };
    }

    internal static JArray Projects() => new(new JObject
        { ["id"] = "project", ["title"] = "Textures", ["project_type"] = "resourcepack" });

    internal void CheckChoices(IEnumerable<string> names)
    {
        if (!names.Order(StringComparer.Ordinal).SequenceEqual(Names.Take(2)))
            throw new InvalidOperationException("A locked duplicate was offered or an unlocked copy was hidden.");
    }

    internal void Download(string path)
    {
        Token.ThrowIfCancellationRequested();
        if (++writes > (Single ? 1 : 2)) throw new InvalidOperationException("Repeated transfer.");
        if (writes == 2 && scenario == Scenario.NoSpace)
        {
            File.WriteAllBytes(path, after[..12]);
            throw new IOException("Injected disk full", unchecked((int)0x80070070));
        }
        var payload = after.ToArray();
        if (writes == 2 && scenario == Scenario.Corrupt) payload[4] ^= 1;
        File.WriteAllBytes(path, payload);
        if (writes != 1) return;
        if (scenario == Scenario.LockDuring) ResourceUpdateLocks.SetLocked([Local(0)], true);
        if (scenario == Scenario.Cancel) stop.Cancel();
        if (scenario == Scenario.FileInUse) busy = File.Open(Local(0), FileMode.Open, FileAccess.Read, FileShare.None);
    }

    internal static async Task RunAsync(string root, Func<ResourceDiskSample, Task> update, Action<string> log)
    {
        foreach (var mode in Enum.GetValues<Scenario>())
        {
            if (mode == Scenario.FileInUse && !OperatingSystem.IsWindows()) continue;
            using var sample = new ResourceDiskSample(root, mode);
            bool returned = false;
            try { await update(sample); returned = true; }
            catch (OperationCanceledException) when (sample.Token.IsCancellationRequested) { }
            catch (IOException) when (!sample.Success && mode != Scenario.Cancel) { }
            finally { sample.busy?.Dispose(); }
            if (returned != sample.Success || sample.writes != (mode is Scenario.Single or Scenario.Cancel ? 1 : 2))
                throw new InvalidOperationException($"Wrong result or transfer count for {mode} ({returned}, {sample.writes}).");
            sample.Verify(log);
        }
    }

    private void Verify(Action<string> log)
    {
        if (File.ReadAllText(Path.Combine(game, "options.txt")) != Options ||
            !Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).SequenceEqual(Names))
            throw new InvalidOperationException($"Options, local names or staging changed for {Id}.");
        var hashes = new List<string>();
        for (int i = 0; i < Names.Length; i++)
        {
            var bytes = File.ReadAllBytes(Local(i));
            bool changed = Success && i < (Single ? 1 : 2);
            bool locked = i == 2 || (i == 0 && scenario == Scenario.LockDuring);
            if (!bytes.SequenceEqual(changed ? after : before) || ResourceUpdateLocks.IsLocked(Local(i)) != locked)
                throw new InvalidOperationException($"Unexpected archive or lock for {Id}, item {i}.");
            hashes.Add(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        log($"PACK-DISK {Id} {writes} {string.Join(" ", hashes)}");
    }

    public void Dispose() { busy?.Dispose(); stop.Dispose(); }
}
