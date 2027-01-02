// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Headless;

internal static partial class Commands {
    private static async Task<object> Install(LauncherSession session, Command command, CancellationToken token) {
        command.Strict("workspace", "instance", "archive", "sha256", "url", "decision", "confirmation");
        string name = command.Require("instance");
        string? digest = command.Get("sha256");
        string? path = command.Get("archive");
        string? address = command.Get("url");
        string? decision = command.Get("decision");
        string? confirmation = command.Get("confirmation");
        if ((confirmation != null && decision != "replace") || (path != null) == (address != null) || decision is not (null or "replace") ||
            command.Name == "install-plan" && (address != null || decision != null))
            throw new CommandFailure("invalid_arguments", 2);
        var workspace = LauncherWorkspace.Open(command.Require("workspace"));
        _ = workspace.Resolve("versions", name);
        var installer = new InstanceInstaller(session, workspace);
        if (address != null) {
            if (digest == null || !Uri.TryCreate(address, UriKind.Absolute, out var url))
                throw new CommandFailure("invalid_arguments", 2);
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            path = await installer.DownloadAsync(client, url, digest, digest + ".zip", token);
        }
        var plan = installer.Prepare(name, path!, digest, token);
        if (command.Name == "install-plan") return plan;
        if (decision == "replace" && confirmation == null) throw new InstallDecisionRequiredException(plan);
        return installer.Apply(plan, confirmation, token);
    }
}
