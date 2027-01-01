// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Headless;

public sealed record CliCommandLine(
    string? Domain,
    string? Action,
    string? Workdir,
    string? Name,
    string? GameVersion,
    int Page,
    int Limit,
    bool Json,
    bool Quiet,
    bool Help,
    bool Version);

public sealed record CliParseResult(CliCommandLine? Command, string? Error) {
    public bool Success => Command is not null;
}

public sealed record CliInstanceRow(
    string Id,
    string Name,
    string? GameVersion,
    int State,
    bool Starred,
    bool Managed,
    Guid? ManagedId,
    string Path);

public static class CliArgumentParser {
    public static CliParseResult Parse(IReadOnlyList<string> args) {
        string? domain = null, action = null, workdir = null, name = null, gameVersion = null;
        int page = 1, limit = 20;
        bool json = false, quiet = false, help = false, version = false;

        for (int index = 0; index < args.Count; index++) {
            string raw = args[index];
            if (string.IsNullOrWhiteSpace(raw) || !raw.StartsWith("-", StringComparison.Ordinal))
                return new(null, $"Unexpected argument: {raw}");

            string option = raw.TrimStart('-').ToLowerInvariant();
            switch (option) {
                case "game":
                case "zy":
                    if (domain is not null && domain != option)
                        return new(null, "Only one command domain may be specified: -game or -zy.");
                    domain = option;
                    break;
                case "list":
                    if (action is not null && action != "list")
                        return new(null, "Conflicting actions were specified.");
                    action = "list";
                    break;
                case "help":
                case "h":
                    help = true;
                    break;
                case "version":
                case "v":
                    version = true;
                    break;
                case "json":
                    json = true;
                    break;
                case "quiet":
                    quiet = true;
                    break;
                case "no-color":
                    break;
                case "workdir":
                case "name":
                case "game-version":
                case "b":
                case "page":
                case "limit":
                    if (index + 1 >= args.Count || IsOption(args[index + 1]))
                        return new(null, $"Option -{option} requires a value.");
                    string value = args[++index];
                    switch (option) {
                        case "workdir": workdir = value; break;
                        case "name": name = value; break;
                        case "game-version":
                        case "b": gameVersion = value; break;
                        case "page":
                            if (!int.TryParse(value, out page) || page < 1)
                                return new(null, "Option -page must be a positive integer.");
                            break;
                        case "limit":
                            if (!int.TryParse(value, out limit) || limit is < 1 or > 1000)
                                return new(null, "Option -limit must be an integer from 1 to 1000.");
                            break;
                    }
                    break;
                default:
                    return new(null, $"Unknown option: {raw}");
            }
        }

        if (help || version)
            return new(new(domain, action, workdir, name, gameVersion, page, limit, json, quiet, help, version), null);
        if (domain is null)
            return new(null, "Specify a command domain: -game or -zy.");
        if (action is null)
            return new(null, "Specify an action, such as -list.");
        return new(new(domain, action, workdir, name, gameVersion, page, limit, json, quiet, help, version), null);
    }

    private static bool IsOption(string value) => value.StartsWith("-", StringComparison.Ordinal);
}
