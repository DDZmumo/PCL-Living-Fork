using PCLLF.Headless;

internal static class CliCommandLineTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("CLI parser accepts reordered options and aliases", ReorderedOptions);
        yield return ("CLI parser reports conflicting domains and missing values", InvalidArguments);
        yield return ("CLI parser validates pagination and rejects unknown options", Validation);
    }

    private static void ReorderedOptions() {
        CliParseResult result = CliArgumentParser.Parse([
            "-json", "-game-version", "1.20.1", "-list", "-name", "Fabric Pack",
            "-game", "-limit", "7", "-page", "2", "-workdir", "D:\\Minecraft"
        ]);
        Require(result.Success, result.Error ?? "Expected valid CLI arguments.");
        CliCommandLine command = result.Command!;
        Require(command.Domain == "game" && command.Action == "list" && command.Json &&
            command.GameVersion == "1.20.1" && command.Name == "Fabric Pack" &&
            command.Page == 2 && command.Limit == 7 && command.Workdir == "D:\\Minecraft",
            "The CLI parser did not preserve parsed options.");

        result = CliArgumentParser.Parse(["-game", "-list", "-b", "26.3", "-h"]);
        Require(result.Success && result.Command!.GameVersion == "26.3" && result.Command.Help,
            "An alias or contextual help option was not recognized.");
    }

    private static void InvalidArguments() {
        CliParseResult conflict = CliArgumentParser.Parse(["-game", "-zy", "-list"]);
        Require(!conflict.Success && conflict.Error!.Contains("Only one", StringComparison.Ordinal),
            "Conflicting domains were accepted.");
        CliParseResult missing = CliArgumentParser.Parse(["-game", "-list", "-name", "-json"]);
        Require(!missing.Success && missing.Error!.Contains("requires a value", StringComparison.Ordinal),
            "A value-taking option accepted another option as its value.");
    }

    private static void Validation() {
        CliParseResult invalidPage = CliArgumentParser.Parse(["-game", "-list", "-page", "0"]);
        Require(!invalidPage.Success && invalidPage.Error!.Contains("positive integer", StringComparison.Ordinal),
            "A non-positive page number was accepted.");
        CliParseResult unknown = CliArgumentParser.Parse(["-game", "-list", "-unknown"]);
        Require(!unknown.Success && unknown.Error!.Contains("Unknown option", StringComparison.Ordinal),
            "An unknown option was ignored.");
    }

    private static void Require(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
    }
}
