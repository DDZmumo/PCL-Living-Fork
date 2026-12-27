using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualBasic;
using MeloongCore.Extensions;

namespace PCLCS;

// Keep index values independent of the query. A canceled worker can overlap the
// next search on the same launcher, including its direct Modrinth lookup.
internal readonly record struct ResourceSearchEntry<T>(T Item, string[]? Names, string Keywords, double KeywordWeight) {
    internal bool HasExactAlias(string query) => Keywords == query || (Names != null && Array.IndexOf(Names, query) >= 0);
}
internal readonly record struct ResourceSearchMatch<T>(ResourceSearchEntry<T> Entry, double Similarity, bool AbsoluteRight) {
    internal T Item => Entry.Item;
}

internal static class ResourceSearchMatching {
    // LF scores pairs of sources: optional translated names (weight 1) and
    // slug / description (weight 0.5 or 0.05). Keep these inline in the index
    // instead of retaining a list and several wrapper objects per project.
    private static int RemoveSpaces(Span<char> text) {
        int used = 0;
        foreach (char c in text) if (c != ' ') text[used++] = c;
        return used;
    }

    private static double Similarity(string source, string query) {
        if (string.IsNullOrEmpty(source) || query.Length == 0) return 0;
        Span<char> str = source.Length <= 256 ? stackalloc char[source.Length] : new char[source.Length];
        int written = source.AsSpan().ToLowerInvariant(str);
        int sourceLength = RemoveSpaces(str[..written]), queryLength = query.Length;
        int remaining = sourceLength;
        int qp = 0;
        double lenSum = 0;
        while (qp < queryLength) {
            int sp = 0, lenMax = 0, spMax = 0;
            while (sp < remaining) {
                int len = 0;
                while (qp + len < queryLength && sp + len < remaining && str[sp + len] == query[qp + len]) len++;
                if (len > lenMax) { lenMax = len; spMax = sp; }
                sp += len > 0 ? len : 1;
            }
            if (lenMax > 0) {
                // Remove the first longest match, preserving the original scoring order.
                str[(spMax + lenMax)..remaining].CopyTo(str[spMax..]);
                remaining -= lenMax;
                double incWeight = Math.Pow(1.4, 3 + lenMax) - 3.6;
                incWeight *= 1 + 0.3 * Math.Max(0, 3 - Math.Abs(qp - spMax));
                lenSum += incWeight;
            }
            qp += lenMax > 0 ? lenMax : 1;
        }
        return lenSum / queryLength * (3 / Math.Sqrt(sourceLength + 15)) * (queryLength <= 2 ? 3 - queryLength : 1);
    }

    private static bool ContainsPart(string alias, string part) {
        if (alias.IndexOf(' ') < 0) return alias.ContainsIgnoreCase(part);
        Span<char> text = alias.Length <= 256 ? stackalloc char[alias.Length] : new char[alias.Length];
        alias.AsSpan().CopyTo(text);
        int count = RemoveSpaces(text);
        ReadOnlySpan<char> compact = text[..count];
        return compact.Contains(part.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsAll<T>(ResourceSearchEntry<T> entry, string[] parts) {
        foreach (string part in parts) {
            bool found = false;
            if (entry.Names != null) foreach (string name in entry.Names) {
                if (ContainsPart(name, part)) { found = true; break; }
            }
            if (!found && !ContainsPart(entry.Keywords, part)) return false;
        }
        return true;
    }

    internal static List<ResourceSearchMatch<T>> Search<T>(List<ResourceSearchEntry<T>> entries, string query, int maxBlurCount, double minBlurSimilarity) {
        string[] parts = query.Split(" ", true);
        string normalized = query.Lower().Replace(" ", "");
        List<ResourceSearchMatch<T>> candidates = new();
        foreach (var entry in entries) {
            double best = 0;
            if (entry.Names != null) foreach (string alias in entry.Names)
                best = Math.Max(best, Similarity(alias, normalized));
            double sum = best + Similarity(entry.Keywords, normalized) * entry.KeywordWeight;
            double score = sum / ((entry.Names != null ? 1 : 0) + entry.KeywordWeight);
            bool exact = ContainsAll(entry, parts);
            if (exact || score >= minBlurSimilarity) candidates.Add(new(entry, score, exact));
        }
        // Stable ordering preserves LF's first-in-list tie break. Exact matches
        // do not count towards the fuzzy result limit.
        List<ResourceSearchMatch<T>> results = new();
        int blurCount = 0;
        foreach (var entry in candidates.OrderByDescending(e => e.AbsoluteRight).ThenByDescending(e => e.Similarity)) {
            if (!entry.AbsoluteRight && blurCount++ == maxBlurCount) break;
            results.Add(entry);
        }
        return results;
    }
    internal static IEnumerable<string> ExtractWords(ResourceSearchMatch<WikiEntry> result, ResourcePlatforms source) {
        List<string> candidates = new();
        string english = ResourceWikiIdentity.EnglishName(result.Item);
        if (english.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'))
            candidates.Add(english.BeforeFirst(" - ").Replace("-", " ").Replace("/", " ").Replace(":", " ").Replace("(", " ").Replace(")", ""));
        else if (result.Item.Slugs.ContainsKey(source)) candidates.Add(result.Item.Slugs[source].Replace("-", " ").Replace("/", " "));
        candidates = candidates.SelectMany(c => c.Split(' ')).Select(w => w.TrimStart('{', '[', '(').TrimEnd('}', ']', ')').Lower()).Where(w => {
            if (w.Length <= 1) return false;
            if (new[] { "the", "of", "mod", "and", "forge", "fabric", "for", "quilt", "neoforge" }.Contains(w)) return false;
            if (Conversion.Val(w) > 0) return false;
            if (!w.IsAsciiOnly()) return false;
            return true;
        }).Distinct().ToList();
        Func<string, bool> canForm = null!;
        canForm = s => candidates.Contains(s) || candidates.Any(c => s.StartsWith(c) && canForm(s.Substring(c.Length)));
        candidates = candidates.Where(w => !candidates.Any(c => c.Length < w.Length && w.StartsWith(c) && canForm(w.Substring(c.Length)))).ToList();
        return candidates;
    }
    internal static List<ResourceSearchEntry<WikiEntry>> WikiEntries(IEnumerable<WikiEntry> entries, ResourcePlatforms source, Func<string, string> simplify) {
        List<ResourceSearchEntry<WikiEntry>> result = new(entries is ICollection<WikiEntry> sourceRows ? sourceRows.Count : 0);
        foreach (WikiEntry entry in entries) {
            string slug = entry.Slugs.GetOrDefault(source) ?? "";
            string english = ResourceWikiIdentity.EnglishName(entry);
            if (string.IsNullOrWhiteSpace(slug) && string.IsNullOrWhiteSpace(english)) continue;
            if (entry.ChineseName == null) result.Add(new(entry, null, slug, 0.5));
            else {
                var names = simplify(entry.ChineseName.BeforeFirst(" (")).Split('/', true);
                result.Add(new(entry, names, simplify(english) + " " + slug, 0.5));
            }
        }
        result.TrimExcess();
        return result;
    }
}
