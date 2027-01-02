// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Headless;

internal static partial class Commands {
    private static async Task<LaunchSummary> Game(LauncherSession session, Command command, CancellationToken token) {
        command.Strict("workspace", "instance", "java", "offline", "memory", "width", "height", "world", "server", "decision");
        int Number(string key, int fallback) => command.Get(key) switch {
            null => fallback,
            var value when int.TryParse(value, out int number) && number > 0 => number,
            _ => throw new CommandFailure("invalid_arguments", 2)
        };
        var decision = command.Get("decision") switch {
            "continue" => DependencyAction.Continue,
            "cancel" => DependencyAction.Cancel,
            null => DependencyAction.NeedsInput,
            _ => throw new CommandFailure("invalid_arguments", 2)
        };
        string instance = command.Require("instance");
        var workspace = LauncherWorkspace.Open(command.Require("workspace"));
        string name = command.Get("offline")?.Trim() ?? throw new CommandFailure("authorization_required", 3);
        var options = new InstalledGameOptions(instance, name,
            command.Get("java") is { } java ? Path.GetFullPath(java) : null,
            Number("memory", 2048), Number("width", 854), Number("height", 480),
            command.Get("server"), command.Get("world"), decision) {
            UseInstanceMemory = command.Get("memory") == null,
            UseInstanceWindow = command.Get("width") == null && command.Get("height") == null
        };
        try {
            return await session.GamesIn(workspace).LaunchAsync(options, command.Name == "plan", token);
        } catch (ManagedGameDecisionRequiredException error) {
            throw new CommandFailure(error.Required switch {
                ManagedGameDecision.Commands => "mmc_command_confirmation_required",
                ManagedGameDecision.Java => "mmc_java_selection_required",
                ManagedGameDecision.Variant => "mmc_variant_adoption_required",
                _ => "decision_required"
            }, 4);
        }
    }
}
