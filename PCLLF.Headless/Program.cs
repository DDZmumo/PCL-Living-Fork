// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using PCLCS.Applications;
using PCLLF.Headless;

if (Commands.Help(args)) return 0;
Console.SetOut(TextWriter.Null); // stdout belongs to one completed result.
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += Cancel;
try {
    var command = Command.Parse(args);
    var result = await Commands.Run(new LauncherSession(), command, cancellation.Token);
    if (result is LaunchSummary { ExitCode: int code } && code != 0) {
        Console.Error.WriteLine(JsonSerializer.Serialize(new { error = "game_exit", exitCode = code }));
        return 1;
    }
    if (result is LaunchSummary { Started: true, Ready: false } game) {
        Console.Error.WriteLine(JsonSerializer.Serialize(new { error = "game_not_ready", exitCode = game.ExitCode }));
        return 1;
    }
    string json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
    using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
    output.WriteLine(json);
    return 0;
} catch (OperationCanceledException) {
    return Fail("canceled", 130);
} catch (CommandFailure error) {
    return Fail(error.Code, error.Status);
} catch (InstallDecisionRequiredException error) {
    Console.Error.WriteLine(JsonSerializer.Serialize(new { error = "decision_required", plan = error.Plan }, JsonSerializerOptions.Web));
    return 4;
} catch (DependencyInputRequiredException) {
    return Fail("decision_required", 4);
} catch (PlatformNotSupportedException) {
    return Fail("unsupported_platform", 5);
} catch (Exception) {
    // Never serialize arbitrary exception text, command lines or secrets.
    return Fail(Commands.Known(args.FirstOrDefault()) ? args[0] + "_failed" : "invalid_arguments", 1);
} finally {
    Console.CancelKeyPress -= Cancel;
}

void Cancel(object? sender, ConsoleCancelEventArgs e) {
    e.Cancel = true;
    cancellation.Cancel();
}

static int Fail(string error, int exitCode) {
    Console.Error.WriteLine(JsonSerializer.Serialize(new { error }));
    return exitCode;
}
