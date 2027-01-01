// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Text;
using System.Text.Json;
using PCLCS.Applications;
using PCLLF.Headless;

if (args is ["scan", "--help"]) {
    PrintScanHelp();
    return 0;
}

if (args.Length > 0 && args[0] == "scan")
    return RunScan(args);

if (args.Length == 0) {
    PrintCliHelp();
    return 0;
}

var parse = CliArgumentParser.Parse(args);
if (!parse.Success) {
    bool jsonError = args.Any(argument => argument.Equals("-json", StringComparison.OrdinalIgnoreCase) ||
        argument.Equals("--json", StringComparison.OrdinalIgnoreCase));
    return CliError("invalid_arguments", parse.Error!, 1, jsonError);
}

CliCommandLine command = parse.Command!;
if (command.Help) {
    PrintCliHelp(command.Domain);
    return 0;
}
if (command.Version) {
    Console.WriteLine(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
        ?? "unknown");
    return 0;
}
if (command.Domain == "zy")
    return CliError("resource_search_unavailable", "Resource-center search and downloads are not available in the headless CLI yet.", 1, command.Json);
if (command.Action != "list")
    return CliError("unsupported_action", "The requested action is not supported.", 1, command.Json);

string root = Path.GetFullPath(command.Workdir ?? Environment.CurrentDirectory);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += Cancel;
try {
    // Reserve stdout for the completed result, even if a dependency logs to Console.
    Console.SetOut(TextWriter.Null);
    var snapshot = InstanceCatalogService.Scan(root, cancellation.Token);
    var filtered = snapshot.Instances.AsEnumerable();
    if (!string.IsNullOrWhiteSpace(command.Name))
        filtered = filtered.Where(item => item.Name.Contains(command.Name, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(command.GameVersion))
        filtered = filtered.Where(item => string.Equals(item.MinecraftVersion, command.GameVersion, StringComparison.OrdinalIgnoreCase));
    var items = filtered.ToArray();
    int offset = (int)Math.Min(int.MaxValue, ((long)command.Page - 1) * command.Limit);
    var pageItems = items.Skip(offset).Take(command.Limit)
        .Select(item => new CliInstanceRow(
            item.Id, item.Name, item.MinecraftVersion, item.State, item.Starred, item.Managed, item.ManagedId, item.Id
        )).ToArray();

    cancellation.Token.ThrowIfCancellationRequested();
    if (command.Json) {
        WriteStdout(JsonSerializer.Serialize(new {
            success = true,
            code = 0,
            action = "list_instances",
            data = new {
                total = items.Length,
                page = command.Page,
                page_size = command.Limit,
                items = pageItems.Select(item => new {
                    id = item.Id,
                    name = item.Name,
                    game_version = item.GameVersion,
                    state = item.State,
                    starred = item.Starred,
                    managed = item.Managed,
                    managed_id = item.ManagedId,
                    path = item.Path
                })
            }
        }, JsonSerializerOptions.Web));
    } else {
        WriteStdout(FormatInstanceTable(pageItems));
    }
    return 0;
} catch (OperationCanceledException) {
    return CliError("canceled", "The operation was canceled.", 130, command.Json);
} catch (DirectoryNotFoundException) {
    return CliError("minecraft_folder_not_found", $"Minecraft folder does not exist: {root}", 5, command.Json);
} catch (UnauthorizedAccessException error) {
    return CliError("file_or_permission_error", error.Message, 5, command.Json);
} catch (IOException error) {
    return CliError("file_or_permission_error", error.Message, 5, command.Json);
} catch (Exception error) {
    return CliError("scan_failed", error.Message, 11, command.Json);
} finally {
    Console.CancelKeyPress -= Cancel;
}

void Cancel(object? sender, ConsoleCancelEventArgs e) {
    e.Cancel = true;
    cancellation.Cancel();
}

static int RunScan(string[] scanArgs) {
    if (scanArgs is not ["scan", "--root", var root] || string.IsNullOrWhiteSpace(root) ||
        root.StartsWith("--", StringComparison.Ordinal))
        return Fail("invalid_arguments", 2);

    Console.SetOut(TextWriter.Null);
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += CancelScan;
    try {
        var snapshot = InstanceCatalogService.Scan(root, cancellation.Token);
        string json = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
        cancellation.Token.ThrowIfCancellationRequested();
        WriteStdout(json);
        return 0;
    } catch (OperationCanceledException) {
        return Fail("canceled", 130);
    } catch (Exception) {
        return Fail("scan_failed", 1);
    } finally {
        Console.CancelKeyPress -= CancelScan;
    }

    void CancelScan(object? sender, ConsoleCancelEventArgs e) {
        e.Cancel = true;
        cancellation.Cancel();
    }
}

static int Fail(string error, int exitCode) {
    Console.Error.WriteLine(JsonSerializer.Serialize(new { error }));
    return exitCode;
}

static int CliError(string type, string message, int exitCode, bool json) {
    if (json)
        WriteStdout(JsonSerializer.Serialize(new { success = false, code = exitCode, error = new { type, message } }, JsonSerializerOptions.Web));
    else
        Console.Error.WriteLine($"Error [{type}]: {message}");
    return exitCode;
}

static void WriteStdout(string text) {
    using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
    output.WriteLine(text);
}

static string FormatInstanceTable(IReadOnlyList<CliInstanceRow> items) {
    if (items.Count == 0) return "No matching instances.";
    using var writer = new StringWriter();
    writer.WriteLine("Name\tGame version\tState\tManaged\tPath");
    foreach (CliInstanceRow item in items)
        writer.WriteLine($"{item.Name}\t{item.GameVersion ?? "-"}\t{item.State}\t{item.Managed}\t{item.Path}");
    return writer.ToString().TrimEnd();
}

static void PrintCliHelp(string? domain = null) {
    if (domain == "game") {
        Console.WriteLine("PCLLF -game -list [-name <keyword>] [-game-version <version>] [-page <n>] [-limit <n>] [-workdir <minecraft-folder>] [-json]");
        Console.WriteLine("Read-only local instance listing. -workdir defaults to the current directory.");
        return;
    }
    Console.WriteLine("PCLLF [global options] <domain> <action> [filters]");
    Console.WriteLine("  -game -list       List local Minecraft instances");
    Console.WriteLine("  -zy -list         Resource center (not available yet)");
    Console.WriteLine("  -name <keyword>   Filter instance names");
    Console.WriteLine("  -game-version <v> Filter by exact Minecraft version (-b is an alias)");
    Console.WriteLine("  -page <n>         Page number, starting at 1");
    Console.WriteLine("  -limit <n>        Results per page (1-1000; default 20)");
    Console.WriteLine("  -workdir <path>   Minecraft folder (default: current directory)");
    Console.WriteLine("  -json             Write a structured JSON result");
    Console.WriteLine("  -quiet            Suppress non-result messages");
    Console.WriteLine("  -help, -h         Show help");
    Console.WriteLine("  -version, -v      Show CLI version");
    Console.WriteLine("Legacy read-only query: PCLLF.Headless scan --root <minecraft-folder>");
}

static void PrintScanHelp() {
    Console.WriteLine("PCLLF.Headless scan --root <minecraft-folder>");
    Console.WriteLine("Read the instance catalog as JSON. Press Ctrl+C to cancel.");
}
