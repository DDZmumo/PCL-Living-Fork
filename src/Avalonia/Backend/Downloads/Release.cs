// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;

namespace PCLLF.Desktop.Backend;

public enum Channel { Stable, Preview, Historic, Special }

public sealed record Release(string Id, DateTimeOffset Time, Channel Channel, string Url, string Hash, bool Installable)
{
    internal bool FromMirror { get; init; }
    public string Name => Id == "20w14infinite" ? "20w14∞" : Id;
    public string Date => Time.ToLocalTime().ToString("yyyy'/'MM'/'dd HH':'mm");

    // Same group order and historical April Fools exceptions as DownloadInstallPageVanilla.
    // Browsing and saving an upstream jar don't imply the launch backend can run it.
    public static Release Parse(JToken entry)
    {
        var id = (string)entry["id"]!;
        var type = (string)entry["type"]!;
        var time = (DateTimeOffset)entry["releaseTime"]!;
        var group = type switch
        {
            "release" => Channel.Stable, "snapshot" => Snapshot(id.ToLowerInvariant(), time),
            "special" => Channel.Special, _ => Channel.Historic
        };
        return new(id, time, group, (string)entry["url"]!, (string)entry["sha1"]!, type == "release" && InstanceService.SupportedRelease(id) ||
            type == "snapshot" && group == Channel.Preview && SupportedSnapshot(id));
    }

    internal static bool SupportedSnapshot(string id) => System.Text.RegularExpressions.Regex.IsMatch(id,
        @"\A(?:(?:1[4-9]|[2-9][0-9])w[0-9]{2}[a-z]|(?:1\.[0-9]{1,2}|[2-9][0-9]\.[0-9]{1,2})(?:\.[0-9]{1,3})?-(?:pre|rc|snapshot-)[0-9]{1,3})\z");

    private static Channel Snapshot(string id, DateTimeOffset time)
    {
        if (id is "20w14infinite" or "20w14∞" or "3d shareware v1.34" or "1.rv-pre1" or "15w14a" or "2.0" or
            "22w13oneblockatatime" or "23w13a_or_b" or "24w14potato" or "25w14craftmine" or "26w14a" ||
            time.ToOffset(TimeSpan.FromHours(2)) is { Month: 4, Day: 1 }) return Channel.Special;
        return id.StartsWith("1.") && !new[] { "combat", "rc", "experimental", "pre" }.Any(id.Contains)
            ? Channel.Stable : Channel.Preview;
    }

    public static IEnumerable<Release> Pinned(IEnumerable<Release> rows)
    {
        var stable = rows.Where(v => v.Channel == Channel.Stable).MaxBy(v => v.Time);
        var preview = rows.Where(v => v.Channel == Channel.Preview).MaxBy(v => v.Time);
        if (stable != null) yield return stable;
        if (preview != null && (stable == null || preview.Time > stable.Time)) yield return preview;
    }
}
