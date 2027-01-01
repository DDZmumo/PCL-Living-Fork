// SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public static partial class LaunchPlan
{
    internal static IReadOnlyList<LegacyMinecraftLibrary> ResolveLibraries(DesktopGameProfile profile,
        DesktopTarget target, CancellationToken token)
    {
        var instance = profile.Game;
        string root = instance.Root;
        string folder = LibraryFiles.Child(root, "libraries");
        var entries = (JArray)profile.Metadata["libraries"]!;
        var maven = new JArray();
        var result = new List<LegacyMinecraftLibrary>();
        foreach (var value in entries)
        {
            token.ThrowIfCancellationRequested();
            if (value is not JObject entry) throw new InvalidDataException("支持库条目格式无效。");
            if (!IncludesLibrary(entry, target)) continue;
            var artifact = entry["downloads"]?["artifact"];
            string? path = (string?)artifact?["path"];
            if (path != null) CheckPath(folder, path, target);
            string? name = (string?)entry["name"];
            if (name != null && name.Count(c => c == ':') >= 2)
            {
                if (name.Length > 1024 || name.Split(':').Any(p => p is "" or "." or ".." ||
                    p.IndexOfAny(['/', '\\', ';', '\0']) >= 0))
                    throw new InvalidDataException("支持库坐标无效。");
                maven.Add(entry);
            }
            else
            {
                // Some locally assembled manifests only contain the artifact.
                if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("支持库缺少文件名。");
                result.Add(new LegacyMinecraftLibrary { OriginalName = name, LocalPath = CheckPath(folder, path, target),
                    Url = (string?)artifact?["url"], Size = (long?)artifact?["size"] ?? 0, SHA1 = (string?)artifact?["sha1"] });
            }
        }
        if (maven.Count > 0)
        {
            var resolved = InstanceCatalogService.ResolveDesktopLibraries(root, new JObject { ["libraries"] = maven },
                instance.Version, target.MinecraftOS, r => Allowed(r, target: target), token);
            foreach (var file in resolved)
            {
                string relative = Path.GetRelativePath(folder, file.LocalPath).Replace(Path.DirectorySeparatorChar, '/');
                file.LocalPath = CheckPath(folder, relative, target);
                if (target.IncludesArtifact(relative) || file.IsNatives) result.Add(file);
            }
        }
        return result;
    }

    private static string CheckPath(string folder, string path, DesktopTarget target)
    {
        if (path.Contains(target.ClasspathSeparator) || path.Contains('\\') || path.Contains(':') ||
            path.Split('/').Any(part => part is "" or ".." or "."))
            throw new InvalidDataException("支持库路径无效。");
        return LibraryFiles.Child(folder, path);
    }

    private static async Task VerifyLibraries(IReadOnlyList<LegacyMinecraftLibrary> libraries, bool parallel, CancellationToken token)
    {
        async ValueTask Verify(LegacyMinecraftLibrary file, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (new FileInfo(file.LocalPath) is not { Exists: true, Length: > 0 })
                throw new FileNotFoundException("缺少文件：" + file.LocalPath);
            try { await InstalledGameService.VerifyFileAsync(file.LocalPath,
                file.Size > 0 ? file.Size : null, file.SHA1, ct).ConfigureAwait(false); }
            catch (InvalidDataException error) { throw new InvalidDataException($"{error.Message} {file.LocalPath}", error); }
        }
        if (parallel && libraries.Count > 1)
            await Parallel.ForEachAsync(libraries, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, Verify)
                .ConfigureAwait(false);
        else foreach (var file in libraries) await Verify(file, token).ConfigureAwait(false);
    }

    private static void AddJvmArguments(Collection<string> args, DesktopGameProfile profile, JArray? jvm,
        Dictionary<string, string> values, string[] files, bool demo, bool external, DesktopTarget target)
    {
        var tokens = Rules(target, demo).Tokens(jvm).ToList();
        bool classpath = false, natives = false;
        bool legacy = !string.IsNullOrWhiteSpace((string?)profile.Metadata["minecraftArguments"]);
        var comparer = target.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        for (int index = 0; index < tokens.Count; index++)
        {
            string raw = tokens[index];
            string arg = GameManifestRules.Expand(raw, values);
            if (arg is "-cp" or "-classpath" or "--class-path")
            {
                if (classpath || ++index >= tokens.Count || tokens[index] != "${classpath}")
                    throw new InvalidDataException("版本信息中的 Java 类路径无效。");
                classpath = true;
                args.Add("-cp");
                args.Add(values["classpath"]);
                continue;
            }
            if (arg is "-p" or "--module-path")
            {
                if (profile.Game.LoaderKey is not ("forge" or "neoforge") || ++index >= tokens.Count)
                    throw new InvalidDataException("缺少加载器模块路径。");
                var paths = GameManifestRules.Expand(tokens[index], values).Split(target.ClasspathSeparator);
                var declared = files.ToHashSet(comparer);
                foreach (var path in paths)
                    if (!Path.IsPathFullyQualified(path) || !declared.Contains(Path.GetFullPath(path)))
                        throw new InvalidDataException("加载器模块路径未在支持库中声明：" + Path.GetFileName(path));
                args.Add(arg);
                args.Add(string.Join(target.ClasspathSeparator, paths));
                continue;
            }
            string option = arg.Split('=', 2)[0];
            if (option is "--add-opens" or "--add-exports" or "--add-modules" or "--enable-native-access" or "--add-reads")
            {
                bool pair = option.Length == arg.Length;
                string parameter = pair ? ++index < tokens.Count ? tokens[index] : "" : arg[(option.Length + 1)..];
                if (!Regex.IsMatch(parameter, @"\A[a-zA-Z0-9_.$]+(?:[a-zA-Z0-9_.$/,=-]*)\z", RegexOptions.NonBacktracking))
                    throw new InvalidDataException("加载器模块参数格式无效。");
                args.Add(arg);
                if (pair) args.Add(parameter);
                continue;
            }
            bool platform = target.Family == DesktopFamily.MacOS && arg == "-XstartOnFirstThread" ||
                target.Windows && arg == "-XX:HeapDumpPath=MojangTricksIntelDriversForPerformance_javaw.exe_minecraft.exe.heapdump";
            if (platform || profile.Game.LoaderKey is ("fabric" or "quilt") && arg is ("-XX:+UnlockDiagnosticVMOptions" or "-XX:-UseBASE64Intrinsics") ||
                arg is "--sun-misc-unsafe-memory-access=allow" or "-XX:+IgnoreUnrecognizedVMOptions" or
                "-XX:StackShadowPages=32")
            { args.Add(arg); continue; }
            if (!arg.StartsWith("-D", StringComparison.Ordinal) || arg.Contains('\0') ||
                arg.StartsWith("-Dauthlibinjector.", StringComparison.OrdinalIgnoreCase) ||
                external && (arg.StartsWith("-Duser.dir=", StringComparison.Ordinal) ||
                    arg.StartsWith("-Djava.system.class.loader=", StringComparison.Ordinal)))
                throw new InvalidDataException("检测到未授权的 JVM 参数。");
            if (arg.StartsWith("-Djava.library.path=", StringComparison.Ordinal))
            {
                if (raw is not ("-Djava.library.path=${natives_directory}" or "-Djava.library.path=${natives_directory}/java"))
                    throw new InvalidDataException("原生库路径无效。");
                natives = true;
            }
            args.Add(arg);
        }
        if (!classpath && !legacy) throw new InvalidDataException("版本信息缺少 Java 类路径。");
        if (!natives) args.Add("-Djava.library.path=" + values["natives_directory"]);
        if (!classpath) { args.Add("-cp"); args.Add(values["classpath"]); }
    }
}
