// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Native.Facade.Tests;

internal static class AdvancedFeatureChecks
{
    internal static void TemplatesAndModels(FixtureEnvironment environment)
    {
        PCL.InstanceTemplate created = PCL.TemplateInstanceService.Create(new PCL.InstanceTemplate
        {
            Name = "1.20.1 Fabric 测试模板", GameVersion = "1.20.1", Loader = "Fabric", DefaultMemoryMb = 8192,
            DefaultJvmArguments = "-XX:+UseG1GC", Description = "fixture",
            Mods = { new PCL.TemplateModRequirement { Name = "Sodium", ProjectId = "sodium" }, new PCL.TemplateModRequirement { Name = "Iris", ProjectId = "iris" } }
        });
        Native.Check(PCL.TemplateInstanceService.List().Count == 1 && created.Mods.Count == 2 && created.DefaultMemoryMb == 8192,
            "A custom template was not persisted with its loader, memory and preinstalled mods.");
        Native.Check(!PCL.TemplateInstanceService.List().Single().Mods[0].ProjectId.Equals("", StringComparison.Ordinal),
            "Template mod project identity was lost during the JSON round trip.");
        PCL.InstanceTemplate copy = PCL.TemplateInstanceService.Duplicate(created.Id);
        Native.Check(copy.Id != created.Id && copy.Name != created.Name && PCL.TemplateInstanceService.List().Count == 2,
            "Template duplication reused the source identity or overwrote the source.");
        copy.Name = "已编辑的测试模板"; copy.DefaultMemoryMb = 4096; copy.Mods.RemoveAt(1);
        PCL.TemplateInstanceService.Update(copy);
        PCL.InstanceTemplate? reloaded = PCL.TemplateInstanceService.Find(copy.Id);
        Native.Check(reloaded is { Name: "已编辑的测试模板", DefaultMemoryMb: 4096 } && reloaded.Mods.Count == 1 &&
            PCL.TemplateInstanceService.Find(created.Id)?.Mods.Count == 2,
            "Editing or removing a copied template's mods changed the original template.");
        PCL.TemplateInstanceService.Delete(created.Id); PCL.TemplateInstanceService.Delete(copy.Id);
        Native.Check(PCL.TemplateInstanceService.List().Count == 0, "Deleted templates remained in the local library.");

        var preset = new PCL.LaunchPreset { Name = "source", MemoryMb = 8192, JvmArguments = "-X" };
        preset.LaunchOptions["VersionArgumentTitle"] = "A"; preset.ModStates["sodium.jar"] = true;
        PCL.LaunchPreset cloned = preset.Clone();
        cloned.LaunchOptions["VersionArgumentTitle"] = "B"; cloned.ModStates["sodium.jar"] = false;
        Native.Check(preset.LaunchOptions["VersionArgumentTitle"] == "A" && preset.ModStates["sodium.jar"] && cloned.Id != preset.Id,
            "A copied launch preset shared mutable options or mod states with its source.");

        string cache = Path.Combine(MeloongCore.Paths.Base, "PCL", "Advanced", "ReuseCache"); Directory.CreateDirectory(cache);
        string reuseSource = Path.Combine(cache, "identical.jar"); byte[] bytes = System.Text.Encoding.UTF8.GetBytes("cryptographically-identical-local-mod-fixture");
        File.WriteAllBytes(reuseSource, bytes); string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        string reuseDestination = Path.Combine(environment.Root, "reuse-target", "copy.jar");
        PCL.Settings.Set("ToolLocalResourceReuse", true);
        Native.Check(PCL.LocalResourceReuseService.TryReuse(reuseDestination, digest, bytes.Length, out string reusedFrom, out _) &&
            File.ReadAllBytes(reuseDestination).SequenceEqual(bytes) && !reusedFrom.Equals(reuseDestination, StringComparison.OrdinalIgnoreCase),
            "A hash-identical local resource was not reused into the destination.");
        string wrong = Path.Combine(environment.Root, "reuse-target", "wrong.jar");
        Native.Check(!PCL.LocalResourceReuseService.TryReuse(wrong, new string('0', 64), bytes.Length, out _, out _) && !File.Exists(wrong),
            "Local reuse copied a file whose content hash did not match the provider hash.");
        PCL.Settings.Set("ToolLocalResourceReuse", false);
        string disabled = Path.Combine(environment.Root, "reuse-target", "disabled.jar");
        Native.Check(!PCL.LocalResourceReuseService.TryReuse(disabled, digest, bytes.Length, out _, out _) && !File.Exists(disabled),
            "The local resource reuse switch did not disable reuse.");

        // Construct the real code-built pages so missing visual resources or constructor exceptions are caught even
        // though the full workbench window test does not navigate every new More item.
        var presetsPage = new PCL.GlassLaunchPresetsPage(); presetsPage.Open();
        var templatesPage = new PCL.GlassTemplatesPage(); templatesPage.Open();
        var ipv6Page = new PCL.GlassIpv6NetworkPage(); ipv6Page.Open();
        Native.Check(presetsPage.Scroll is not null && templatesPage.Scroll is not null && ipv6Page.Scroll is not null,
            "A new Beta page failed to construct with the shared PCL visual resources.");
        environment.AssertNoForbiddenIo();
    }
}
