// SPDX-License-Identifier: MPL-2.0
import Foundation

extension GameProcess {
    // Java 8 predates @argument files. Only JVM switches and the launcher-owned
    // bridge go in argv. The target and all game arguments use one bounded pipe.
    nonisolated static func legacyArguments(_ values:[String],token:String,
        resources:URL = Package.resources) throws -> (argv:[String],payload:Data) {
        let directory = resources.appendingPathComponent("Legacy",isDirectory:true)
        let file = directory.appendingPathComponent("pcllf/mac/LegacyBootstrap.class")
        let info = try? file.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey])
        guard info?.isRegularFile == true,info?.isSymbolicLink == false,
              !directory.path.contains(":"),!directory.path.contains("*"),
              directory.path.rangeOfCharacter(from:.controlCharacters) == nil else {
            throw WorkbenchError("启动器中缺少 Java 8 参数桥，请检查应用包。")
        }
        guard let cp = values.firstIndex(of:"-cp"),values.indices.contains(cp+2),
              values.filter({$0 == "-cp"}).count == 1,
              ["net.minecraft.client.main.Main","net.minecraft.launchwrapper.Launch"].contains(values[cp+2]),
              !values[cp+1].isEmpty,values[cp+1].split(separator:":",omittingEmptySubsequences:false).allSatisfy({$0.hasPrefix("/")}) else {
            throw WorkbenchError("Java 8 启动入口或依赖库无效。")
        }
        var argv = Array(values.prefix(cp+2))
        guard !argv.contains(where:{$0.hasPrefix("@") || $0.contains("${auth_access_token}") || $0.utf8.contains(0)}) else {
            throw WorkbenchError("Java 8 启动参数无效。")
        }
        argv[cp+1] = directory.path+":"+argv[cp+1]
        argv.append("pcllf.mac.LegacyBootstrap")
        let main = values[cp+2]
        var game = Array(values.dropFirst(cp+3))
        guard game.count <= 4096,let position = game.firstIndex(of:"--accessToken") else {
            throw WorkbenchError("游戏参数过长或缺少账号信息。")
        }
        // Validate the exact same placeholder and token contract as modern launches.
        _ = try arguments(game,token:token)
        game[position+1] = token
        var bytes = Data()
        func integer(_ value:UInt32) {
            var big = value.bigEndian
            withUnsafeBytes(of:&big){bytes.append(contentsOf:$0)}
        }
        var remaining = 1_048_576
        func append(_ value:String)throws {
            let count = value.utf8.count
            guard count <= 262144,count <= remaining else {throw WorkbenchError("Java 8 游戏参数过长。")}
            remaining -= count
            integer(UInt32(count))
            bytes.append(contentsOf:value.utf8)
        }
        integer(0x50434c38)
        integer(UInt32(game.count))
        try append(main)
        for value in game {try append(value)}
        return (argv,bytes)
    }
}
