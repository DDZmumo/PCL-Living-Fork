// SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using PCL;
using PCLCS;
using PCLLF.Desktop.TestFixtures;

namespace PCLLF.Native.Facade.Tests;

internal static class ResourceDiskChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        using var scope = new MapInstallResourceScope(environment, "resource-disk");
        ResourceDiskSample.RunAsync(scope.Root, sample =>
        {
            var kind = Native.Enum("PCL.InstanceResourceKind", "ResourcePacks");
            var folder = sample.Folder;
            var entries = Native.Static("PCL.InstanceResourceStore", "Scan", folder, folder, kind, CancellationToken.None);
            JToken Request(string url, HttpMethod method, string body) => url switch
            {
                "https://api.modrinth.com/v2/version_files" => sample.Match(false, false),
                "https://api.modrinth.com/v2/version_files/update_individual" => sample.Match(true, false),
                "https://api.curseforge.com/v1/fingerprints/432" => new JObject
                    { ["data"] = new JObject { ["exactMatches"] = new JArray() } },
                _ when url.StartsWith("https://api.modrinth.com/v2/projects?", StringComparison.Ordinal) =>
                    ResourceDiskSample.Projects(),
                _ => throw new InvalidOperationException("Unexpected resource request.")
            };
            var result = (IList)Native.Static("PCL.InstanceResourceUpdates", "Check", folder, entries, kind,
                ResourceDiskSample.Version, CancellationToken.None, (Func<string, HttpMethod, string, JToken>)Request,
                (Func<string, uint>)(_ => 7))!;
            string Name(object item) => ((InstanceResourceEntryData)Native.Get(item, "Entry")!).Name!;
            var updates = result.Cast<object>().Where(item =>
                (bool)Native.Property(item.GetType(), "HasUpdate").GetValue(item)!).OrderBy(Name, StringComparer.Ordinal).ToArray();
            sample.CheckChoices(updates.Select(Name));
            var selected = (IList)Activator.CreateInstance(result.GetType())!;
            foreach (var update in updates.Take(sample.Single ? 1 : 2)) selected.Add(update);
            Action<List<ModNet.NetFile>, CancellationToken> transfer = (files, _) =>
            {
                foreach (var file in files) sample.Download(file.LocalPath);
            };
            Native.Static("PCL.InstanceResourceUpdates", "Install", folder, selected, kind,
                ResourceDiskSample.Version, sample.Token, transfer);
            return Task.CompletedTask;
        }, Console.WriteLine).GetAwaiter().GetResult();
        environment.AssertNoForbiddenIo();
    }
}
