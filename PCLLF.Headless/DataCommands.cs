// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using PCLLF.WorldPreview.Core;
using SchematicKit;

namespace PCLLF.Headless;

internal static partial class Commands {
    private static object Backup(LauncherSession session, Command command, CancellationToken token) {
        command.Strict(command.Name switch {
            "backup" => ["workspace", "instance", "world"],
            "restore" => ["workspace", "instance", "point", "decision"],
            _ => ["workspace", "instance"]
        });
        var service = new WorkspaceBackups(session, LauncherWorkspace.Open(command.Require("workspace")), command.Get("instance"));
        if (command.Name == "backup") return service.Capture(command.Require("world"), token);
        if (command.Name == "history") return service.History(token);
        string id = command.Require("point");
        if (command.Get("decision") != "restore") throw new CommandFailure("decision_required", 4);
        return service.Restore(id, token);
    }

    private static async Task<object> Query(Command command, CancellationToken token) {
        if (command.Name == "schematic") {
            command.Strict("file");
            return SchematicReader.Summary(command.Require("file"), token);
        }
        if (command.Name == "crash") {
            command.Strict("file", "source");
            if (!Enum.TryParse<CrashSource>(command.Get("source") ?? "Latest", true, out var source) || !Enum.IsDefined(source))
                throw new CommandFailure("invalid_arguments", 2);
            return await CrashReportService.AnalyzeAsync(command.Require("file"), source, token);
        }
        command.Strict("folder", "dimension", "x", "y", "z", "radius");
        var folder = DirectoryBinding.Capture(command.Require("folder"));
        var dimension = command.Get("dimension") switch {
            null or "overworld" => WorldDimension.Overworld,
            "nether" => WorldDimension.Nether, "end" => WorldDimension.End,
            _ => throw new CommandFailure("invalid_arguments", 2)
        };
        int Number(string name) => int.TryParse(command.Require(name), out int result) ? result : throw new CommandFailure("invalid_arguments", 2);
        int x = Number("x"), y = Number("y"), z = Number("z");
        using var save = new SaveWorldSource(folder.PhysicalPath, cacheFolder: Path.Combine(folder.PhysicalPath, ".unused-cache"));
        var point = save.Query(new(dimension, x, y, z), token);
        var area = command.Get("radius") == null ? null : await save.SurveyAsync(dimension, x, y, z, Number("radius"), token);
        folder.Validate();
        return new { dimension = dimension.ToString(), x, y, z, status = point.Status.ToString(), point.Probe, area };
    }
}
