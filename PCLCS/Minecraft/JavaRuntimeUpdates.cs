// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.IO;

namespace PCLCS;

public enum JavaUpdateState { Available, Current, Unknown, NoPackage }

public sealed record JavaUpdateResult(JavaUpdateState State, JavaRuntimePackage? Package = null);

public sealed partial class JavaRuntimeCatalog {
    private static readonly Regex MsiFileName = new(@"\A[a-zA-Z0-9][a-zA-Z0-9._+-]{0,191}\.[mM][sS][iI]\z");

    public static bool SupportsInstaller(string distribution) => distribution is
        "temurin" or "zulu" or "microsoft" or "liberica" or "corretto" or "semeru" or "sap_machine";

    // Foojay often omits Zulu's MSI digest. Azul exposes it on the specific release line.
    // FX and non-FX packages can have the same Java version, so match the actual CDN asset.
    private async Task<string?> ReadZuluInstallerSha256Async(JavaRuntimePackage package, Uri download, CancellationToken token) {
        string version = package.Version.Split('+')[0].Replace('_', '.');
        var uri = new Uri("https://api.azul.com/metadata/v1/zulu/packages/" +
            $"?java_version={Uri.EscapeDataString(version)}&os=windows&archive_type=msi&java_package_type={package.PackageType}" +
            "&release_status=ga&availability_types=CA&include_fields=sha256_hash");
        var json = await ReadTextAsync(uri, MaxJsonBytes, "Azul", token).ConfigureAwait(false);
        JArray entries;
        try { entries = JArray.Parse(json); }
        catch (JsonException) { return null; }
        string? checksum = null;
        foreach (var entry in entries.OfType<JObject>()) {
            if (Field(entry, "name") != package.FileName || Field(entry, "download_url") != download.AbsoluteUri) continue;
            string? digest = NormalizeSha256(Field(entry, "sha256_hash"));
            if (digest is null || checksum != null && checksum != digest) return null;
            checksum = digest;
        }
        return checksum;
    }

    internal static bool OfficialInstaller(JavaRuntimePackage package, Uri uri) =>
        MsiFileName.IsMatch(package.FileName) && OfficialRelease(package,uri);

    private static bool OfficialRelease(JavaRuntimePackage package, Uri uri) {
        if (!IsHttps(uri) || !uri.IsDefaultPort || uri.Fragment.Length > 0 ||
            !string.Equals(Uri.UnescapeDataString(uri.Segments[^1]), package.FileName, StringComparison.Ordinal)) return false;
        var major = package.MajorVersion.ToString(CultureInfo.InvariantCulture);
        bool GitHub(string repo) => ReleaseTag(uri, "github.com", "/" + repo + "/releases/download/", package.FileName) is { Length: > 0 };
        return package.Distribution switch {
            "temurin" => GitHub($"adoptium/temurin{major}-binaries"),
            "semeru" => GitHub($"ibmruntimes/semeru{major}-binaries"),
            "sap_machine" => GitHub("SAP/SapMachine"),
            "liberica" => GitHub("bell-sw/Liberica"),
            "microsoft" => uri.Host == "aka.ms" && uri.AbsolutePath == "/download-jdk/" + package.FileName,
            "zulu" => uri.Host == "cdn.azul.com" && uri.AbsolutePath == "/zulu/bin/" + package.FileName,
            "corretto" => ReleaseTag(uri, "corretto.aws", "/downloads/resources/", package.FileName) is { } tag && CorrettoTag.IsMatch(tag),
            _ => false
        };
    }

    // Do not turn a ZIP URL into an MSI URL. Resolve the installer as a distinct, exact catalogue asset.
    public async Task<(JavaRuntimePackage Package, JavaRuntimeArchive Archive)> ResolveInstallerAsync(
        JavaRuntimePackage selected, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!SupportsInstaller(selected.Distribution) || !ZipFileName.IsMatch(selected.FileName) ||
            selected.PackageType is not ("jdk" or "jre"))
            throw new InvalidDataException(LauncherText.Get("此发行版不支持官方安装包，请改用 ZIP 安装。"));
        var variants = await SearchPackagesAsync(selected.MajorVersion, selected.Architecture, selected.Distribution,
            selected.PackageType, true, token).ConfigureAwait(false);
        string stem = Path.GetFileNameWithoutExtension(selected.FileName);
        if (selected.Distribution == "corretto" && stem.EndsWith("-windows-x64-jdk", StringComparison.Ordinal))
            stem = stem[..^4];
        var matches = variants.Where(p => p.Version == selected.Version &&
            string.Equals(stem, Path.GetFileNameWithoutExtension(p.FileName), StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1) throw new InvalidDataException(LauncherText.Get("没有与所选版本、架构和包类型完全对应的 MSI，请改用 ZIP 安装。"));
        var installer = matches[0];
        return (installer, await ResolveFileAsync(installer, true, token).ConfigureAwait(false));
    }

    public Task<JavaUpdateResult> CheckUpdateAsync(Java runtime, CancellationToken token) =>
        CheckUpdateAsync(runtime, token, null);

    internal async Task<JavaUpdateResult> CheckUpdateAsync(Java runtime, CancellationToken token,
        Func<string, CancellationToken, Task<string>>? runProbe) {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(runtime.JavaExePath)) return new(JavaUpdateState.Unknown);
        // Probe a replacement separately. A row may lack metadata from an older cache,
        // but it must never show a package for a different runtime than its labels.
        if (runtime.Version is null || !runtime.MatchesDiscoveredVersion(runtime.Version) ||
            string.IsNullOrWhiteSpace(runtime.RuntimeVersion) || string.IsNullOrWhiteSpace(runtime.PackageType) ||
            string.IsNullOrWhiteSpace(runtime.Distribution) || string.IsNullOrWhiteSpace(runtime.Architecture)) {
            // Java.Folder uses Windows comparison separators even on non-Windows probe hosts.
            string folder = Path.TrimEndingDirectorySeparator(runtime.Folder.Replace('\\', Path.DirectorySeparatorChar));
            var fresh = new Java(folder);
            static bool Changed(string? cached, string? detected) =>
                !string.IsNullOrWhiteSpace(cached) && !string.Equals(cached, detected, StringComparison.OrdinalIgnoreCase);
            if (!await fresh.CheckForDiscoveryAsync(token, runProbe).ConfigureAwait(false) ||
                (runtime.Version != null && runtime.Version.Major != fresh.Version?.Major) ||
                Changed(runtime.Distribution, fresh.Distribution) ||
                Changed(WindowsJavaDiscovery.Architecture(runtime.Architecture), fresh.Architecture) ||
                Changed(runtime.PackageType, fresh.PackageType))
                return new(JavaUpdateState.Unknown);
            runtime = fresh;
        }
        string? vendor = Distributions.FirstOrDefault(v => string.Equals(v.Value, runtime.Distribution, StringComparison.OrdinalIgnoreCase)).Key;
        string? arch = NormalizeArchitecture(runtime.Architecture);
        string? type = NormalizeFilter(runtime.PackageType);
        var installed = ParseUpdateVersion(runtime.RuntimeVersion);
        if (vendor is null || arch is null || type is not ("jre" or "jdk") || installed is null ||
            installed.Value.Core.Major is < MinimumMajor or > MaximumMajor)
            return new(JavaUpdateState.Unknown);
        var entries = await SearchAsync(installed.Value.Core.Major, arch, vendor, type, token).ConfigureAwait(false);
        return CompareUpdates(vendor, arch, type, runtime.RuntimeVersion!, entries);
    }

    // Oracle also ships 26.0.2+10-55 and 17.0.21.0.3+1-LTS-2. Preserve the fifth
    // version component, but ignore the optional vendor suffix after a GA build.
    private static readonly Regex ExtendedVersion = new(
        @"\A(?<core>[0-9]+(?:\.[0-9]+){0,3})(?:\.(?<tail>[0-9]+))?(?:(?<build>\+[0-9]+)(?:-LTS)?(?:-[0-9]+)?)?\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static (Version Core, int Tail, int? Build)? ParseUpdateVersion(string? value) {
        if (ParseRuntimeVersion(value) is { } standard) return (standard.Core, 0, standard.Build);
        if (value is not { Length: > 0 and <= 128 }) return null;
        var match = ExtendedVersion.Match(value);
        int tail = 0;
        if (!match.Success || (match.Groups["tail"].Success && !int.TryParse(match.Groups["tail"].Value, out tail)) ||
            ParseRuntimeVersion(match.Groups["core"].Value + match.Groups["build"].Value) is not { } parsed) return null;
        return (parsed.Core, tail, parsed.Build);
    }

    internal static JavaUpdateResult CompareUpdates(string vendor, string architecture, string type,
        string current, IReadOnlyList<JavaRuntimePackage> packages) {
        if (ParseUpdateVersion(current) is not { } installed) return new(JavaUpdateState.Unknown);
        var compatible = packages.Where(p => p.Distribution == vendor && p.Architecture == architecture &&
            p.PackageType == type && p.MajorVersion == installed.Core.Major && ZipFileName.IsMatch(p.FileName))
            .Select(p => (Package: p, Parsed: ParseUpdateVersion(p.Version)))
            .Where(p => p.Parsed?.Core.Major == installed.Core.Major)
            .OrderByDescending(p => p.Parsed!.Value.Core)
            .ThenByDescending(p => p.Parsed!.Value.Tail)
            .ThenByDescending(p => p.Parsed!.Value.Build)
            .ThenBy(p => p.Package.FileName.Length)
            .ToArray();
        if (compatible.Length == 0) return new(JavaUpdateState.NoPackage);
        var latest = compatible[0].Parsed!.Value;
        int order = latest.Core.CompareTo(installed.Core);
        if (order == 0) order = latest.Tail.CompareTo(installed.Tail);
        if (order == 0 && latest.Build != installed.Build) {
            if (installed.Build == null || latest.Build == null) return new(JavaUpdateState.Unknown);
            order = latest.Build.Value.CompareTo(installed.Build.Value);
        }
        return order > 0 ? new(JavaUpdateState.Available, compatible[0].Package) : new(JavaUpdateState.Current);
    }
}
