// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// Release discovery and validation moved from LF ModLauncherUpdate and ModLauncherUpdate.ReleaseNotes.
using System.Security.Cryptography;

namespace PCLCS.Applications;

public sealed record LauncherReleaseNotes(string Version, string Markdown, string Url, bool FromRelease);
public sealed record LauncherUpdateDownload(string Url, string Target, string Hash, long Size);

/// <summary>The host owns network I/O, its cancellation mechanism and the taskbar.</summary>
public interface ILauncherUpdateTransport {
    JObject ReadJson(string url, CancellationToken token);
    JArray ReadReleaseList(string url, CancellationToken token);
    string ReadText(string url, CancellationToken token);
    void Download(LauncherUpdateDownload download, CancellationToken token);
    void Log(string message);
}

public sealed partial class LauncherUpdateApplicationService {
    public const string LauncherRepository = "DDZmumo/PCL-Living-Fork";
    public const string LauncherCnbRepository = "ddzmumo/PCL-Living-Fork";
    private const string CompatibilityRepository = "DDZmumo/LivingPCL2-Re";
    private const string CnbUrl = "https://cnb.cool/" + LauncherCnbRepository;
    private const string GitHubReleasesUrl = "https://github.com/" + LauncherRepository + "/releases";
    private const string GitHubApi = "https://api.github.com/repos/" + LauncherRepository + "/releases";
    public const string CnbManifestUrl = CnbUrl + "/-/git/raw/updates/latest.json";
    public const string CnbPreviewManifestUrl = CnbUrl + "/-/git/raw/updates/latest-preview.json";
    public const string GitHubLatestUrl = GitHubApi + "/latest";
    public const string GitHubReleaseListUrl = GitHubApi + "?per_page=30";
    private const string GitHubReleaseCatalogUrl = GitHubApi + "?per_page=100";
    private const string CnbReleaseCatalogUrl = CnbUrl + "/-/releases?page_size=100";

    public static bool ValidAssetUrl(string? value) {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo != "" || !url.IsDefaultPort || url.Fragment != "" || url.Query != "") return false;
        if (url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return url.AbsolutePath.StartsWith("/" + LauncherRepository + "/releases/download/", StringComparison.OrdinalIgnoreCase) ||
                url.AbsolutePath.StartsWith("/" + CompatibilityRepository + "/releases/download/", StringComparison.OrdinalIgnoreCase);
        return url.Host.Equals("cnb.cool", StringComparison.OrdinalIgnoreCase) &&
            url.AbsolutePath.StartsWith("/" + LauncherCnbRepository + "/-/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    public static JObject ReleaseExecutable(JObject info) {
        if (info["assets"] is not JArray assets) throw new InvalidDataException("发布中没有下载附件。");
        var executables = assets.OfType<JObject>().Where(asset =>
            asset["name"]?.Type == JTokenType.String && asset["name"]!.ToString().EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (string prefix in new[] { "PCL-Living-Fork-", "PCL Living Fork - ", "LivingPCL2-Re-" }) {
            var candidates = executables.Where(asset => asset["name"]!.ToString().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (candidates.Length == 0) continue;
            if (candidates.Length != 1) break;
            if (!ValidAssetUrl(candidates[0]["browser_download_url"]?.ToString()))
                throw new InvalidDataException("下载地址不属于本项目。");
            return candidates[0];
        }
        throw new InvalidDataException("无法确定本版本的启动器 EXE。");
    }

    private static string ValidateReleaseMetadata(JObject info, LauncherUpdateChannel channel) {
        string? tag = info?["tag_name"]?.ToString();
        if (info is null || info["tag_name"]?.Type != JTokenType.String || !LauncherUpdateVersion.TryParse(tag, out _, out var preview))
            throw new InvalidDataException("发布标签不是可识别的版本号。");
        if (info["draft"]?.Type != JTokenType.Boolean || info["prerelease"]?.Type != JTokenType.Boolean)
            throw new InvalidDataException("更新源的发布状态无效。");
        bool prerelease = (bool)info["prerelease"]!;
        if ((bool)info["draft"]! || (prerelease && channel != LauncherUpdateChannel.StableAndPrerelease))
            throw new InvalidDataException("更新源尚无符合当前通道的发布。");
        if (prerelease != (preview != "")) throw new InvalidDataException("发布标记与版本号不一致。");
        return tag!;
    }

    private sealed record Candidate(string Tag, LauncherUpdateSource Source, string Name, long Size, string ExecutableUrl, string ManifestUrl);

    private static Candidate ValidateReleaseInfo(JObject info, LauncherUpdateChannel channel, LauncherUpdateSource? expectedSource = null) {
        string tag = ValidateReleaseMetadata(info, channel);
        var executable = ReleaseExecutable(info);
        var manifests = ((JArray)info["assets"]!).OfType<JObject>().Where(asset => asset["name"]?.ToString() == "SHA256SUMS.txt").ToArray();
        if (manifests.Length != 1 || !ValidAssetUrl(manifests[0]["browser_download_url"]?.ToString()))
            throw new InvalidDataException("发布中没有可信的校验文件。");
        if (executable["size"]?.Type != JTokenType.Integer || !long.TryParse(executable["size"]!.ToString(), out long size) ||
            size <= 0 || size > 1024L * 1024 * 1024) throw new InvalidDataException("更新附件大小无效。");
        string name = executable["name"]!.ToString(), url = executable["browser_download_url"]!.ToString();
        var source = new Uri(url).Host == "cnb.cool" ? LauncherUpdateSource.Cnb : LauncherUpdateSource.GitHub;
        if (expectedSource.HasValue && source != expectedSource.Value) throw new InvalidDataException("更新附件与所选更新源不一致。");
        string prefix = DownloadPrefix(source, tag);
        string manifestUrl = manifests[0]["browser_download_url"]!.ToString();
        if (!ValidFilename(name) || url != prefix + Uri.EscapeDataString(name) || manifestUrl != prefix + "SHA256SUMS.txt")
            throw new InvalidDataException("更新附件不属于所选发布版本。");
        return new(tag, source, name, size, url, manifestUrl);
    }

    private static string DownloadPrefix(LauncherUpdateSource source, string tag) =>
        (source == LauncherUpdateSource.Cnb ? CnbUrl + "/-/releases" : GitHubReleasesUrl) + "/download/" + Uri.EscapeDataString(tag) + "/";

    // An update prepared on a non-Windows host must apply the same filename restrictions.
    private static bool ValidFilename(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name is not "." and not ".." &&
        name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0 && !name.Any(char.IsControl);

    public static bool CanInstallPageRelease(JObject release) {
        try {
            ValidateReleaseInfo(release, LauncherUpdateChannel.StableAndPrerelease);
            return true;
        } catch (InvalidDataException) { return false; }
    }

    private static LauncherUpdateSource Alternate(LauncherUpdateSource source) => source switch {
        LauncherUpdateSource.Cnb => LauncherUpdateSource.GitHub,
        LauncherUpdateSource.GitHub => LauncherUpdateSource.Cnb,
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    public List<JObject> GetPageReleases(LauncherUpdateSource source, LauncherUpdateChannel channel,
        ILauncherUpdateTransport transport, CancellationToken token = default) {
        Exception? failure = null;
        foreach (var selected in new[] { source, Alternate(source) }) {
            try {
                var releases = new List<JObject>();
                var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenPages = new HashSet<string>(StringComparer.Ordinal);
                string endpoint = selected == LauncherUpdateSource.GitHub ? GitHubReleaseCatalogUrl : CnbReleaseCatalogUrl;
                for (int page = 1; ; page++) {
                    token.ThrowIfCancellationRequested();
                    JArray entries = transport.ReadReleaseList(endpoint + "&page=" + page, token);
                    token.ThrowIfCancellationRequested();
                    if (entries.Count == 0) break;
                    string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entries.ToString(Formatting.None))));
                    if (!seenPages.Add(fingerprint)) throw new InvalidDataException("更新源重复返回同一页，未能读取完整版本列表。");
                    foreach (JObject candidate in entries.OfType<JObject>()) {
                        token.ThrowIfCancellationRequested();
                        // A release with only notes remains visible in history but is not installable.
                        try {
                            if (seenTags.Add(ValidateReleaseMetadata(candidate, channel))) releases.Add((JObject)candidate.DeepClone());
                        } catch (InvalidDataException) { }
                    }
                    if (entries.Count < 100) break;
                }
                return releases;
            } catch (Exception error) {
                error.ThrowIfCanceled();
                token.ThrowIfCancellationRequested();
                failure = error;
            }
        }
        throw new IOException("未能读取完整版本列表，请稍后重试或切换更新源。", failure);
    }

    private static IEnumerable<string> Feeds(LauncherUpdateSource source, LauncherUpdateChannel channel) {
        var order = new[] { source, Alternate(source) };
        if (channel == LauncherUpdateChannel.StableAndPrerelease) {
            foreach (var preferred in order)
                yield return preferred == LauncherUpdateSource.GitHub ? GitHubReleaseListUrl : CnbPreviewManifestUrl;
        }
        foreach (var preferred in order)
            yield return preferred == LauncherUpdateSource.GitHub ? GitHubLatestUrl : CnbManifestUrl;
    }

    public JObject FindLatestReleaseForChannel(LauncherUpdateVersion version, LauncherUpdateSource source,
        LauncherUpdateChannel channel, ILauncherUpdateTransport transport, CancellationToken token = default) {
        JObject? best = null;
        string? bestTag = null;
        Exception? failure = null;
        foreach (string endpoint in Feeds(source, channel)) {
            token.ThrowIfCancellationRequested();
            var selected = endpoint is CnbManifestUrl or CnbPreviewManifestUrl ? LauncherUpdateSource.Cnb : LauncherUpdateSource.GitHub;
            try {
                JObject? release = null;
                string? tag = null;
                if (endpoint == GitHubReleaseListUrl) {
                    var entries = transport.ReadReleaseList(endpoint, token);
                    token.ThrowIfCancellationRequested();
                    foreach (var candidate in entries.OfType<JObject>().Take(30)) {
                        token.ThrowIfCancellationRequested();
                        try {
                            string candidateTag = ValidateReleaseInfo(candidate, channel, selected).Tag;
                            if (tag is null || LauncherUpdateVersion.ComparePublicVersions(candidateTag, tag) > 0) {
                                tag = candidateTag;
                                release = candidate;
                            }
                        } catch (InvalidDataException) { }
                    }
                    if (release is null || tag is null) throw new InvalidDataException("GitHub 尚无符合当前通道的完整发布。");
                } else {
                    release = transport.ReadJson(endpoint, token);
                    token.ThrowIfCancellationRequested();
                    tag = ValidateReleaseInfo(release, channel, selected).Tag;
                }
                if (bestTag is null || LauncherUpdateVersion.ComparePublicVersions(tag, bestTag) > 0) {
                    bestTag = tag;
                    best = (JObject)release.DeepClone();
                }
                // A GitHub-first user's complete result is authoritative. A stale CNB mirror can lag GitHub.
                if ((source == LauncherUpdateSource.GitHub && selected == source) || version.NewerReleaseForChannel(tag, channel))
                    return (JObject)release.DeepClone();
            } catch (Exception error) {
                error.ThrowIfCanceled();
                token.ThrowIfCancellationRequested();
                failure = error;
                transport.Log("更新源暂不可用：" + (selected == LauncherUpdateSource.Cnb ? "CNB" : "GitHub"));
            }
        }
        return best ?? throw new IOException("CNB 与 GitHub 更新源均未返回可用发布。", failure);
    }

    public LauncherReleaseNotes ReadCurrentReleaseNotes(string version, string? summary, LauncherUpdateSource source,
        ILauncherUpdateTransport transport, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var result = new LauncherReleaseNotes(version, summary ?? "", GitHubReleasesUrl, false);
        if (!LauncherUpdateVersion.UsesPublishedReleaseNotes(version, false, true)) return result;
        string tag = "v" + version, escapedTag = Uri.EscapeDataString(tag);
        result = result with { Url = GitHubReleasesUrl + "/tag/" + escapedTag };
        foreach (var selected in new[] { source, Alternate(source) }) {
            token.ThrowIfCancellationRequested();
            try {
                string endpoint = selected == LauncherUpdateSource.Cnb ? CnbManifestUrl : GitHubApi + "/tags/" + escapedTag;
                var release = transport.ReadJson(endpoint, token);
                token.ThrowIfCancellationRequested();
                if (ValidateReleaseMetadata(release, LauncherUpdateChannel.Stable) != tag || release["body"]?.Type != JTokenType.String) continue;
                string body = release["body"]!.ToString();
                if (string.IsNullOrWhiteSpace(body) || body.Length > 1024 * 1024) continue;
                return result with { Markdown = body, FromRelease = true };
            } catch (Exception error) {
                error.ThrowIfCanceled();
                token.ThrowIfCancellationRequested();
            }
        }
        return result;
    }
}
