// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckComponents(string root) {
        const string id = "组合测试";
        var input = new JObject { ["root"] = root, ["id"] = id, ["minecraft"] = "1.21.1" };
        await Install(new JObject { ["root"] = root, ["id"] = "1.21.1", ["name"] = id }, default);
        string folder = VersionDirectory(input);
        string config = Under(folder, ComponentConfig);
        var extra = JObject.Parse(File.ReadAllText(config));
        extra["customPreference"] = "保留";
        File.WriteAllText(config, extra.ToString());
        Directory.CreateDirectory(Under(folder, "config"));
        string personal = Under(folder, "config/my.cfg");
        File.WriteAllText(personal, "personal");
        async Task<JObject> Call(string action, CancellationToken ct = default) {
            input["action"] = action;
            return JObject.FromObject(await Components(input, ct));
        }
        async Task Preview(string loader, string? version = null, string? api = null) {
            input["signature"] = (await Call("status"))["signature"];
            input["loader"] = loader; input["loaderVersion"] = version; input["fabricApi"] = api;
            input["preview"] = (await Call("preview"))["preview"];
        }
        await Preview("fabric", "0.20.1", "Fixture1");
        string json = Under(folder, id + ".json");
        string original = File.ReadAllText(json);
        File.AppendAllText(json, " ");
        await Reject<IOException>(() => Call("apply"));
        File.WriteAllText(json, original);
        await Preview("fabric", "0.20.1", "Fixture1");
        input["loader"] = "forge";
        await Reject<IOException>(() => Call("apply"));
        input["loader"] = "fabric";
        using var stop = new CancellationTokenSource();
        Server.CancelClient = stop;
        try { await Reject<OperationCanceledException>(() => Call("apply", stop.Token)); }
        finally { Server.CancelClient = null; }
        Require(File.ReadAllText(json) == original, "Canceled component edit escaped staging.");
        await Call("apply");
        string apiPath = Under(folder, "mods/fabric-api-1.0.0+1.21.1.jar");
        Require(ReadProfile(root, id).Fabric == "0.20.1" && File.Exists(apiPath) &&
            (await Call("status")).Value<string>("api") == "1.0.0+1.21.1", "Fabric Loader or API not installed.");
        CheckFiles(root, ReadProfile(root, id), true);
        await Preview("vanilla");
        ResourceUpdateLocks.SetLocked([apiPath], true);
        await Reject<IOException>(() => Call("apply"));
        await Preview("vanilla");
        await Reject<IOException>(() => Call("apply"));
        ResourceUpdateLocks.SetLocked([apiPath], false);
        await Preview("vanilla");
        await Call("apply");
        Require(ReadProfile(root, id).Fabric == null && !File.Exists(apiPath) &&
            JObject.Parse(File.ReadAllText(config)).Value<string>("customPreference") == "保留" &&
            File.ReadAllText(personal) == "personal", "Component removal lost extra configuration.");
        await Preview("fabric", "0.20.1", "Fixture1");
        await Call("apply");
        File.WriteAllText(apiPath, "user replacement");
        await Preview("vanilla");
        await Call("apply");
        Require(File.ReadAllText(apiPath) == "user replacement", "Overwrote a modified managed file.");
        await Preview("forge","52.1.0");
        await Reject<IOException>(() => Call("apply"));
        Require(!Directory.EnumerateDirectories(Under(root, "versions"), ".pcl-package-*").Any(),
            "Component staging leak.");
        CheckPackageRecovery(input, folder, personal);
        Console.WriteLine("Component add, remove, private settings, lock, consent, cancellation, stale preview and recovery passed.");
    }

    private static void CheckPackageRecovery(JObject input, string folder, string personal) {
        var engine = PackEngine();
        string source = Under(folder, "candidate.tmp");
        File.WriteAllText(source, "next");
        var operations = new List<Tuple<string,string?,string?>> {
            new(personal, source, FileTaskProgress.Digest(personal, default, null)),
            new(Under(folder, "config/another.cfg"), source, null)
        };
        try {
            engine.ApplyTransaction(folder, folder, operations, default, index => {
                if (index == 1) throw new OperationCanceledException();
            });
            throw new IOException("Cancellation ignored.");
        } catch (OperationCanceledException) {}
        Require(File.ReadAllText(personal) == "personal" && engine.Pending(folder).Count == 0,
            "LF transaction failed to roll back a partial commit.");
        string logFile = engine.ApplyTransaction(folder, folder, operations, default);
        if (Directory.Exists(logFile)) logFile = Under(logFile, "transaction.json");
        var log = JObject.Parse(File.ReadAllText(logFile));
        log["complete"] = false;
        var entry = (JObject)log["files"]![0]!;
        string? original = entry.Value<string>("target");
        entry["target"] = Under(Root(input), "unsafe");
        File.WriteAllText(logFile, log.ToString());
        try {
            RecoverInstanceUpdates(input, default);
            throw new InvalidOperationException("Accepted forged journal path.");
        } catch (IOException) {}
        entry["target"] = original;
        File.WriteAllText(logFile, log.ToString());
        RecoverInstanceUpdates(input, default);
        Require(File.ReadAllText(personal) == "personal" && !File.Exists(Under(folder, "config/another.cfg")) &&
            engine.Pending(folder).Count == 0, "Interrupted update recovery failed.");
        File.Delete(source);
    }
}
