// SPDX-License-Identifier: MPL-2.0
// Offline integration tests. No consumers' game folders, accounts or network required.
import Foundation
import zlib

@main struct Tests {
    static var passed = 0
    static func expect(_ condition:@autoclosure () throws -> Bool,_ label:String) throws {
        guard try condition() else { throw Issue("FAILED · " + label) }
        passed += 1
    }
    static func rejects(_ label:String,_ operation:() throws -> Void) throws {
        do { try operation() } catch { passed += 1;return }
        throw Issue("Expected rejection · " + label)
    }
    static func main() async {
        let tmp = URL(fileURLWithPath:CommandLine.arguments[1]).plus("Tests-" + UUID().uuidString)
        defer { try? fs.removeItem(at:tmp) }
        do {
            let layout = Layout(tmp)
            try layout.prepare()
            try support(layout)
            try childProcesses(layout)
            try versions(layout)
            try resourceTest(layout)
            try archiveTest(layout)
            try worldTest(layout)
            try terrain(layout)
            try packs(layout)
            try discovery(layout)
            try await batches(layout)
            try await accountChecks()
            try await transferChecks(layout)
            try await portraitChecks(layout)
            try await loaderVersions(layout)
            try await bridge(layout)
            print("PASS · \(passed) offline assertions, arm64")
        } catch {
            try? fs.removeItem(at:tmp)
            fputs("TEST FAILURE: \(localError(error))\n",stderr);exit(1)
        }
    }
    static func childProcesses(_ layout:Layout) throws {
        func command(_ name:String,_ args:[String] = []) -> Process {
            let process = Process()
            process.executableURL = URL(fileURLWithPath:name)
            process.arguments = args
            process.standardInput = FileHandle.nullDevice
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            return process
        }
        for i in 0..<12 {
            let task = command("/usr/bin/true")
            let completion = ChildExit()
            try completion.start(task)
            try expect(completion.wait(5) && !task.isRunning && task.terminationStatus==0,"fast helper exit \(i)")
            completion.cancel()
        }
        let missing = ChildExit()
        try rejects("failed launch does not hang"){try missing.start(command(layout.cache.plus("missing").path))}
        try expect(missing.wait(0),"failed launch left no pending callbacks")
        let skipped = ChildExit()
        skipped.cancel()
        try rejects("cancellation before spawn"){try skipped.start(command("/usr/bin/true"))}
        let running = ChildExit(), sleeper = command("/bin/sleep",["15"])
        try running.start(sleeper)
        try expect(!running.wait(0),"unfinished helper signalled too early")
        running.cancel()
        running.cancel()
        try expect(running.wait(4) && !sleeper.isRunning && sleeper.terminationStatus != 0,"cancelled helper exits")
    }
    static func support(_ l:Layout) throws {
        var prefs = Preferences()
        prefs.selected = "测试 α"
        prefs.favorites = ["a","b"]
        try prefs.save(l)
        try expect(Preferences.read(l) == prefs,"Settings roundtrip")
        try expect(try l.game.confined("objects/正常-abc-1.zip").inside(l.game),"UTF8 paths")
        for component in ["../private","a/../../x","/etc/foo","A\\..\\x","a:b","a//b","a/./b","x\0x"] {
            try rejects("invalid path "+component) { _ = try l.game.confined(component) }
        }
        try fs.createSymbolicLink(at:l.game.plus("not-ours"),withDestinationURL:l.cache)
        try rejects("symlink escape") { _ = try l.game.confined("not-ours/payload") }
        try expect(try Digest.calculate(Data("abc".utf8)) == "a9993e364706816aba3e25717850c26c9cd0d89d","SHA-1 manifest check")
        try rejects("different input hash") { try Digest.check(Data([2]),String(repeating:"0",count:40)) }
        try rejects("wrong byte count") { try Digest.check(Data([1]),"",2) }
        try expect(try HTTP.url("https://api.modrinth.com/v2/search",params:["query":"模组 + &"]).host == "api.modrinth.com","safe API query")
        for url in ["file:///etc/passwd","http://api.modrinth.com/v2","https://api.modrinth.com.a.test","https://user@cdn.modrinth.com","https://localhost:80/","https://api.modrinth.com:2345/"] {
            try rejects("unexpected origin"){ _ = try HTTP.url(url) }
        }
        let encoded = Microsoft.encode(["id":"a+b&c/d=e"])
        try expect(String(decoding:encoded,as:UTF8.self) == "id=a%2Bb%26c%2Fd%3De","OAuth form encoding")
        let mock = l.cache.plus("syntheticJava")
        try Data([207,250,237,254,12,0,0,1]).write(to:mock)
        try expect(JVM.supportsArm(mock),"arm64 Mach-O")
        try Data([207,250,237,254,7,0,0,1]).write(to:mock)
        try expect(!JVM.supportsArm(mock),"reject x86_64 Mach-O")
    }
    static func versions(_ l:Layout) throws {
        let allowed:Object = ["action":"allow","os":["name":"osx"]]
        let win:Object = ["action":"allow","os":["name":"windows"]]
        let x86:Object = ["action":"allow","os":["arch":"x86"]]
        let demo:Object = ["action":"allow","features":["is_demo_user":true]]
        let placeholder = "$"
        let meta:Object = [
            "mainClass":"net.minecraft.client.main.Main","id":"1.21.11","type":"release",
            "assetIndex":["id":"29"],"javaVersion":["majorVersion":21],
            "libraries":[["name":"org.lwjgl:lwjgl:3.3.3"],["name":"org.lwjgl:lwjgl:3.3.3:natives-macos","rules":[allowed]],
                         ["name":"org.lwjgl:lwjgl:3.3.3:natives-macos-arm64","rules":[allowed]],["name":"org.lwjgl:lwjgl:3.3.3:natives-windows","rules":[win]],
                         ["name":"org.game:fake:1.0","rules":[x86]]],
            "arguments":["jvm":[["rules":[allowed],"value":["-XstartOnFirstThread"]],"-cp",placeholder+"{classpath}"] as [Any],
                         "game":["--username",placeholder+"{auth_player_name}","--accessToken",placeholder+"{auth_access_token}",
                                 ["rules":[demo],"value":"--demo"],"--gameDir",placeholder+"{game_directory}"] as [Any]]
        ]
        try l.game.plus("versions/1.21.11/1.21.11.json").writeJSON(meta)
        let sub:Object = ["id":"fabric-test","inheritsFrom":"1.21.11","libraries":[["name":"net.fabricmc:fabric-loader:0.20.1"]],"mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","arguments":["jvm":["-Dtesting=on"]]]
        try l.game.plus("versions/fabric-test/fabric-test.json").writeJSON(sub)
        let game = try VersionInfo.read(root:l.game,name:"fabric-test")
        try expect(game.jarName=="1.21.11" && game.java == 21,"inherited jar & java")
        try expect(game.loader.0 == .fabric && game.base=="1.21.11","detect Fabric")
        try expect(game.libraries.map{$0.str("name")} == ["net.fabricmc:fabric-loader:0.20.1","org.lwjgl:lwjgl:3.3.3","org.lwjgl:lwjgl:3.3.3:natives-macos-arm64"],"native architecture filter")
        let plan = try InstallPlan(version:game,root:l.game)
        let sample = Instance(root:l.game,name:"fabric-test",game:l.game.plus("世界 空间"),base:"1.21.11",loader:.fabric,loaderVersion:"0.20.1",java:21,kind:"release",origin:.owned)
        let args = try Launch.parameters(for:sample,plan:plan,natives:l.cache,prefs:Preferences(),session:.trial)
        try expect(args.filter{$0 == "-XstartOnFirstThread"}.count == 1 && args.contains("-Dtesting=on"),"macOS arguments")
        try expect(args.contains("--demo") && args.contains("--disableMultiplayer") && args.contains("--disableChat"),"trial privileges")
        try expect(args.contains(sample.game.path),"space & unicode")
        try expect(!args.contains(where: {$0.contains(placeholder + "{") || $0.contains("natives-windows")}),"no unresolved args")
        try expect(args.contains(plan.classpath.map(\.path).joined(separator:":")),"classpath separator")
        let limited = Session(player:Identity(id:"123",name:"Test"),token:"sample-session",xuid:"0",clientID:"0",demo:false)
        let realArgs = try Launch.parameters(for:sample,plan:plan,natives:l.cache,prefs:Preferences(),session:limited)
        try expect(!realArgs.contains("--demo") && realArgs.contains("--disableMultiplayer"),"preserve account restrictions")
        let spec = LaunchSpec(binary:l.game,game:l.game,scratch:l.game,log:l.logs,args:["two words","\"x\""],secret:"sample-session",version:"test")
        try expect(!spec.redact("a sample-session b").contains("sample-session"),"log redaction")
        try expect(String(decoding:spec.argumentData,as:UTF8.self) == "\"two words\"\n\"\\\"x\\\"\"\n","Java argfile quoting")
        try expect(try InstallPlan.artifactPath("com.example:thing:3.1.0:macos@zip") == "com/example/thing/3.1.0/thing-3.1.0-macos.zip","Maven coordinate")
        try rejects("bad Maven path") { _ = try InstallPlan.artifactPath("a:../:b") }
        try l.game.plus("versions/a/a.json").writeJSON(["inheritsFrom":"b"])
        try l.game.plus("versions/b/b.json").writeJSON(["inheritsFrom":"a"])
        try rejects("cyclic inheritance") { _ = try VersionInfo.read(root:l.game,name:"a") }
        try expect(Library.scan(l,prefs:Preferences(),allowSystem:false).count == 2,"skip invalid profiles")
        try rejects("bad asset hash") { _ = try InstallPlan.assets(root:l.game,index:["objects":["q":["hash":"missing"]]]) }
    }


    static func loaderVersions(_ l:Layout) async throws {
        func xml(_ group:String,_ artifact:String,_ ids:[String])->Data {
            let items = ids.map{"<version>"+$0+"</version>"}.joined()
            return Data("<metadata><groupId>\(group)</groupId><artifactId>\(artifact)</artifactId><versioning><versions>\(items)</versions></versioning></metadata>".utf8)
        }
        let upstream = xml("net.minecraftforge","forge",["1.20.1-47.4.2","1.20.1-47.4.32","1.20.1-47.4.32","1.20-46.0.1","1.20.1-../../other"])
        let rows = try await ForgeRelease.versions(.forge,"1.20.1",metadata:upstream)
        try expect(rows.map(\.version)==["47.4.32","47.4.2"],"LF Forge matches version and sorts numerically")
        let neo = xml("net.neoforged","neoforge",["21.11.48","21.11.4-beta","26.2.0.95","26.2.1.3","26.2.0.1-alpha.4+snapshot-5"])
        let first = try await ForgeRelease.versions(.neo,"1.21.11",metadata:neo)
        let second = try await ForgeRelease.versions(.neo,"26.2",metadata:neo)
        try expect(first.map(\.beta)==[false,true] && second.map(\.id)==["26.2.0.95"],"NeoForge old and new numbering")
        let old = try await ForgeRelease.versions(.neo,"1.20.1",metadata:xml("net.neoforged","forge",["1.20.1-47.1.106"]))
        try expect(old.first?.version=="47.1.106","early NeoForge")
        do {
            _ = try await ForgeRelease.versions(.neo,"1.20.1",metadata:upstream)
            throw Issue("accepted wrong loader catalog")
        } catch let issue as Issue {try expect(issue.reason.contains("不匹配"),"wrong Maven group")}
        let candidate = try ForgeRelease(.forge,"1.20.1","47.4.32")
        try expect(candidate.address=="https://maven.minecraftforge.net/net/minecraftforge/forge/1.20.1-47.4.32/forge-1.20.1-47.4.32-installer.jar","official Forge URL")
        try rejects("loader URL injection"){_ = try ForgeRelease(.forge,"1.20.1","../../fake")}
        try rejects("wrong loader"){_ = try ForgeRelease(.fabric,"1.20.1","47.4.32")}
        let lib = l.cache.plus("libraries")
        try expect(try ForgeProfile.bracket("[host.group:mapping:2.3:client@tsrg.lzma]",in:lib).path.hasSuffix("/host/group/mapping/2.3/mapping-2.3-client.tsrg.lzma"),"client mapping coordinate")
        let path = "/tmp/中文 路径/{SIDE}"
        try expect(try ForgeProfile.mapped("{ROOT}/libraries/",vars:["ROOT":path,"SIDE":"client"],library:lib)==path+"/libraries/","literal user path")
        try rejects("missing variable"){_ = try ForgeProfile.mapped("{NOT_PRESENT}",vars:[:],library:lib)}
        try rejects("Maven escape"){_ = try ForgeProfile.bracket("[..:a:1]",in:lib)}
        let id = VersionInfo.info(["mainClass":"net.neoforged.fml.startup.Client","arguments":["game":[["rules":[]],"--fml.neoForgeVersion","21.11.48"] as [Any]]],name:"test").loader
        try expect(id.0 == .neo && id.1=="21.11.48","external NeoForge recognition")
        var flow:Object = ["user_code":"DEMO-0000","device_code":"test-only","verification_uri":"https://www.microsoft.com/link","expires_in":900,"interval":1]
        let now = Date()
        let ticket = try DeviceTicket(flow,now:now)
        try expect(ticket.interval==5 && ticket.expires.timeIntervalSince(now)==900,"device login timing")
        flow["verification_uri"]="https://microsoft.com.example.org/link"
        try rejects("untrusted device login URI"){_ = try DeviceTicket(flow)}
        flow["verification_uri"]="https://www.microsoft.com/link"
        flow["expires_in"]=0
        try rejects("expired authorization"){_ = try DeviceTicket(flow)}
        let helper = CoreBridge.binary.up.up.plus("ForgeTools/org/pcllf/macos/NormalizeMappings.class")
        try expect(helper.bytes>128,"bundled mapping helper")
        let alternate = l.cache.plus("临时 [1]/工具.jar")
        try alternate.up.makeDir()
        try Data("probe".utf8).write(to:alternate)
        let cp = try Launch.compatibleClassPath([alternate,helper],scratch:l.cache)
        try expect(cp[0].inside(l.cache) && Launch.zipFSCompatible(cp[0].path) && cp[0] != alternate,"normalize ZIPFS path")
        try expect(try Data(contentsOf:cp[0])==Data(contentsOf:alternate) && cp[1]==helper,"only copy affected libraries")
        // A child that exits immediately stresses both possible orderings of
        // EOF and the Foundation termination callback. No game or shell involved.
        for i in 0..<12 {
            let scratch = l.cache.plus("quick-exit-\(i)")
            try scratch.makeDir()
            let spec = LaunchSpec(binary:URL(fileURLWithPath:"/usr/bin/true"),game:l.home,scratch:scratch,
                                  log:l.logs.plus("quick-\(i).log"),args:["probe"],secret:"",version:"test")
            let process = try GameProcess(spec)
            let result:ExitReport = try await withCheckedThrowingContinuation { continuation in
                do {try process.run(line:{_ in},ended:{continuation.resume(returning:$0)})}
                catch {continuation.resume(throwing:error)}
            }
            try expect(result.code==0 && !process.running && !scratch.exists,"launch exit and cleanup")
        }
    }
    static func resourceTest(_ l:Layout) throws {
        let game = l.home.plus("sample")
        try game.plus("mods/1.20.1").makeDir()
        try game.plus("resourcepacks").makeDir()
        try game.plus("shaderpacks").makeDir()
        try Data([1]).write(to:game.plus("mods/Demo.jar"))
        try Data([2]).write(to:game.plus("mods/1.20.1/Add.jar.old"))
        try Data([3]).write(to:game.plus("resourcepacks/test.zip"))
        try Data([4]).write(to:game.plus("shaderpacks/test.zip"))
        let file = game.plus("PCL/ResourceUpdateLocks.json")
        try file.writeJSON(["mods\\demo.jar","mods\\1.20.1\\Add.jar","unknown\\future.jar","resourcepacks\\test.zip"])
        let r = try Resources.scan(game,kind:.mod)
        try expect(r.count == 2 && r.allSatisfy(\.locked),"Windows keys and case-insensitive locks")
        guard let item = r.first(where: {!$0.disabled}) else {throw Issue("fixture")}
        try Resources.toggle(item,game:game)
        let off = try Resources.scan(game,kind:.mod)
        try expect(off.allSatisfy{$0.locked && $0.disabled},"disable / .old preserve lock")
        try Resources.lock(off,game:game,enabled:false)
        try expect(try LockStore(game).contains("unknown\\future.jar"),"unknown lock keys survive")
        try expect(try Resources.scan(game,kind:.mod).allSatisfy{!$0.locked},"batch unlock")
        try Resources.lock(off,game:game,enabled:true)
        let pack = try Resources.scan(game,kind:.pack)[0]
        try Resources.rename(pack,game:game,name:"下雪.zip")
        let after = try LockStore(game)
        try expect(after.contains("resourcepacks/下雪.zip") && !after.contains("resourcepacks/test.zip"),"move lock on rename")
        var concurrent = try LockStore(game)
        try file.writeJSON(["other"])
        try rejects("concurrent modification") { try concurrent.set(["x"],true) }
        try Data("not valid".utf8).write(to:file)
        try rejects("fail closed on unreadable lock store") { _ = try Resources.scan(game,kind:.shader) }
        let raw = Resource(file:item.file,kind:.mod,relative:item.relative,disabled:false,locked:false,metadata:ModMeta(id:"m",loader:.fabric,requires:["minecraft","missing"],breaks:["m"]),size:1,changed:Date())
        let issues = Resources.check([raw,raw],loader:.fabric)
        try expect(issues[0].notes.count == 3,"dependencies, conflict, duplicate")
    }
    static func archiveTest(_ l:Layout) throws {
        let bundle = l.cache.plus("zip")
        try bundle.makeDir()
        try bundle.plus("fabric.mod.json").writeJSON(["id":"example","name":"测试","version":"1.0.0","depends":["java":"*","demo":"*"]])
        try String(repeating:"ab",count:4096).write(to:bundle.plus("test.txt"),atomically:true,encoding:.utf8)
        let zip = l.cache.plus("test.jar")
        let cmd = Process()
        cmd.executableURL = URL(fileURLWithPath:"/usr/bin/zip")
        cmd.currentDirectoryURL = bundle
        cmd.arguments = ["-q",zip.path,"fabric.mod.json","test.txt"]
        try cmd.run();cmd.waitUntilExit()
        try expect(cmd.terminationStatus == 0,"create ZIP fixture")
        let parsed = try ZipReader(zip)
        try expect(try parsed.read("test.txt").count == 8192,"DEFLATE decompression + CRC")
        try rejects("decompression limit") { _ = try parsed.read("test.txt",limit:10) }
        let meta = ModMeta.read(parsed)
        try expect(meta.id == "example" && meta.name == "测试" && meta.requires.contains("demo"),"Fabric metadata")
        try rejects("short zip") { _ = try ZipReader(data:Data([1,2,3])) }
        let testGame = l.cache.plus("import-game")
        try Resources.importFiles([zip],game:testGame,kind:.mod)
        try expect(testGame.plus("mods/test.jar").exists,"local import")
        try rejects("collision") {try Resources.importFiles([zip],game:testGame,kind:.mod)}
    }
    static func worldTest(_ l:Layout) throws {
        let sample = Instance(root:l.game,name:"demo",game:l.game.plus("demo"),base:"1.21.11",loader:.vanilla,loaderVersion:"",java:21,kind:"release",origin:.owned)
        let dir = sample.game.plus("saves/世界")
        try dir.makeDir()
        let file = dir.plus("level.dat")
        func str(_ s:String)->[UInt8] { [0,UInt8(s.utf8.count)] + Array(s.utf8) }
        var nbt:[UInt8] = [10,0,0,10]
        nbt += str("Data")
        nbt += [8] + str("LevelName") + str("天空")
        nbt += [3] + str("GameType") + [0,0,0,1]
        nbt += [4] + str("RandomSeed") + [255,255,255,255,255,255,255,255]
        nbt += [0,0]
        guard let gz = gzopen(file.path,"wb") else {throw Issue("gzip fixture")}
        let bytes = nbt.withUnsafeBytes { raw in gzwrite(gz,raw.baseAddress,UInt32(raw.count)) }
        gzclose(gz)
        try expect(bytes == nbt.count,"gzip")
        let info = try World.info(file)
        try expect(info.title == "天空" && info.mode == "创造" && info.seed == "-1","NBT world info")
        try Data([1,2,3]).write(to:dir.plus("session.lock"))
        let world = World.list(sample,layout:l,backup:false)[0]
        let backup = try world.copy(sample,layout:l,report:{_,_ in})
        try expect(backup.plus("level.dat").exists && !backup.plus("session.lock").exists,"backup omits lock")
        let restore = try World.list(sample,layout:l,backup:true)[0].copy(sample,layout:l,report:{_,_ in})
        try expect(restore.path != dir.path && file.exists && restore.plus("level.dat").exists,"restore keeps original")
        try fs.createSymbolicLink(at:dir.plus("invalid"),withDestinationURL:l.logs)
        try rejects("world symlink") { _ = try world.copy(sample,layout:l,report:{_,_ in}) }
    }
    static func terrain(_ l:Layout) throws {
        let sample = Instance(root:l.game,name:"terrain",game:l.game.plus("terrain"),base:"26.2",loader:.vanilla,loaderVersion:"",java:25,kind:"release",origin:.owned)
        let world = sample.game.plus("saves/map")
        let area = WorldSquare(side:128)
        try MapFixture.make(world,modern:true,x:-37,z:93)
        try expect(WorldSquare.initial(world) == WorldSquare(x:-37,z:93),"26.x spawn coordinates")
        try expect(World.list(sample,layout:l,backup:false).first?.seed == "-100","26.x separate world generation metadata")
        let region = world.plus("dimensions/minecraft/overworld/region/r.-1.-1.mca")
        let before = try Digest.file(region,count:64)
        let map = try TerrainMap.read(world,area:area)
        try expect(map.loaded == 64 && map.skipped == 0 && map.hasTerrain,"four regions spanning negative and positive coordinates")
        try expect(map.heights[0] == Int16(max(62,MapFixture.elevation(-64,-64))),"negative sector coordinates")
        try expect(map.heights[64*128+64] == 62 && map.depths[64*128+64] > 0,"surfaced ocean column")
        let accurate = map.heights.enumerated().allSatisfy { i,y in
            Int(y) == max(62,MapFixture.elevation(i%128-64,i/128-64))
        }
        try expect(accurate,"9-bit heightmap packing in zlib and uncompressed chunks")
        try expect(map.raster()?.width == 128 && map.raster()?.height == 128,"terrain raster")
        let mesh = ReliefView.mesh(map)
        try expect(mesh.elements.first?.primitiveCount == 127*127*2,"3D surface triangles")
        try expect(try Digest.file(region,count:64) == before,"map preview does not change region file")
        let empty = try TerrainMap.read(world,area:WorldSquare(x:8192,z:-128,side:128))
        try expect(empty.loaded == 0 && !empty.hasTerrain,"ungenerated terrain")
        var bad = try Data(contentsOf:region)
        bad.replaceSubrange(4092..<4096,with:[255,255,255,255])
        try bad.write(to:region)
        let partial = try TerrainMap.read(world,area:area)
        try expect(partial.skipped == 1 && partial.loaded == 63,"invalid sector skipped")
        try fs.removeItem(at:region)
        try fs.createSymbolicLink(at:region,withDestinationURL:region.up.plus("r.0.0.mca"))
        let noLink = try TerrainMap.read(world,area:area)
        try expect(noLink.loaded == 48 && noLink.skipped == 16,"no symlink region reads")
        let old = sample.game.plus("saves/old")
        try MapFixture.make(old,modern:false,side:32,x:17,z:-32)
        try expect(WorldSquare.initial(old) == WorldSquare(x:17,z:-32),"legacy world spawn")
        try expect(try TerrainMap.read(old,area:area).loaded == 4,"legacy world region location")
        let invalid = l.home.plus("invalid-region")
        try invalid.makeDir()
        try fs.createSymbolicLink(at:invalid.plus("region"),withDestinationURL:old.plus("region"))
        try rejects("reject symlinked region directory"){ _ = try TerrainMap.read(invalid,area:area) }
    }
    static func batches(_ l:Layout) async throws {
        let file = l.cache.plus("hello")
        try Data("hello".utf8).write(to:file)
        let hash = try Digest.file(file)
        let job = RemoteFile("",file,hash,5)
        try await Batch.transfer([job,job],title:"offline",full:true,network:false,report:{_,_ in})
        try expect(job.good(true),"offline reuse")
        try Data("world".utf8).write(to:file)
        try expect(!job.good(true),"detect equal-size corruption")
        do { try await job.load(true,allowNetwork:false);throw Issue("unexpected success") }
        catch { try expect(error.localizedDescription.contains("缺少"),"external files read-only") }
        let spool = try VerifiedDownloads(l)
        let target = RemoteFile("https://maven.minecraftforge.net/fixture/test.jar",l.cache.plus("attempt1/input.jar"),hash,5)
        let saved = try spool.cached(target)
        try Data("hello".utf8).write(to:file)
        try await HTTP.$fixtures.withValue([target.address:file]) {
            try await spool.transfer([target],title:"download",network:true,report:{_,_ in})
        }
        try expect(target.good(true) && saved.good(true),"cache verified input")
        let retry = RemoteFile(target.address,l.cache.plus("attempt2/input.jar"),hash,5)
        try await HTTP.$fixtures.withValue([:]) {
            try await spool.transfer([retry],title:"resume",network:false,report:{_,_ in})
        }
        try expect(retry.good(true),"rebuild a new stage without redownloading")
        try Data("HELLO".utf8).write(to:saved.local)
        let third = RemoteFile(target.address,l.cache.plus("attempt3/input.jar"),hash,5)
        var failed = false
        do {try await spool.transfer([third],title:"corrupted",network:false,report:{_,_ in})}
        catch {failed = true}
        try expect(failed && !third.local.exists,"reject equal-size corruption in cached inputs")
        try await HTTP.$fixtures.withValue([target.address:file]) {
            try await spool.transfer([third],title:"replace",network:true,report:{_,_ in})
        }
        try expect(third.good(true) && saved.good(true),"replace damaged installer cache")
        try rejects("no unhashed installer cache"){_=try spool.cached(RemoteFile(target.address,third.local))}
        try rejects("no auth endpoints in installer cache"){
            _ = try spool.cached(RemoteFile(Microsoft.mc+"minecraft/profile",third.local,hash,5))
        }
        let unknown = spool.directory.plus("personal.txt")
        try Data("retain".utf8).write(to:unknown)
        let link = spool.directory.plus(String(repeating:"f",count:40)+".blob")
        try fs.createSymbolicLink(at:link,withDestinationURL:unknown)
        try rejects("do not follow installation cache symlink"){
            _ = try spool.cached(RemoteFile(target.address,third.local,String(repeating:"f",count:40),5))
        }
        spool.prune(limit:0)
        try expect(!saved.local.exists && link.isLink && unknown.exists && third.good(true),"bounded cache preserves unrelated data")
    }
}


extension Tests {
    static func packs(_ l:Layout) throws {
        let base = l.game.plus("examples")
        try base.plus("mods").makeDir()
        try base.plus("saves/world").makeDir()
        try Data("private".utf8).write(to:base.plus("saves/world/level.dat"))
        try Data("private".utf8).write(to:base.plus("accounts.json"))
        try Data([0,1]).write(to:base.plus("mods/demo.jar"))
        try Data([2,3]).write(to:base.plus("mods/off.jar.disabled"))
        let instance = Instance(root:l.game,name:"测试包",game:base,base:"1.21.11",loader:.fabric,loaderVersion:"0.20.1",java:21,kind:"release",origin:.owned)
        let first = try PrismExport.write(instance,layout:l,resources:false,report:{_,_ in})
        let second = try PrismExport.write(instance,layout:l,resources:true,report:{_,_ in})
        let plain = try ZipReader(first),withMods = try ZipReader(second)
        try expect(Set(plain.members.keys) == Set(["instance.cfg","mmc-pack.json"]),"metadata-only Prism export")
        try expect(Set(withMods.members.keys) == Set(["instance.cfg","mmc-pack.json",".minecraft/mods/demo.jar"]),"Prism allowlist and private data exclusion")
        let components = try parseObject(plain.read("mmc-pack.json")).list("components")
        try expect(components.first?.str("version") == instance.base && components.last?.str("version") == instance.loaderVersion,"Prism versions")
        let tmp = l.cache.plus("pack")
        try tmp.plus("overrides/config").makeDir()
        try tmp.plus("client-overrides/config").makeDir()
        try Data("base".utf8).write(to:tmp.plus("overrides/config/mod.json"))
        try Data("client".utf8).write(to:tmp.plus("client-overrides/config/mod.json"))
        func build(_ n:String,path:String,host:String = "cdn.modrinth.com",loader:String = "fabric-loader",deps:[String:String]? = nil) throws -> URL {
            let pathURL = l.cache.plus(n+".mrpack")
            let spec:Object = ["game":"minecraft","formatVersion":1,"name":"示例整合包","versionId":"1.0","dependencies":deps ?? ["minecraft":"1.21.11",loader:"0.20.1"],"files":[["path":path,"fileSize":10,"hashes":["sha512":String(repeating:"b",count:128)],"downloads":["https://"+host+"/fake.jar"]] as Object]]
            try tmp.plus("modrinth.index.json").writeJSON(spec)
            let cmd = Process()
            cmd.executableURL = URL(fileURLWithPath:"/usr/bin/zip");cmd.currentDirectoryURL = tmp
            cmd.arguments = ["-q","-r",pathURL.path,"."]
            try cmd.run();cmd.waitUntilExit()
            guard cmd.terminationStatus == 0 else {throw Issue("zip")}
            return pathURL
        }
        let pack = try PackPreview.inspect(build("valid",path:"mods/foo.jar"))
        try expect(pack.loader == .fabric && pack.downloads.count == 1 && pack.instanceName.contains("示例"),"pack profile")
        try expect(pack.overrides["config/mod.json"] == "client-overrides/config/mod.json","client override wins")
        try rejects("pack traversal"){_=try PackPreview.inspect(build("invalid",path:"mods/../../wrong"))}
        try rejects("unknown source"){_=try PackPreview.inspect(build("domain",path:"mods/foo.jar",host:"untrusted.invalid"))}
        try rejects("unknown loader"){_=try PackPreview.inspect(build("loader",path:"mods/foo.jar",loader:"another-loader"))}
        try rejects("conflicting loaders"){_=try PackPreview.inspect(build("mixed",path:"mods/foo.jar",deps:["minecraft":"1.21.11","forge":"61.2.6","neoforge":"21.11.48"]))}
        for (key,loader,ver,uid) in [("forge",Loader.forge,"61.2.6","net.minecraftforge"),("neoforge",.neo,"21.11.48","net.neoforged")] {
            let parsed = try PackPreview.inspect(build(key,path:"mods/foo.jar",deps:["minecraft":"1.21.11",key:ver]))
            try expect(parsed.loader==loader && parsed.loaderVersion==ver,"import "+key)
            let sample = Instance(root:l.game,name:key,game:base,base:"1.21.11",loader:loader,loaderVersion:ver,java:21,kind:"release",origin:.owned)
            let file = try PrismExport.write(sample,layout:l,resources:false,report:{_,_ in})
            let exported = try ZipReader(file)
            let rows = try parseObject(exported.read("mmc-pack.json")).list("components")
            try expect(rows.last?.str("uid")==uid && rows.last?.str("version")==ver && exported.members.count==2,"export "+key)
        }
        for path in ["/mods/p.jar","mods/p/../q.jar","mods/evil.sh","instance.cfg","../../settings.json","config/a.command","config/secret.dylib","mods/.hidden.jar"] {
            try expect(!PackPreview.acceptable(path),"unsafe pack member "+path)
        }
        let folder = l.home.plus("Prism/instances/example")
        try folder.plus("mmc-pack.json").writeJSON(["components":components])
        try expect(Library.prismInstances(folder.up).first?.loader == .fabric,"Prism detection")
        let r = Resource(file:base.plus("mods/demo.jar"),kind:.mod,relative:"mods/demo.jar",disabled:false,locked:true,metadata:ModMeta(),size:2,changed:Date())
        let test:Object = ["id":"xyz1","project_id":"P1","version_number":"1.0","game_versions":["1.21.11"],"loaders":["fabric"],
            "files":[["url":"https://cdn.modrinth.com/example","primary":true,"size":4,"hashes":["sha512":String(repeating:"c",count:128)],"filename":"example.jar"] as Object]]
        let pkg = try PackageFile(test,kind:.mod,instance:instance)
        try expect(pkg.hash.count == 128 && pkg.name == "example.jar","remote package validation")
        try expect(r.lockKey == "mods\\demo.jar","lock key")
        var invalid = test
        invalid["loaders"] = ["forge"]
        try rejects("wrong loader"){_=try PackageFile(invalid,kind:.mod,instance:instance)}
    }
}


extension Tests {
    static func discovery(_ l:Layout) throws {
        func forceHidden(_ file:URL) throws {
            var url = file, values = URLResourceValues()
            values.isHidden = true
            try url.setResourceValues(values)
        }
        let stage = l.runtime.plus(".stage-java")
        let home = stage.plus("jre.bundle/Contents/Home")
        try home.plus("bin").makeDir()
        let file = home.plus("bin/java")
        try Data([207,250,237,254,12,0,0,1]).write(to:file)
        try fs.setAttributes([.posixPermissions:0o755],ofItemAtPath:file.path)
        try Data("JAVA_VERSION=\"25.0.5.1\"\n".utf8).write(to:home.plus("release"))
        try expect(JVM.detect(l,system:false).isEmpty,"incomplete Java ignored")
        let ready = l.runtime.plus("java-runtime-epsilon-example")
        try stage.commit(to:ready)
        try forceHidden(ready)
        try expect(JVM.detect(l,system:false).first?.major == 25,"rediscover hidden Java")
        let before = l.game.plus("versions/.stage")
        try before.plus("synthetic.json").writeJSON(["id":"synthetic","mainClass":"example"])
        let final = l.game.plus("versions/synthetic")
        try before.commit(to:final)
        try forceHidden(final)
        let list = Library.scan(l,prefs:Preferences(),allowSystem:false)
        try expect(list.contains{ $0.name == "synthetic" },"rediscover hidden managed version")
        let world = World.directory(list[0],l,backup:true).plus("backup-stage")
        try world.makeDir()
        try Data([10,0,0,0]).write(to:world.plus("level.dat"))
        try forceHidden(world)
        try expect(World.list(list[0],layout:l,backup:true).contains{$0.folder.leaf == "backup-stage"},"rediscover hidden backup")
    }
}

