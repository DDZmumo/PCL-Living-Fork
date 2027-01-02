// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.TestFixtures;
using Xunit;
using Xunit.Abstractions;

namespace PCLLF.Modern.Tests;

public sealed class ResourceDiskTests(ITestOutputHelper output)
{
    private sealed class Reports : IProgress<Transfer>
    {
        public readonly List<Transfer> Values = [];
        public void Report(Transfer item) => Values.Add(item);
    }

    [Fact]
    public async Task SameDiskSampleAsWpf()
    {
        var root = Directory.CreateTempSubdirectory("lf-resource-disk-");
        try
        {
            await ResourceDiskSample.RunAsync(root.FullName, async sample =>
            {
                var game = new Instance(root.FullName, sample.Id, ResourceDiskSample.Version, null) { Isolated = true };
                var library = new AssetLibrary(game, AssetKind.ResourcePack);
                var updates = await library.CheckUpdates(library.List(default), new Reports(), default,
                    (route, _, _) => Task.FromResult(sample.Match(route.EndsWith("/update_individual", StringComparison.Ordinal), true)),
                    (_, _) => Task.FromResult<JToken>(ResourceDiskSample.Projects()));
                sample.CheckChoices(updates.Select(u => u.Entry.Name));
                var selected = updates.OrderBy(u => u.Entry.Name, StringComparer.Ordinal).Take(sample.Single ? 1 : 2).ToArray();
                var reports = new Reports();
                var trash = new TestResourceTrash(root.FullName);
                try
                {
                    await library.ApplyUpdates(selected, reports, sample.Token,
                        (fetch, _) => { sample.Download(fetch.Target); return Task.CompletedTask; }, trash.Move);
                    Assert.Single(trash.Moves);
                    Assert.Equal(reports.Values[^1].Total, reports.Values[^1].Done);
                }
                finally
                {
                    if (!sample.Success)
                    {
                        Assert.Empty(trash.Moves);
                        Assert.DoesNotContain(reports.Values, r => r.Done == r.Total);
                    }
                }
            }, output.WriteLine);
        }
        finally { root.Delete(true); }
    }
}
