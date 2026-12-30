// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using PCLCS.Applications;

if (args is ["--help"] or ["scan", "--help"]) {
    Console.WriteLine("PCLLF.Headless scan --root <minecraft-folder>");
    Console.WriteLine("Read the instance catalog as JSON. Press Ctrl+C to cancel.");
    return 0;
}

if (args is not ["scan", "--root", var root] || string.IsNullOrWhiteSpace(root) ||
    root.StartsWith("--", StringComparison.Ordinal))
    return Fail("invalid_arguments", 2);

// Reserve stdout for the completed result, even if a dependency logs to Console.
Console.SetOut(TextWriter.Null);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += Cancel;
try {
    var snapshot = InstanceCatalogService.Scan(root, cancellation.Token);
    string json = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
    cancellation.Token.ThrowIfCancellationRequested();
    using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
    output.WriteLine(json);
    return 0;
} catch (OperationCanceledException) {
    return Fail("canceled", 130);
} catch (Exception) {
    return Fail("scan_failed", 1);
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
