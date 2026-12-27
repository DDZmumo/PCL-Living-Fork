// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PCL;

/// <summary>Exact catalogue-to-library matches for a snapshot of local tracks.</summary>
internal sealed class NeuroCatalogMatcher
{
    // A null value is an ambiguous match, never a preference for the first file.
    readonly Dictionary<(NeuroSinger Singer, string Title), Dictionary<string, string?>> index = new();

    internal NeuroCatalogMatcher(IEnumerable<string> files, Func<string, NeuroSinger> singer)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files) {
            if (string.IsNullOrWhiteSpace(file) || file.StartsWith(@"\\", StringComparison.Ordinal) ||
                file.StartsWith("//", StringComparison.Ordinal) || file.Contains("://", StringComparison.Ordinal) ||
                !seen.Add(file.Replace('/', '\\'))) continue;
            var who = singer(file);
            if (who is not (NeuroSinger.Neuro or NeuroSinger.Evil or NeuroSinger.Duet)) continue;
            var name = StripNumber(Normalize(Path.GetFileNameWithoutExtension(file)));

            // Strip only known performer annotations. Keep "(live)", remixes
            // and other title qualifiers distinct from the unqualified track.
            if (!StripLabel(ref name, who, prefix: true) || !StripLabel(ref name, who, prefix: false)) continue;
            int divider = name.IndexOf(" - ", StringComparison.Ordinal);
            if (divider > 0 && Performer(name[..divider]) is { } prefix) {
                if (prefix != who) continue;
                name = StripNumber(name[(divider + 3)..]);
            }
            int last = name.LastIndexOf(" - ", StringComparison.Ordinal);
            if (last > 0 && Performer(name[(last + 3)..]) is { } suffix) {
                if (suffix != who) continue;
                name = name[..last];
            }
            divider = name.IndexOf(" - ", StringComparison.Ordinal);
            string artist = divider > 0 ? name[..divider] : "";
            string title = divider > 0 ? name[(divider + 3)..] : name;
            if (title.Length == 0) continue;
            var key = (who, title);
            if (!index.TryGetValue(key, out var choices)) index.Add(key, choices = new(StringComparer.Ordinal));
            if (!choices.TryAdd(artist, file)) choices[artist] = null;
        }
    }

    internal string? Match(string title, NeuroSinger singer, string originalArtist)
    {
        if (!index.TryGetValue((singer, Normalize(title)), out var choices)) return null;
        string artist = Normalize(originalArtist);
        if (artist.Length != 0 && choices.TryGetValue(artist, out var exact)) return exact;
        // A title alone can identify one undifferentiated performance. Never
        // ignore a conflicting artist or choose among multiple recordings.
        return choices.Count == 1 && choices.TryGetValue("", out var single) ? single : null;
    }

    static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024) return "";
        try { value = value.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return ""; }
        value = value.ToUpperInvariant().Replace('’', '\'').Replace('‘', '\'').Replace('【', '[').Replace('】', ']')
            .Replace('‐', '-').Replace('‑', '-').Replace('–', '-').Replace('—', '-').Replace('―', '-');
        return Regex.Replace(value, @"[\s_]+", " ").Trim();
    }

    // A bare number can itself be the title. Accept punctuated track numbers
    // or zero-padded positions, not an arbitrary leading word or year.
    static string StripNumber(string value) =>
        Regex.Replace(value, @"^(?:\[\d{1,3}\]|\(\d{1,3}\)|#?\d{1,3}\s*[-.)、·]|0\d{1,2}\s+)\s*", "");

    static bool StripLabel(ref string value, NeuroSinger singer, bool prefix)
    {
        var marker = Regex.Match(value, prefix ? @"^[\[(]([^\])]+)[\])] *-? *" : @" *[\[(]([^\])]+)[\])]$");
        if (!marker.Success || Performer(marker.Groups[1].Value) is not { } who) return true;
        if (singer != who) return false;
        value = value.Remove(marker.Index, marker.Length).Trim();
        return true;
    }

    static NeuroSinger? Performer(string label)
    {
        var token = Regex.Replace(label, @"[ ._-]", "");
        token = Regex.Replace(token, @"(?:V(?:ER)?\d+|COVER|翻唱)$", "")
            .Replace("NEUROSAMA", "NEURO").Replace("EVILNEURO", "EVIL").Replace("EVILSAMA", "EVIL")
            .Replace("小邪", "EVIL").Replace("小牛", "NEURO");
        return Regex.Replace(token, @"AND|[×X+、和]", "&") switch {
            "NEURO" => NeuroSinger.Neuro,
            "EVIL" => NeuroSinger.Evil,
            "DUET" or "TWINS" or "NEURO&EVIL" or "EVIL&NEURO" or "双子" or "合唱" or "双子合唱" => NeuroSinger.Duet,
            _ => null
        };
    }
}
