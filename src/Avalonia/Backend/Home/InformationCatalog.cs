// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public sealed record HelpTopic(string Id, string Title, string Description, string Keywords, string[] Categories,
    bool Searchable, string? Logo, string? EventType, string Data, string? Markup)
{
    public string Icon => EventType switch { null => "Grass.png", "弹出窗口" => "GrassPath.png", _ => "CommandBlock.png" };

    // Parse the bundled fragments as data. No XAML object activation or arbitrary event handlers.
    public XElement Document()
    {
        if (Markup == null) throw new InvalidDataException("帮助内容为空。");
        using var input = new StringReader("<Help xmlns:local='local' xmlns:x='x'>" + Markup + "</Help>");
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = LauncherContentDownload.MarkupBytes + 100 });
        return XElement.Load(reader);
    }
}

public sealed class InformationCatalog
{
    private static Stream Resource(string name) => typeof(InformationCatalog).Assembly.GetManifestResourceStream("PCLLF." + name)
        ?? throw new FileNotFoundException("无法读取内置资源。" + name);

    private static Stream License(string name) => Resource("Licenses." + name.Replace('/', '.'));

    public static string LicenseText(string name)
    {
        using var reader = new StreamReader(License(name));
        return reader.ReadToEnd();
    }

    public static void SaveSource(Stream output) => TransformerSourceArchive.Write(output, License);

    public IReadOnlyList<HelpTopic> Entries { get; }
    public IReadOnlyList<string> Categories { get; }

    private InformationCatalog(List<HelpTopic> entries)
    {
        Entries = entries.AsReadOnly();
        Categories = entries.SelectMany(item => item.Categories).Distinct().OrderBy(name => name != "指南").ToArray();
    }

    public static InformationCatalog Load(CancellationToken token)
    {
        using var zip = new ZipArchive(Resource("Help.zip"), ZipArchiveMode.Read);
        var entries = new List<HelpTopic>();
        foreach (var part in zip.Entries.Where(x => x.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            var meta = JObject.Parse(Read(part, LauncherContentDownload.HelpMetadataBytes));
            if (meta.Value<bool?>("ShowInSnapshot") == false) continue;
            string? action = meta.Value<bool>("IsEvent") ? (string?)meta["EventType"] : null;
            var markup = action != null ? null : Read(zip.GetEntry(Path.ChangeExtension(part.FullName, ".xaml"))
                ?? throw new InvalidDataException("帮助内容缺失。" + part.FullName), LauncherContentDownload.MarkupBytes);
            entries.Add(new(part.FullName, (string?)meta["Title"] ?? throw new InvalidDataException("未找到 Title 项"),
                (string?)meta["Description"] ?? "", (string?)meta["Keywords"] ?? "",
                meta["Types"]?.ToObject<string[]>() ?? [], meta.Value<bool?>("ShowInSearch") != false,
                (string?)meta["Logo"], action, (string?)meta["EventData"] ?? "", markup));
        }
        return new(entries);

        static string Read(ZipArchiveEntry item, int limit)
        {
            if (item.Length > limit) throw new InvalidDataException("帮助文件过大。");
            using var reader = new StreamReader(item.Open());
            return reader.ReadToEnd();
        }
    }

    public HelpTopic? Resolve(string reference)
    {
        var name = reference.Replace('\\', '/').TrimStart('/');
        return Entries.FirstOrDefault(x => x.Id.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? Entries.FirstOrDefault(x => x.Title == reference);
    }

    // The same sources, weights, match threshold and result limit as LauncherHelpCatalog.
    public IReadOnlyList<HelpTopic> Find(string query)
    {
        var entries = Entries.Where(x => x.Searchable).Select(item => new Match(item)).ToList();
        return LegacyBaseSearch.Search<Match, Source>(entries, query.Trim(), 5, .08).Select(x => x.Item).ToArray();
    }

    private sealed class Match(HelpTopic item) : ILegacyBaseSearchEntry<Source>
    {
        public HelpTopic Item { get; } = item;
        public List<Source> Sources { get; set; } = [new(item.Title, 1), new(item.Description, .5), new(item.Keywords, 1.5)];
        public bool AbsoluteRight { get; set; }
        public double Similarity { get; set; }
    }

    private sealed class Source(string text, double weight) : ILegacyBaseSearchSource
    {
        public string[] Aliases { get; } = [text];
        public double Weight { get; } = weight;
    }
}
