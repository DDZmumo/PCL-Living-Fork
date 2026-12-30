// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using PCLCS;
using PCLCS.Applications;

internal static class LauncherInformationTests
{
    internal static IEnumerable<(string Name, Action Run)> Cases()
    {
        yield return ("About and Links share a local catalog, original credits and explicit HTTPS actions", Catalog);
        yield return ("About exports the manifest and exact source bytes without touching the destination stream lifetime", SourceArchive);
    }

    private static void Catalog()
    {
        var categories = LauncherLinks.Categories;
        Require(categories.Select(group => group.Tab).SequenceEqual(["启动器", "资源", "工具", "游戏核心"]) &&
            categories.Select(group => group.Sites.Length).SequenceEqual([9, 6, 6, 6]), "The site categories changed.");
        var sites = categories.SelectMany(group => group.Sites).ToArray();
        Require(sites.Select(site => site.Url).Distinct().Count() == 27 &&
            sites.Count(site => site.Icon != null) == 23 && sites.Single(site => site.Name == "PCLSE").Url == SymbioLauncherSwitch.Repository,
            "Missing a bundled link, icon or shared project address.");

        var people = new[] { AboutContent.Author, AboutContent.Contributor, AboutContent.Maintainer }.Concat(AboutContent.Credits).ToArray();
        Require(people.Length == 13 && people.All(person => !string.IsNullOrEmpty(person.Image) &&
            !person.Image.Contains('/') && !person.Image.Contains(';')), "Credits should identify bundled artwork by filename.");
        Require(people[0].Name == "龙腾猫跃" && people[0].Action?.Address == "https://meloong.com/afd/a/LTCat" &&
            AboutContent.Credits[0].Action?.Address == "https://meloong.com/afd/a/bangbang93", "Lost sponsorship links.");
        Require(AboutContent.Licenses.Length == 14 && AboutContent.Licenses.Count(license => !license.Files.IsEmpty) == 6 &&
            AboutContent.Licenses.Single(license => license.IncludesSource).Name == "Transformer Discovery Service 1.0",
            "Lost offline notices or corresponding source export.");
        var links = people.Select(credit => credit.Action).OfType<AboutContent.Link>().Append(AboutContent.Repository)
            .Concat(AboutContent.ProjectLinks).Concat(AboutContent.LegalLinks).Concat(AboutContent.OfflineLinks)
            .Concat(AboutContent.Licenses.SelectMany(license => license.Actions)).ToArray();
        Require(links.Length == 33, "Lost an About action.");
        var requests = new List<string>();
        foreach (string url in sites.Select(site => site.Url).Concat(links.Select(link => link.Address)))
        {
            Require(LauncherLinks.TryOpen(url, requests.Add) && requests.SequenceEqual([url]), "Incorrect dispatch for " + url);
            requests.Clear();
        }
        foreach (string? url in new[] { null, "", "example.org", "//example.org", "file:///index.html", "http://example.org",
            "https://user@example.org/", "https://example.org/\nnext", "https://example.org/space here" })
            Require(!LauncherLinks.TryOpen(url, requests.Add) && requests.Count == 0, "Malformed link reached the browser.");
    }

    private static void SourceArchive()
    {
        const string prefix = "HMCLTransformerDiscoveryService/";
        var files = new Dictionary<string, byte[]> {
            ["source-manifest.json"] = """{"files":[{"path":"LICENSE"},{"path":"src/main/服务.java"}]}"""u8.ToArray(),
            ["LICENSE"] = "GPL\r\n"u8.ToArray(), ["src/main/服务.java"] = [0, 42, 255]
        };
        using var output = new MemoryStream();
        var opened = new HashSet<string>();
        TransformerSourceArchive.Write(output, name => {
            Require(name.StartsWith(prefix, StringComparison.Ordinal) && opened.Add(name), "Wrong or duplicate bundled component.");
            return new MemoryStream(files[name[prefix.Length..]]);
        });
        Require(output.CanRead && output.CanWrite, "The caller owns the destination stream.");
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
        Require(archive.Entries.Select(entry => entry.FullName).SequenceEqual(files.Keys), "Incorrect archive entries.");
        foreach (var entry in archive.Entries)
        {
            using var source = entry.Open();
            using var copy = new MemoryStream();
            source.CopyTo(copy);
            Require(copy.ToArray().SequenceEqual(files[entry.FullName]), "Source archive altered " + entry.FullName);
        }

        foreach (string badPath in new[] { "../LICENSE", "C:/LICENSE", "/root/file", "nested\\file", "source-manifest.json" })
        {
            var manifest = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { files = new[] { new { path = badPath } } }));
            try
            {
                using var rejected = new MemoryStream();
                TransformerSourceArchive.Write(rejected, name => name == prefix + "source-manifest.json"
                    ? new MemoryStream(manifest) : throw new InvalidOperationException("Invalid source path was opened."));
                throw new InvalidOperationException("Invalid source path was accepted.");
            }
            catch (InvalidDataException) { }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
