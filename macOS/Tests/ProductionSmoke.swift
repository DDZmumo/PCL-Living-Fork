// SPDX-License-Identifier: MPL-2.0
// Run this as a separate one-file executable. Exercise exactly the signed app.
// This script does not use screenshots, accessibility, AppleScript or a real player profile.
import AppKit
import Foundation

func wait(_ seconds:Double,for ready:()->Bool)->Bool {
    let until = Date().addingTimeInterval(seconds)
    while !ready() && Date()<until {
        RunLoop.current.run(until:Date().addingTimeInterval(0.12))
    }
    return ready()
}
guard CommandLine.arguments.count==2 else {fatalError("expected PCLLF.app")}
let app = URL(fileURLWithPath:CommandLine.arguments[1])
let executable = app.appendingPathComponent("Contents/MacOS/PCLLF")
let temp = FileManager.default.temporaryDirectory.appendingPathComponent("PCLLF-AppTest-"+UUID().uuidString)
try FileManager.default.createDirectory(at:temp,withIntermediateDirectories:true)
let base = temp.appendingPathComponent("Library/Application Support/PCL Living Fork")
let game = base.appendingPathComponent(".minecraft")
let task = Process()
task.executableURL = executable
task.currentDirectoryURL = temp
let log = temp.appendingPathComponent("process.log")
FileManager.default.createFile(atPath:log.path,contents:nil)
let sink = try FileHandle(forWritingTo:log)
task.standardOutput = sink
task.standardError = sink
task.environment = ["PATH":"/usr/bin:/bin","CFFIXED_USER_HOME":temp.path,"HOME":temp.path,"TMPDIR":temp.path+"/","LANG":"zh_CN.UTF-8"]
func failed(_ text:String)->Never {
    if task.isRunning {task.terminate()}
    print("FAIL",text,"diagnostics in",log.path)
    exit(1)
}
try task.run()
guard wait(40,for:{!task.isRunning || FileManager.default.fileExists(atPath:game.path)}),task.isRunning else {
    failed("no isolated game directory")
}
let appID = task.processIdentifier
guard wait(20,for:{NSRunningApplication(processIdentifier:appID)?.isFinishedLaunching == true}),
      let own = NSRunningApplication(processIdentifier:appID),own.processIdentifier==appID else {failed("app not ready")}
RunLoop.current.run(until:Date().addingTimeInterval(5))
guard task.isRunning,!own.isTerminated else {failed("early exit")}
print("PASS app startup and new installation in disposable home")
guard own.terminate(),wait(20,for:{!task.isRunning}) else {failed("application quit")}
task.waitUntilExit()
try sink.close()
guard task.terminationReason == .exit && task.terminationStatus==0 else {failed("abnormal exit")}
print("PASS app termination",task.terminationStatus)
try FileManager.default.removeItem(at:temp)
