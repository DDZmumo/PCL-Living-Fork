// SPDX-License-Identifier: MPL-2.0
using System.Text;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

/// <summary>
/// Resolve Java from the same Mojang catalogue as the Windows launcher. The
/// instance can suggest a component name but cannot supply a URL or an executable.
/// Publish only after the complete runtime is checked and its Java probe succeeds.
/// </summary>
public static class AutomaticJavaRuntime
{
    private const string Index = "https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string Root => Path.GetFullPath(Path.Combine(DesktopPaths.Runtime, "MojangJava"));
    public static bool Supported => DesktopTarget.Current is { Windows: true, JavaArch: "x64" };

    internal static LegacyJavaRuntime Select(JToken index, ValueRange<Version> range, string? preferred,
        CancellationToken token)
    {
        if (index["windows-x64"] is not JObject) throw new InvalidDataException("Java 下载目录中没有 Windows x64 项。");
        var options = LegacyJavaService<Instance>.ParseRuntimeIndex(index.ToString(Newtonsoft.Json.Formatting.None), token);
        return options.Where(x => range.Contains(x.JavaVersion))
            .OrderByDescending(x => x.ComponentName.Equals(preferred, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.ComponentName.EndsWith("-snapshot", StringComparison.Ordinal))
            .FirstOrDefault() ?? throw new IOException($"未找到符合 {range} 的 Mojang Java，请在设置中下载或导入。");
    }

    internal static Fetch Item(JObject source, string path, bool metadata)
    {
        var hash = (string?)source["sha1"];
        long size = (long?)source["size"] ?? -1;
        string url = (string?)source["url"] ?? "";
        if (hash is not { Length: 40 } || !hash.All(Uri.IsHexDigit) ||
            size < 0 || size > (metadata ? 8L << 20 : 512L << 20) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host != (metadata ? "piston-meta.mojang.com" : "piston-data.mojang.com") ||
            !uri.AbsolutePath.StartsWith((metadata ? "/v1/packages/" : "/v1/objects/") + hash + "/", StringComparison.Ordinal))
            throw new InvalidDataException("Java 下载清单包含无效地址、校验值或大小。");
        return new(url, path, hash, size);
    }

    internal static List<Fetch> Plan(JObject manifest, string folder, CancellationToken token)
    {
        if (manifest["files"] is not JObject files || files.Count is 0 or > 16_384)
            throw new InvalidDataException("Java 运行时文件清单不完整。");
        List<Fetch> plan = [];
        var relative = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var file in files.Properties())
        {
            token.ThrowIfCancellationRequested();
            var name = file.Name;
            if (name.Length > 512 || !relative.Add(name) || name.Split('/').Any(p =>
                p is "" or "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                p.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0 || p.Any(char.IsControl)))
                throw new InvalidDataException("Java 运行时文件路径无效。");
            if ((string?)file.Value["type"] == "directory") continue;
            if ((string?)file.Value["type"] != "file" || file.Value["downloads"]?["raw"] is not JObject raw)
                throw new InvalidDataException("Java 清单包含无法安全安装的文件。");
            var item = Item(raw, Child(folder, name), false);
            bytes += item.Size!.Value;
            if (bytes > 1L << 30) throw new InvalidDataException("Java 运行时超出安装大小限制。");
            plan.Add(item);
        }
        if (!plan.Any(f => f.Target.Equals(Path.Combine(folder, "bin", "java.exe"), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Java 清单缺少 bin/java.exe。");
        return plan;
    }

    internal static ValueRange<Version> Range(Instance game, GameSettings local)
    {
        if (local.EffectiveJavaMode is not (0 or 1))
            throw new IOException("请先在实例 Java 设置中选择有效的指定运行时。");
        var range = game.JavaRequirement ?? ValueRange<Version>.ClosedOpen(new(game.Java, 0), new(game.Java + 1, 0));
        if (local.EffectiveJavaMode == 1)
        {
            if (!GameSettings.TryParseRange(local.JavaRange, out var requested))
                throw new IOException("实例指定的 Java 版本范围无效。");
            range = range.Intersect(requested);
        }
        if (range.IsEmpty()) throw new IOException("实例的 Java 范围与游戏或加载器不兼容。");
        return range;
    }

    public static Task<JavaRuntime> PrepareAsync(Instance game, GameSettings preferences, int workers,
        IProgress<Transfer> progress, CancellationToken token)
    {
        var range = Range(game, preferences);
        return Task.Run(() => InstallAsync(range, game.JavaComponent, workers, progress, token), token);
    }

    internal static async Task<JavaRuntime> InstallAsync(ValueRange<Version> range, string? component, int workers,
        IProgress<Transfer> progress, CancellationToken token)
    {
        if (!Supported) throw new PlatformNotSupportedException("请在此平台的 Java 设置中选择本机运行时。");
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            progress.Report(Transfer.Phase("查询 Mojang Java 运行时"));
            var choice = Select(await Downloads.Json(Index, token).ConfigureAwait(false), range, component, token);
            if (choice.Java["manifest"] is not JObject manifest) throw new InvalidDataException("缺少 Java 运行时清单。");
            var entry = Item(manifest, "", true);
            string root = Root;
            MmcInstancePaths.EnsureNoLinks(root);
            Directory.CreateDirectory(root);
            var owner = DirectoryBinding.Capture(root);
            var final = Child(root, entry.Hash);
            var fresh = !Directory.Exists(final);
            var directory = fresh ? Child(root, ".install-" + Guid.NewGuid().ToString("N")) : final;
            if (fresh) Directory.CreateDirectory(directory);
            var staging = DirectoryBinding.Capture(directory);
            bool published = false;
            try
            {
                MmcInstancePaths.EnsureNoLinks(directory);
                var descriptor = Child(directory, "runtime-manifest.json");
                await Downloads.GetAsync(entry with { Target = descriptor }, token).ConfigureAwait(false);
                var data = JObject.Parse(await File.ReadAllTextAsync(descriptor, Encoding.UTF8, token).ConfigureAwait(false));
                var plan = Plan(data, directory, token);
                await Downloads.Batch(plan, workers, progress, token, LauncherText.Format("准备 Java {0}", choice.JavaVersion.Major)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                owner.Validate();
                staging.Validate();
                var java = await new JavaDiscovery().ProbeAsync(Child(directory, "bin/java.exe"), token).ConfigureAwait(false);
                if (!java.Supports(choice.JavaVersion.Major) || !range.Contains(GameSettings.VersionOf(java)))
                    throw new InvalidDataException($"已下载的 Java {java.Version} 不符合游戏要求 {range}。");
                token.ThrowIfCancellationRequested();
                if (fresh)
                {
                    owner.Validate();
                    staging.Validate();
                    Directory.Move(directory, final);
                    published = true;
                }
                return java with { Path = Child(final, "bin/java.exe") };
            }
            finally
            {
                if (fresh && !published && Directory.Exists(directory))
                {
                    owner.Validate();
                    staging.Validate();
                    Directory.Delete(directory, true);
                }
            }
        }
        finally { Gate.Release(); }
    }
}
