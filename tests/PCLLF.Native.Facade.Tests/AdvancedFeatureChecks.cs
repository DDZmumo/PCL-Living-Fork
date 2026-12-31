// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Native.Facade.Tests;

internal static class AdvancedFeatureChecks
{
    internal static void TemplatesAndModels(FixtureEnvironment environment)
    {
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
        Native.Check(PCL.LocalResourceReuseService.CurrentReuseList.Any(item => item.Destination.Equals(reuseDestination, StringComparison.OrdinalIgnoreCase) && item.Hash == digest),
            "A successful reuse was not recorded in the user-visible reuse manifest.");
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
        Native.Check(presetsPage.Scroll is not null && templatesPage.Scroll is not null,
            "A new Beta page failed to construct with the shared PCL visual resources.");
        environment.AssertNoForbiddenIo();
    }
}
