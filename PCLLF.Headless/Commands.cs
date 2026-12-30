// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

namespace PCLLF.Headless;

internal sealed class CommandFailure(string code, int status = 1) : Exception {
    internal string Code => code;
    internal int Status => status;
}

internal sealed class Command(string name, Dictionary<string, string> options) {
    public string Name => name;
    private static CommandFailure Invalid() => new("invalid_arguments", 2);
    public string? Get(string key) => options.GetValueOrDefault(key);
    public string Require(string key) => Get(key) ?? throw Invalid();
    public void Strict(params string[] allowed) {
        if (options.Keys.Except(allowed, StringComparer.Ordinal).Any()) throw Invalid();
    }

    public static Command Parse(string[] args) {
        if (args.Length % 2 != 1 || !Commands.Known(args[0])) throw Invalid();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2) {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i + 1]) ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(args[i][2..], args[i + 1])) throw Invalid();
        }
        return new(args[0], values);
    }
}

internal static partial class Commands {
    private static readonly string[] usage = [
        "scan --root <minecraft-folder>",
        "init --workspace <empty-folder>",
        "mmc-inspect --workspace <folder> --instance <name>",
        "install-plan --workspace <folder> --instance <name> --archive <zip> [--sha256 <hex>]",
        "install --workspace <folder> --instance <name> (--archive <zip> | --url <https-url> --sha256 <hex>) [--decision replace --confirmation <plan-id>]",
        "plan --workspace <folder> --instance <name> --offline <player> [--java <path>] [--memory <MiB>] [--width <px>] [--height <px>] [--server <address> | --world <name>] [--decision continue|cancel]",
        "launch --workspace <folder> --instance <name> --offline <player> [--java <path>] [--memory <MiB>] [--width <px>] [--height <px>] [--server <address> | --world <name>] [--decision continue|cancel]",
        "java [--executable <java-path>]",
        "dependencies --mods <folder> [--loader <id>] [--loader-version <version>] [--minecraft <version>] [--java <version>]",
        "backup --workspace <folder> [--instance <name>] --world <name>",
        "history --workspace <folder> [--instance <name>]",
        "restore --workspace <folder> [--instance <name>] --point <id> --decision restore",
        "crash --file <log> [--source output|latest|debug|crash|jvm]",
        "schematic --file <schem|nbt|litematic>",
        "world --folder <save> --x <x> --y <height> --z <z> [--dimension overworld|nether|end] [--radius <1..30>]",
        "account --offline <player-name> | --provider microsoft"
    ];
    public static bool Known(string? name) => name is not null && usage.Any(row => row.Split(' ')[0] == name);
    public static bool Help(string[] args) {
        if (args is not ["--help"] && !(args is [var name, "--help"] && Known(name))) return false;
        foreach (string row in usage)
            if (args.Length == 1 || row.Split(' ')[0] == args[0]) Console.WriteLine("PCLLF.Headless " + row);
        if (args.Length == 1 || args[0] is "mmc-inspect" or "plan" or "launch") {
            Console.WriteLine("mmc-inspect checks the published plan offline without Java, repair or execution.");
            Console.WriteLine("Managed plan and launch require Windows and Java outside the desktop-managed runtime directory. They may cache verified host support files.");
            Console.WriteLine("Package commands and Java variant adoption require desktop confirmation. --decision only applies to dependencies.");
        }
        if (args.Length == 1 || args[0] is "install" or "install-plan") {
            Console.WriteLine("Review the replacement plan from install-plan or exit 4. Reuse its confirmation only with the same archive and target.");
        }
        Console.WriteLine("One JSON result. Ctrl+C cancels (130). Failure 1, usage 2, authorization 3, decision 4, unavailable capability 5.");
        return true;
    }

    public static async Task<object> Run(LauncherSession session, Command command, CancellationToken token) {
        switch (command.Name) {
            case "world":
            case "schematic":
            case "crash":
                return await Query(command, token);
            case "backup":
            case "restore":
            case "history":
                return Backup(session, command, token);
            case "install-plan":
            case "install":
                return await Install(session, command, token);
            case "init":
                command.Strict("workspace");
                token.ThrowIfCancellationRequested();
                return new { root = LauncherWorkspace.Create(command.Require("workspace")).Root };
            case "mmc-inspect":
                command.Strict("workspace", "instance");
                return await session.GamesIn(LauncherWorkspace.Open(command.Require("workspace")))
                    .InspectManagedAsync(command.Require("instance"), token);
            case "launch":
            case "plan":
                return await Game(session, command, token);
            case "scan":
                command.Strict("root");
                var catalog = InstanceCatalogService.Scan(command.Require("root"), token);
                token.ThrowIfCancellationRequested();
                return catalog;
            case "dependencies":
                command.Strict("mods", "loader", "loader-version", "minecraft", "java");
                return DependencyReview.Inspect(command.Require("mods"), command.Get("loader"), command.Get("loader-version"),
                    command.Get("minecraft"), command.Get("java"), token);
            case "account":
                command.Strict("offline", "provider");
                if (command.Get("provider") is { } provider) {
                    if (provider != "microsoft" || command.Get("offline") != null) throw new CommandFailure("invalid_arguments", 2);
                    throw new CommandFailure("authorization_required", 3);
                }
                return session.Accounts.AuthorizeOffline(command.Require("offline"), new Version(20, 0, 3), token);
            case "java":
                command.Strict("executable");
                string? path = command.Get("executable");
                var runtimes = await JavaCatalog.ReadAsync(path is null ? null : [Path.GetFullPath(path)], token);
                if (path != null && runtimes.Count == 0) throw new CommandFailure("java_unavailable");
                return new { runtimes };
            default: throw new CommandFailure("invalid_arguments", 2);
        }
    }
}
