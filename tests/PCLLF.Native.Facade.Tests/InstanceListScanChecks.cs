// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Collections;
using System.Diagnostics;
using System.Text.Json;
using PCL;

namespace PCLLF.Native.Facade.Tests;

internal static class InstanceListScanChecks {
    internal static void Run(FixtureEnvironment environment) {
        string root = Path.Combine(environment.Data, "instance-list/minecraft");
        Directory.CreateDirectory(Path.Combine(root, "versions"));
        string[] names = Enumerable.Range(1, 13).Select(index => "fixture-" + index).ToArray();
        foreach (string name in names) {
            string directory = Path.Combine(root, "versions", name); Directory.CreateDirectory(Path.Combine(directory, "PCL"));
            File.WriteAllText(Path.Combine(directory, name + ".json"), "{\"id\":\"" + name + "\",\"mainClass\":\"fixture.Main\",\"type\":\"release\",\"libraries\":[],\"arguments\":{\"game\":[],\"jvm\":[]}}");
            File.WriteAllText(Path.Combine(directory, "PCL/Setup.ini"), "State:1\nInfo:fixture\nLogo:pack://application:,,,/images/Blocks/Grass.png\nVersionVanillaName:1.20.1\nReleaseTime:2026-01-01 00:00\nVersionArgumentIndieV2:True\n");
        }
        File.WriteAllText(Path.Combine(root, "PCL.ini"), "CardCount:1\nCardKey1:3\nCardValue1:" + string.Join(':', names) + ":\n");
        var times = new List<double>();
        var groups = new List<double>();
        var render = new List<double>();
        bool measure = Environment.GetEnvironmentVariable("PCLLF_SELECTION_BENCH") == "1";
        using var page = measure ? new GlassInstanceSelectionPage(FileTaskShell.Install()) : null;
        page?.Open(false);
        for (int pass = 0; pass < 3; pass++) {
            var elapsed = Stopwatch.StartNew();
            var cards = (IDictionary)Native.Static("PCL.ModMinecraft", "InitMcInstanceListWithCache", root + Path.DirectorySeparatorChar)!;
            int count = cards.Values.Cast<IEnumerable>().Sum(items => items.Cast<object>().Count());
            Native.Check(count == 13, "Actual cached version-list scan lost ordinary versions.");
            Native.Check(cards.Values.Cast<IEnumerable>().SelectMany(items => items.Cast<ModMinecraft.McInstance>())
                .Select(instance => instance.Name).SequenceEqual(names), "Concurrent scan changed the saved display order.");
            Native.Check(cards.Values.Cast<IEnumerable>().SelectMany(items => items.Cast<ModMinecraft.McInstance>()).All(instance => !instance.UsesMmcBackend && instance.Version.VanillaName == "1.20.1"),
                "Ordinary cache scan claimed MMC ownership or changed the cached game version.");
            times.Add(elapsed.Elapsed.TotalMilliseconds);
            if (page == null) continue;
            var previous = ModMinecraft.McInstanceList;
            try {
                ModMinecraft.McInstanceList = (Dictionary<ModMinecraft.McInstanceCardType, List<ModMinecraft.McInstance>>)cards;
                elapsed.Restart();
                InstanceCloneGroups.Build(ModMinecraft.McInstanceList.Values.SelectMany(items => items).Select(item => item.PathVersion), CancellationToken.None);
                groups.Add(elapsed.Elapsed.TotalMilliseconds);
                elapsed.Restart();
                page.RenderInstances();
                page.Measure(new System.Windows.Size(920, 680));
                page.Arrange(new System.Windows.Rect(0, 0, 920, 680));
                render.Add(elapsed.Elapsed.TotalMilliseconds);
            } finally { ModMinecraft.McInstanceList = previous; }
        }
        if (measure) Console.WriteLine($"groupMs={JsonSerializer.Serialize(groups)} renderWithGroupsMs={JsonSerializer.Serialize(render)}");
        CheckFullScan(environment);
        InstanceCatalogParityChecks.Run(environment);
        environment.AssertNoForbiddenIo();
        Console.WriteLine("PASS instance-list-scan: 13 ordinary versions through actual Main cache/model/config adapters; elapsedMs=" + JsonSerializer.Serialize(times));
    }

    private static void CheckFullScan(FixtureEnvironment environment) {
        string root = Path.Combine(environment.Data, "instance-list/full");
        var setups = new List<string>();
        foreach (string name in new[] { "1.20.1", "1.20.2", "1.20.3" }) {
            var directory = Path.Combine(root, "versions", name);
            Directory.CreateDirectory(Path.Combine(directory, "PCL"));
            File.WriteAllText(Path.Combine(directory, name + ".json"),
                $$"""{"id":"{{name}}","clientVersion":"{{name}}","mainClass":"net.minecraft.client.main.Main","type":"release","releaseTime":"2023-06-12T13:25:51+00:00","libraries":[]}""");
            string setup = Path.Combine(directory, "PCL", "Setup.ini");
            File.WriteAllText(setup, "CustomInfo:keep me\r\nVersionFabric:stale\r\nVersionForge:stale\r\nUnrelated:keep\r\n" +
                $"VersionVanillaName:stale\r\nVersionVanillaName:{name}\r\nLogoCustom:True\r\nLogo:pack://application:,,,/images/Blocks/Anvil.png\r\n");
            setups.Add(setup);
        }
        for (int pass = 0; pass < 2; pass++) {
            var timer = Stopwatch.StartNew();
            var cards = (IDictionary)Native.Static("PCL.ModMinecraft", "InitMcInstanceListWithoutCache", root + Path.DirectorySeparatorChar)!;
            Console.WriteLine($"Full scan (3), pass {pass + 1}: {timer.Elapsed.TotalMilliseconds:F1} ms");
            var instances = cards.Values.Cast<IEnumerable>().SelectMany(group => group.Cast<ModMinecraft.McInstance>()).ToArray();
            Native.Check(instances.Length == 3 && instances.All(item => item.Info == "keep me" && item.Version.VanillaName == item.Name),
                "Full instance scan lost metadata.");
            foreach (string setup in setups) {
                var data = File.ReadAllText(setup);
                Native.Check(File.ReadLines(setup).Count(line => line.StartsWith("VersionVanillaName:", StringComparison.Ordinal)) == 1,
                    "A matching final cache entry masked a stale duplicate.");
                Native.Check(data.Contains("Logo:" + MinecraftLogoCompatibility.OfficialImageRoot + "Blocks/Anvil.png"),
                    "Full scan lost a custom built-in logo or failed to normalize its stored URI.");
                Native.Check(data.Contains("Unrelated:keep") && data.Contains("VersionVanillaName:1.20.") &&
                    !data.Contains("VersionFabric:") && !data.Contains("VersionForge:"), "Full scan failed to clear stale loaders or preserve custom fields.");
            }
        }
    }
}
