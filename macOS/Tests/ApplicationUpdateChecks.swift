// SPDX-License-Identifier: MPL-2.0
import Foundation

@MainActor enum ApplicationUpdateChecks {
    static func run(_ directory:URL) async throws {
        let root=directory.resolvingSymlinksInPath().appendingPathComponent("更新 "+UUID().uuidString,isDirectory:true)
        let files=FileManager.default
        defer {try? files.removeItem(at:root)}
        let app=root.appendingPathComponent("当前版本.app",isDirectory:true)
        let next=root.appendingPathComponent(".pcllf-update-test/PCLLF.app",isDirectory:true)
        let fixture=Package.resources.appendingPathComponent("UpdateProbe")
        func run(_ tool:URL,_ args:[String]) throws -> String {
            let proc=Process(),pipe=Pipe()
            proc.executableURL=tool;proc.arguments=args
            proc.standardOutput=pipe
            proc.standardError=FileHandle.nullDevice
            try proc.run()
            let data=pipe.fileHandleForReading.readDataToEndOfFile()
            proc.waitUntilExit()
            guard proc.terminationStatus==0 else {throw WorkbenchError("测试程序未正常退出。")}
            return String(decoding:data,as:UTF8.self)
        }
        func bundle(_ folder:URL,_ version:String) throws {
            let bin=folder.appendingPathComponent("Contents/MacOS",isDirectory:true)
            try files.createDirectory(at:bin,withIntermediateDirectories:true)
            try files.copyItem(at:fixture,to:bin.appendingPathComponent("Workbench"))
            let data=try PropertyListSerialization.data(fromPropertyList:[
                "CFBundleIdentifier":"org.pcllf.workbench.macos","CFBundleExecutable":"Workbench",
                "CFBundleVersion":"1","CFBundleShortVersionString":version,
                "CFBundlePackageType":"APPL"],format:.xml,options:0)
            try data.write(to:folder.appendingPathComponent("Contents/Info.plist"))
            _=try run(URL(fileURLWithPath:"/usr/bin/codesign"),["--force","--sign","-",folder.path])
        }
        try bundle(app,"1.0.0")
        try bundle(next,"1.1.0")
        let release=LauncherCatalog.Entry(tag:"v1.1.0",version:"1.1.0",title:"Test",date:"",notes:"",
            preview:false,newer:true,allowed:true,file:"PCL-Living-Fork-1.1.0-macos-arm64.zip",digest:String(repeating:"a",count:64),size:1)
        let ready=try ApplicationUpdate.prepare(current:app,version:"1.0.0",download:next,release:release)
        let check=WorkbenchTests.require
        try check((try? ApplicationUpdate.inspect(next,expected:"2.0.0"))==nil,"拒绝不同版本的签名应用")
        var attempted=false
        do {
            _=try await ApplicationUpdate.publish(ready) { _ in
                attempted=true
                throw WorkbenchError("模拟新应用启动失败")
            }
            throw WorkbenchError("未执行回退")
        } catch {
            let old=try ApplicationUpdate.inspect(app,expected:"1.0.0")
            try check(attempted && old==ready.before,"更新失败后还原完整旧应用")
        }
        let restored=try await ApplicationUpdate.publish(ready) {url in
            let output=try run(url.appendingPathComponent("Contents/MacOS/Workbench"),[])
            try check(output.contains("PCLLF update fixture"),"运行已签名的本地测试程序")
        }
        let after=try ApplicationUpdate.inspect(app,expected:"1.1.0")
        try check(after==ready.after && (try ApplicationUpdate.inspect(restored,expected:"1.0.0"))==ready.before,
                  "替换完成后保留旧版本")
        try Data("damaged".utf8).write(to:restored.appendingPathComponent("Contents/Info.plist"),options:.atomic)
        try check((try? ApplicationUpdate.inspect(restored,expected:"1.0.0")) == nil,"拒绝安装确认后被替换的内容")
        print("PASS 10 signed temporary app, version check, rollback on failed launch, actual probe launch and retained original")
    }
}
