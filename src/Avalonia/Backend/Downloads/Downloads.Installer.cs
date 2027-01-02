// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public static partial class Downloads
{
    // Give vendor installers an empty launcher, verified base game and disposable libraries.
    // They must never see or write the user's launcher_profiles.json or live instance.
    private sealed class InstallerHome : IDisposable
    {
        private readonly DirectoryBinding root, owner;
        internal string Home => owner.LogicalPath;
        internal string Game => Child(Home, ".minecraft");
        internal string Repository => Child(Game, "libraries");
        internal string Installer => Child(Home, "installer.jar");
        internal string Version { get; }
        internal InstallerHome(string rootPath, string version)
        {
            root = DirectoryBinding.Capture(rootPath);
            Version = Leaf(version);
            string path = Child(rootPath, ".installer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            owner = DirectoryBinding.Capture(path);
        }

        internal void Validate()
        {
            root.Validate();
            owner.Validate();
            MmcInstancePaths.EnsureNoLinks(Game);
        }

        internal async Task Seed(JObject json, string client, CancellationToken token)
        {
            Validate();
            string version = Child(Game, "versions/" + Version);
            Directory.CreateDirectory(version);
            Directory.CreateDirectory(Repository);
            await File.WriteAllTextAsync(Child(Game, "launcher_profiles.json"), "{\"profiles\":{}}", token).ConfigureAwait(false);
            await File.WriteAllTextAsync(Child(version, Version + ".json"), json.ToString(), token).ConfigureAwait(false);
            await Copy(client, Child(version, Version + ".jar"), token).ConfigureAwait(false);
        }

        private static async Task Copy(string from, string to, CancellationToken token)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            await using var input = LauncherWorkspace.OpenRegularFile(from);
            await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }

        internal async Task SeedLibraries(IEnumerable<Fetch> libraries, int workers, IProgress<Transfer> progress,
            CancellationToken token)
        {
            Validate();
            var missing = new List<Fetch>();
            foreach (var file in libraries.DistinctBy(f => f.Target))
            {
                token.ThrowIfCancellationRequested();
                var path = Path.GetRelativePath(Repository, file.Target).Replace(Path.DirectorySeparatorChar, '/');
                var cache = Child(root.LogicalPath, "libraries/" + path);
                if (await Valid(file, cache, token).ConfigureAwait(false))
                {
                    await Copy(cache, file.Target, token).ConfigureAwait(false);
                    if (!await Valid(file, file.Target, token).ConfigureAwait(false)) throw new IOException("安装器支持库发生变化。");
                }
                else missing.Add(file);
            }
            await Batch(missing, workers, progress, token, "下载加载器支持库").ConfigureAwait(false);
        }

        internal async Task PublishLibraries(JObject json, CancellationToken token)
        {
            Validate();
            // The installer may also produce patched game JARs and language providers
            // that are deliberately not entries in the launch class path.
            var files = Directory.EnumerateFiles(Repository, "*.jar", new EnumerationOptions {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false,
                MaxRecursionDepth = 32 }).Take(4097).ToArray();
            if (files.Length == 0 || files.Length > 4096) throw new InvalidDataException("安装器输出的支持库数量无效。");
            var receipts = new JArray();
            var pending = new List<(string Source, string Relative)>();
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(Repository, file).Replace(Path.DirectorySeparatorChar, '/');
                var source = Child(Repository, relative);
                var info = new FileInfo(source);
                if (info.Length is 0 or > (1L << 30)) throw new InvalidDataException("安装器输出的支持库大小无效。");
                string hash;
                await using (var stream = LauncherWorkspace.OpenRegularFile(source))
                    hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                var destination = Child(root.LogicalPath, "libraries/" + relative);
                token.ThrowIfCancellationRequested();
                string? entries = IsGeneratedSrg(relative) ? SrgContents(source, token) : null;
                long size = info.Length;
                if (!File.Exists(destination)) pending.Add((source, relative));
                else if (!await Valid(new("", destination, hash, size), destination, token).ConfigureAwait(false))
                {
                    if (entries == null || SrgContents(destination, token) != entries)
                        throw new IOException("已有同名支持库的内容不同，已保留原文件：" + info.Name);
                    await using var current = LauncherWorkspace.OpenRegularFile(destination);
                    hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(current, token).ConfigureAwait(false));
                    size = current.Length;
                }
                if (!IsInstallerLibrary(relative)) continue;
                var receipt = new JObject { ["path"] = relative, ["sha256"] = hash, ["size"] = size };
                if (entries != null) receipt["entrySha256"] = entries;
                receipts.Add(receipt);
            }
            // Check all collisions first. Publication only ever adds missing
            // cache entries, even if two installations race each other.
            Validate();
            foreach (var item in pending)
            {
                token.ThrowIfCancellationRequested();
                var destination = Child(root.LogicalPath, "libraries/" + item.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(item.Source, destination);
            }
            if (receipts.Count > 0) json["pcllfInstallerFiles"] = receipts;
        }

        public void Dispose()
        {
            Validate();
            Directory.Delete(Home, true);
        }
    }

    internal static async Task<JavaRuntime> InstallerJavaAsync(int major, int workers, IProgress<Transfer> progress,
        CancellationToken token, IJavaDiscoverySource? source = null)
    {
        progress.Report(Transfer.Phase("选择安装器 Java"));
        var available = await new JavaDiscovery(source).DiscoverAsync(token).ConfigureAwait(false);
        var selected = available.Where(j => j.Supports(j.Major) && j.Major >= major)
            .OrderBy(j => j.Major).FirstOrDefault();
        if (selected != null) return selected;
        if (!AutomaticJavaRuntime.Supported) throw new IOException($"安装此组件需要 Java {major} 或更高版本。");
        return await AutomaticJavaRuntime.InstallAsync(MeloongCore.ValueRange<Version>.AtLeast(new(major, 0)),
            null, workers, progress, token).ConfigureAwait(false);
    }

    private static readonly SemaphoreSlim InstallerGate = new(1, 1);

    // Some vendor processors query Mojang even when the verified client mappings are
    // already staged. Java's HTTPS client does not read the launcher's proxy variables.
    // Keep credentials, PAC rules and unsupported bypass syntax out of JVM arguments.
    internal static string[] InstallerProxy(string? proxy, string? bypass)
    {
        if (string.IsNullOrWhiteSpace(proxy) || proxy.Length > 512 || bypass?.Length > 2048 ||
            !Uri.TryCreate(proxy, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0 ||
            uri.Port is <= 0 or > 65535 || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return [];
        var exclude = new List<string> { "localhost", "127.*", "[::1]", "0.0.0.0", "[::0]" };
        foreach (string value in (bypass ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            bool suffix = value.StartsWith('.') || value.StartsWith("*.", StringComparison.Ordinal);
            var domain = suffix ? value[(value.IndexOf('.') + 1)..] : value;
            if (domain.Length == 0 || domain.Contains('%') || domain.Contains('|') ||
                Uri.CheckHostName(domain) == UriHostNameType.Unknown) return [];
            if (Uri.CheckHostName(domain) == UriHostNameType.IPv6 && !domain.StartsWith('[')) domain = "[" + domain + "]";
            exclude.Add(domain);
            if (suffix) exclude.Add("*." + domain);
        }
        return ["-Dhttps.proxyHost=" + uri.IdnHost, "-Dhttps.proxyPort=" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-Dhttp.nonProxyHosts=" + string.Join('|', exclude.Distinct(StringComparer.OrdinalIgnoreCase))];
    }

    internal static string? InstallerFailure(string line)
    {
        if (line.Contains("PKIX path building failed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("unable to find valid certification path", StringComparison.OrdinalIgnoreCase))
            return "安装器 Java 无法验证服务器证书，请检查所用 Java 的信任库和网络代理。";
        if (line.Contains("java.net.ConnectException", StringComparison.Ordinal) ||
            line.Contains("java.net.UnknownHostException", StringComparison.Ordinal) ||
            line.Contains("java.net.SocketTimeoutException", StringComparison.Ordinal))
            return "安装器无法连接下载服务，请检查网络和 HTTPS 代理。";
        if (line.Contains("No space left on device", StringComparison.OrdinalIgnoreCase))
            return "安装器可用磁盘空间不足，请先释放空间。";
        return null;
    }

    private static async Task RunInstaller(InstallerHome workspace, JavaRuntime java, string name,
        IProgress<Transfer> progress, CancellationToken token)
    {
        bool forgeLike = name != "OptiFine";
        if (workspace.Home.Contains(Path.PathSeparator)) throw new IOException("安装器目录包含 Java 类路径分隔符。");
        var start = new ProcessStartInfo(java.Path) {
            WorkingDirectory = workspace.Home, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string key in new[] { "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH" })
            start.Environment.Remove(key);
        start.Environment["APPDATA"] = start.Environment["HOME"] = workspace.Home;
        start.ArgumentList.Add("-Duser.home=" + workspace.Home);
        start.ArgumentList.Add("-Djava.io.tmpdir=" + Directory.CreateDirectory(Child(workspace.Home, "temp")).FullName);
        start.ArgumentList.Add("-Djava.awt.headless=true");
        start.ArgumentList.Add("-Dfile.encoding=UTF-8");
        if (forgeLike)
        {
            string? Option(string lower) => start.Environment.TryGetValue(lower, out var value) ||
                start.Environment.TryGetValue(lower.ToUpperInvariant(), out value) ? value : null;
            foreach (var option in InstallerProxy(Option("https_proxy"), Option("no_proxy")))
                start.ArgumentList.Add(option);
            // Both Forge and NeoForge provide this entry point. Use the verified
            // vendor installer directly; no third-party bootstrapper is needed.
            start.ArgumentList.Add("-jar");
            start.ArgumentList.Add(workspace.Installer);
            start.ArgumentList.Add("--installClient");
            start.ArgumentList.Add(workspace.Game);
        }
        else
        {
            start.ArgumentList.Add("-cp");
            start.ArgumentList.Add(workspace.Installer);
            start.ArgumentList.Add("optifine.Installer");
        }
        using var process = new Process { StartInfo = start };
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        await InstallerGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            workspace.Validate();
            time.CancelAfter(TimeSpan.FromMinutes(12));
            string stage = "安装 " + name;
            progress.Report(Transfer.Phase(stage));
            if (!process.Start()) throw new IOException("无法启动 " + name + " 安装器。");
            int last = 0;
            string? cause = null;
            async Task Drain(StreamReader reader, bool output)
            {
                var redactor = new LogExportBackend.LineSanitizer();
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (InstallerFailure(line) is { } hint) Interlocked.CompareExchange(ref cause, hint, null);
                    var safe = redactor.Clean(line);
                    if (!output || line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("failed", StringComparison.OrdinalIgnoreCase)) Trace.WriteLine($"[{name}] {safe}");
                    if (!output) continue;
                    int step = line.Trim() switch
                    {
                        "Extracting json" => 10, "Downloading libraries" => 20, "Building Processors" => 32,
                        "Task: DOWNLOAD_MOJMAPS" => 40, "Task: MERGE_MAPPING" => 50, "Processing Complete" => 67,
                        "Sorting" => 80, "Remapping final jar" => 85, "Injecting profile" => 98, _ => 0
                    };
                    if (step <= last) continue;
                    last = step;
                    progress.Report(new(step, 100, stage) { Stage = stage });
                }
            }
            var drain = Task.WhenAll(Drain(process.StandardOutput, true), Drain(process.StandardError, false));
            try
            {
                await process.WaitForExitAsync(time.Token).ConfigureAwait(false);
                await drain.WaitAsync(time.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await drain.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                throw new IOException(name + " 安装超时。请检查下载网络和安全软件后重试。");
            }
            if (process.ExitCode != 0 && cause != null)
                throw new IOException($"{name} · {LauncherText.Get(cause)} ({process.ExitCode})");
            if (process.ExitCode != 0)
                throw new IOException($"{name} 安装器未完成，请检查所选版本、Java 和网络连接（退出码 {process.ExitCode}）。");
            progress.Report(new(100, 100, stage) { Stage = stage });
            workspace.Validate();
        }
        finally { InstallerGate.Release(); }
    }
}
