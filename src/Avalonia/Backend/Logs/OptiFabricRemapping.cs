// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

// Diagnostic only. Never change resolution, dependency decisions, readiness or game lifetime.
public sealed class OptiFabricRemapping
{
    public const string Advice = "此组合首次启动时可能停在 OptiFabric 重映射。可另建实例对照 Fabric Loader 0.16.10，先检查其他模组的版本要求，保留原实例。";

    private const string FileName = "OptiFine_1.20.1_HD_U_I6.jar";
    private static bool Observed(string? game, string? loader, string? file) =>
        game == "1.20.1" && loader is "0.18.4" or "0.20.1" && file == FileName;

    public static bool Matches(string game, string? loader, string? file, string? api, string? bridge) =>
        Observed(game, loader, file) && api is "0.92.13" or "0.92.13+1.20.1" && bridge == "1.14.3";

    internal static OptiFabricRemapping? For(Instance? game) =>
        game is { LoaderKey: "fabric" } && Observed(game.Version, game.LoaderVersion, game.OptiFineFile)
            ? new OptiFabricRemapping() : null;

    private OptiFabricRemapping() { }

    private bool api, bridge, finished;
    internal bool Waiting { get; private set; }

    // Observe complete, redacted lines under the log buffer lock. The two mod versions are
    // emitted by Fabric, even when users rename the jars. A cache hit skips remapping entirely.
    internal void Observe(string line)
    {
        if (finished) return;
        if (line.Contains("Backend library: LWJGL", StringComparison.Ordinal) ||
            line.Contains("Reloading ResourceManager", StringComparison.Ordinal) ||
            line is "Found existing patched optifine jar, using that" ||
            line.StartsWith("Found ", StringComparison.Ordinal) && line.EndsWith(" patched classes", StringComparison.Ordinal))
        {
            Waiting = false;
            finished = true;
        }
        else if (line == "- fabric-api 0.92.13+1.20.1") api = true;
        else if (line == "- optifabric 1.14.3") bridge = true;
        else if (api && bridge && line == "Remapping optifine from official to intermediary") Waiting = true;
    }
}
