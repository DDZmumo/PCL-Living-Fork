// SPDX-License-Identifier: MPL-2.0
// Test only against prepared local fixture trees. No account, download, world or server.
import Foundation
private final class StopOnce:@unchecked Sendable {
    // GameProcess delivers lines serially on one worker.
    var fired = false
    func whenReady(_ line:String,_ process:GameProcess) {
        if !fired && line.has("Created:") && line.has("atlas") {
            fired = true
            DispatchQueue.global().asyncAfter(deadline:.now()+1) {process.stop()}
        }
    }
}

@main struct Smoke {
    static func main() async {
        setbuf(stdout,nil)
        do {try await check()}
        catch { print("SMOKE FAILED",localError(error));exit(1) }
    }
    static func check() async throws {
        guard CommandLine.arguments.count >= 3 else { throw Issue("Expected a fixture folder") }
        let fixtures = URL(fileURLWithPath:CommandLine.arguments[2],isDirectory:true)
        if CommandLine.arguments.contains("--local-link") {
            let channel = LobbyPipe()
            do {
                for operation in ["enable","state"] {
                    let query = try JSONSerialization.data(withJSONObject:["action":operation,"folder":fixtures.path])
                    let data = try await channel.request(query,open:operation=="enable")
                    let reply = try parseObject(data)
                    guard reply.flag("ok") && reply.obj("value").str("state")=="waiting" else {
                        throw Issue(reply.str("error").word ?? "Unexpected Terracotta state")
                    }
                    print("Terracotta",operation,"waiting")
                }
            } catch {
                await channel.close()
                throw error
            }
            await channel.close()
            print("PASS private lobby pipe")
            return
        }
        let launch = CommandLine.arguments.contains("--run")
        let selected = CommandLine.arguments.dropFirst(3).filter{!$0.hasPrefix("--")}
        if CommandLine.arguments.contains("--retry") {
            try await retries(fixtures,run:launch,versions:Array(selected))
            return
        }
        if CommandLine.arguments.contains("--forge") {
            try await forgeTests(fixtures,run:launch,versions:Array(selected))
            return
        }
        let available = JVM.detect(Layout(fixtures.plus("Network")))
        var count = 0
        print("JVM",available.map{$0.major})
        for run in fixtures.children().filter({$0.leaf.hasPrefix("Run-") && !$0.isLink}).sorted(by:{$0.leaf<$1.leaf}) {
            let root = run.plus("game")
            guard root.plus("versions").folder,root.inside(fixtures),!root.isLink else {continue}
            let temp = fs.temporaryDirectory.plus("PCLLF-Smoke-"+UUID().uuidString)
            let layout = Layout(temp,game:root)
            try layout.prepare()
            defer {try? fs.removeItem(at:temp)}
            var prefs = Preferences()
            prefs.showInstalled = false;prefs.usePrism = false
            prefs.autoRepair = false;prefs.autoJava = false;prefs.width = 854;prefs.height = 480
            let found = Library.scan(layout,prefs:prefs,allowSystem:false)
            let metadata = try await CoreBridge.identify(found)
            for entry in found where selected.isEmpty || selected.contains(entry.name) {
                guard entry.usable, let meta = metadata[entry.id] else {throw Issue(entry.name+" "+entry.problem+" missing metadata")}
                let e = entry.enriched(meta)
                let instance = Instance(root:root,name:e.name,game:temp.plus("test-"+String(count)),base:e.base,loader:e.loader,loaderVersion:e.loaderVersion,java:e.java,kind:e.kind,origin:.owned)
                guard let vm = available.first(where:{$0.major == e.java}) else {throw Issue("Missing Java \(e.java)")}
                prefs.customJava = vm.id
                let info = try VersionInfo.read(root:root,name:e.name)
                let plan = try InstallPlan(version:info,root:root)
                try await plan.ensure(network:false,full:true,report:{_,_ in})
                try instance.game.makeDir()
                try "soundCategory_master:0.0\nsoundCategory_music:0.0\nlang:zh_cn\nskipMultiplayerWarning:false\n".write(to:instance.game.plus("options.txt"),atomically:true,encoding:.utf8)
                let spec = try await Launch.prepare(instance,layout:layout,prefs:prefs,session:.trial,report:{_,_ in})
                guard spec.args.contains("--demo"),spec.game.inside(temp),spec.scratch.inside(temp),spec.log.inside(temp),
                      spec.args.contains("-XstartOnFirstThread"),JVM.supportsArm(spec.binary),
                      !spec.args.contains("--server"),!spec.args.contains("--quickPlaySingleplayer"),
                      plan.classpath.allSatisfy({$0.exists && !$0.leaf.contains("natives-windows") && !$0.leaf.contains("natives-linux")}) else {throw Issue("unexpected launch arguments")}
                print("Verified",e.name,vm.label,"core",meta.version,meta.loaders,"classpath",plan.classpath.count)
                if launch {try await exercise(spec,home:temp)}
                count += 1
            }
        }
        guard count>0 else {throw Issue("No local test versions found")}
        print("PASS",count,launch ? "trial boots":"launch plans")
    }
    static func exercise(_ spec:LaunchSpec,home:URL) async throws {
        let isolated = LaunchSpec(binary:spec.binary,game:spec.game,scratch:spec.scratch,log:spec.log,
                                  args:["-Duser.home="+home.path]+spec.args,secret:spec.secret,version:spec.version)
        let p = try GameProcess(isolated)
        p.task.environment?["HOME"] = home.path
        let timeout = DispatchWorkItem { [weak p] in p?.stop() }
        let stop = StopOnce()
        let result:ExitReport = try await withCheckedThrowingContinuation { c in
            do {
                try p.run(line:{s in
                    if s.has("backend library") || s.has("OpenAL initialized") {print(String(s.prefix(150)))}
                    stop.whenReady(s,p)
                },ended:{c.resume(returning:$0)})
                DispatchQueue.global().asyncAfter(deadline:.now()+180,execute:timeout)
            }catch{c.resume(throwing:error)}
        }
        timeout.cancel()
        let text = try String(contentsOf:spec.log,encoding:.utf8)
        print("Check","status",result.code,"alive",p.running,"temp",spec.scratch.exists,"log",text.count,"atlas",stop.fired,"saves",spec.game.plus("saves").children().map(\.leaf))
        guard !p.running else {throw Issue("Process still running")}
        guard !spec.scratch.exists else {throw Issue("Temporary natives still present")}
        guard stop.fired,text.has("Created:"),text.has("atlas") else {
            let lines = text.components(separatedBy:.newlines)
            for line in lines.filter({$0.has("exception") || $0.has("caused by") || $0.has("error:")}).prefix(12) {print(String(line.prefix(205)))}
            print(result.lines.suffix(8))
            throw Issue("Atlas not ready")
        }
        guard !text.has("game crashed") else {print(text.components(separatedBy:"\n").filter{$0.has("game crashed")}.map{$0.prefix(160)});throw Issue("Crash reported")}
        // The title screen probes Demo_World before enabling the "Reset demo" button.
        // That probe can leave a directory and its lock. It must not produce world data.
        for folder in spec.game.plus("saves").children(hidden:true) {
            let files = folder.children(hidden:true)
            print("Demo probe contents",files.map(\.leaf))
            guard folder.leaf=="Demo_World",folder.folder,!folder.isLink,
                  files.allSatisfy({$0.leaf=="session.lock" && !$0.folder && !$0.isLink}),
                  !text.has("Preparing spawn area"),!text.has("Starting integrated minecraft server") else {
                throw Issue("Unexpected world data")
            }
        }
        print("Graphics initialized, stopped",result.code)
    }
}
