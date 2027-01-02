// SPDX-License-Identifier: MPL-2.0
using System.Text;
using MeloongCore;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record ExportConfiguration(ExportOptions Options, bool Zip, string[] Selection);

public sealed partial class ExportCatalog
{
    // Same three sections as ModpackExportPageController.Config. Do not honor PackPath,
    // ExtraFiles or any source outside the inspected catalog. Only our typed policy round trips.
    private const string SectionBreak = "==============================================================";

    private string ItemPattern(ExportItem item) =>
        StringUtils.LikePatternEscape(item.Key) + (sources[item.Key][0].Relative == item.Key ? "" : "/");

    public void SaveConfiguration(string path, ExportConfiguration configuration, CancellationToken ct)
    {
        PackGuard.ThrowIfLocked(PackFeature.Export);
        var options = configuration.Options;
        string? policy = PolicyText(options);
        ValidateIdentity(options);
        var selected = configuration.Selection.ToHashSet(StringComparer.Ordinal);
        var lines = new List<string>
        {
            "Name:" + options.Name, "Version:" + options.Version, "IncludeJava:False", "IncludeLauncher:False",
            "IncludeLauncherCustom:False", "LivingModpackMode:False", "VersionIsolation:True",
            "DontCheckHostedAssets:" + !options.Hosted, "ModrinthUploadMode:" + options.Hosted,
            "DesktopDelivery:" + options.Delivery, "DesktopPolicy:" + policy,
            "DesktopZip:" + (configuration.Zip || options.Delivery != ExportDelivery.Content), "DesktopFast:" + options.Fast, SectionBreak
        };
        foreach (var item in Items)
        {
            ct.ThrowIfCancellationRequested();
            if (selected.Remove(item.Key)) lines.Add(ItemPattern(item));
        }
        if (selected.Count != 0) throw new IOException("文件列表已变化，请重新选择。");
        lines.Add(SectionBreak);
        var bytes = Encoding.UTF8.GetBytes(string.Join("\r\n", lines));
        if (bytes.Length > 4 << 20) throw new IOException("配置过大。");
        ct.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    public ExportConfiguration ReadConfiguration(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sections = new UTF8Encoding(false, true).GetString(ReadBounded(path, 4 << 20)).TrimStart('\ufeff')
            .ReplaceLineEndings("\n").Split(SectionBreak, 3, StringSplitOptions.None);
        if (sections.Length < 2) throw new IOException("导出配置缺少文件列表。");
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in sections[0].Split('\n'))
        {
            int split = line.IndexOf(':');
            if (split > 0 && !line.StartsWith('#')) fields[line[..split].Trim()] = line[(split + 1)..].Trim();
        }
        bool Flag(string key) => fields.TryGetValue(key, out var value) && bool.Parse(value);
        var options = new ExportOptions(fields.GetValueOrDefault("Name", game.Id),
            fields.GetValueOrDefault("Version", "1.0.0"), Hosted: !Flag("DontCheckHostedAssets") && Flag("ModrinthUploadMode"),
            Fast: Flag("DesktopFast"));
        if (fields.TryGetValue("DesktopDelivery", out var mode))
        {
            if (!Enum.TryParse<ExportDelivery>(mode, out var delivery) || delivery.ToString() != mode || !Enum.IsDefined(delivery))
                throw new InvalidDataException("导出方式无效。");
            options = options with { Delivery = delivery, Policy = fields.GetValueOrDefault("DesktopPolicy") };
            options = options with { Policy = PolicyText(options) };
        }
        ValidateIdentity(options);
        var rules = StandardizeRules(sections[1].Split('\n')).ToArray();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        // Fast path for a saved exact selection, including VB Like escaped brackets.
        var keys = Items.ToDictionary(item => ItemPattern(item).Replace('/', '\\') +
            (sources[item.Key][0].Relative == item.Key ? "" : "*"), item => item.Key, StringComparer.Ordinal);
        if (rules.All(keys.ContainsKey))
        {
            foreach (string rule in rules) selected.Add(keys[rule]);
        }
        else
        {
            if (rules.Any(rule => rule.Length > 1024) || (long)rules.Length * sources.Values.Sum(v => v.Count) > 10_000_000)
                throw new IOException("自定义文件匹配规则过多。");
            bool Included(Source file)
            {
                ct.ThrowIfCancellationRequested();
                var relative = file.Relative.Replace('/', '\\');
                bool keep = false;
                foreach (var rule in rules)
                    if (LikeRule(relative, rule.TrimStart('!'))) keep = !rule.StartsWith('!');
                return keep;
            }
            // A partial folder rule must never expand to include excluded children.
            foreach (var item in Items)
                if (sources[item.Key].All(Included)) selected.Add(item.Key);
        }
        return new(options, Flag("DesktopZip"), selected.ToArray());
    }
}
