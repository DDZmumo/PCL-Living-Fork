// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreGraphics
import Darwin

/// Same projection, limits and automatic mode as PCLLF HybridMapCamera.
/// Positions stay fractional. Rounding them on every tick loses small drags
/// at high magnification and makes the world slide under the mouse.
struct ExplorerCamera:Equatable {
    static let step = 1.35
    static let range = 0.03...64.0
    static let edge = 29_999_984.0
    private(set) var x = 0.0
    private(set) var z = 0.0
    private(set) var scale = 4.0
    private(set) var threeD = false
    private(set) var yaw = 0.0
    var pitch:Double {
        guard threeD else {return 90}
        if scale >= 0.25 {return 58+26*min(1,(scale-0.25)/0.2)}
        return 44+14*max(0,(scale-0.12)/0.13)
    }
    var stepsTo3D:Int {threeD ? 0:max(0,Int(ceil(log(scale/0.45)/log(Self.step))))}
    var ratio:String {
        let n=scale<1 ? 1/scale:scale
        let s=String(format:"%.2f",n).replacingOccurrences(of:#"\.?0+$"#,with:"",options:.regularExpression)
        return scale<1 ? s+" ∶ 1" : "1 ∶ "+s
    }
    mutating func move(_ x:Double,_ z:Double,scale:Double?=nil) {
        guard x.isFinite,z.isFinite,(scale ?? self.scale).isFinite else {return}
        self.x=max(-Self.edge,min(Self.edge,x));self.z=max(-Self.edge,min(Self.edge,z))
        if let scale {self.scale=min(Self.range.upperBound,max(Self.range.lowerBound,scale))}
        threeD = threeD ? self.scale<0.65:self.scale<=0.45
    }
    mutating func turn(to angle:Double) {
        if angle.isFinite {yaw=angle.remainder(dividingBy:360)}
    }
    func ground(_ point:CGPoint) -> CGPoint {
        let a=(threeD ? yaw:0)*Double.pi/180
        let dx=Double(point.x)*scale, dz=Double(point.y)*scale/sin(pitch*Double.pi/180)
        return CGPoint(x:x+dx*cos(a)-dz*sin(a),y:z+dx*sin(a)+dz*cos(a))
    }
    func offset(of world:CGPoint) -> CGPoint {
        let a=(threeD ? yaw:0)*Double.pi/180
        let dx=Double(world.x)-x,dz=Double(world.y)-z
        return CGPoint(x:(dx*cos(a)+dz*sin(a))/scale,
                       y:(dz*cos(a)-dx*sin(a))*sin(pitch*Double.pi/180)/scale)
    }
    mutating func pan(_ delta:CGPoint) {
        let p=ground(CGPoint(x:-delta.x,y:-delta.y))
        move(p.x,p.y)
    }
    mutating func zoom(steps:Double,at point:CGPoint = .zero) {
        guard steps.isFinite else {return}
        zoom(to:scale*pow(Self.step,-max(-30,min(30,steps))),at:point)
    }
    mutating func zoom(to value:Double,at point:CGPoint = .zero) {
        guard value.isFinite,point.x.isFinite,point.y.isFinite else {return}
        let before=ground(point)
        move(x,z,scale:value)
        let after=ground(point)
        move(x+(before.x-after.x),z+(before.y-after.y))
    }
}

/// One renderer connection per open map. Only map operations are accepted
/// on this private pipe. Never share it with a sign-in or launch request.
final class MapSession: @unchecked Sendable {
    private let queue=DispatchQueue(label:"org.pcllf.map.render",qos:.userInitiated)
    private let state=NSLock()
    private var stopped=false
    private var child:ChildExit?
    // The pipe is used exclusively on the serial worker queue.
    private var channel:Channel?
    private final class Channel {
        let exit=ChildExit()
        let input=Pipe(),output=Pipe()
        let process=Process()
        init() throws {
            let host=CoreBridge.binary
            guard fs.isExecutableFile(atPath:host.path),!host.isLink else {throw Issue("找不到地图核心。")}
            process.executableURL=host
            process.arguments=["mapSession"]
            _=fcntl(input.fileHandleForWriting.fileDescriptor,F_SETNOSIGPIPE,1)
            process.standardInput=input
            process.standardOutput=output
            process.standardError=FileHandle.nullDevice
            process.environment=["PATH":"/usr/bin:/bin","HOME":fs.homeDirectoryForCurrentUser.path,
                                 "TMPDIR":fs.temporaryDirectory.path,"LANG":"zh_CN.UTF-8","DOTNET_EnableDiagnostics":"0",
                                 "DOTNET_MULTILEVEL_LOOKUP":"0","DOTNET_CLI_TELEMETRY_OPTOUT":"1"]
            try exit.start(process)
        }
        deinit {
            try? input.fileHandleForWriting.close()
            try? output.fileHandleForReading.close()
            exit.cancel()
        }
        func send(_ bytes:Data) throws -> Data {
            let watchdog=DispatchWorkItem { [weak exit] in exit?.cancel() }
            DispatchQueue.global(qos:.utility).asyncAfter(deadline:.now()+35,execute:watchdog)
            defer {watchdog.cancel()}
            try input.fileHandleForWriting.write(contentsOf:bytes)
            var result=Data()
            // There is no EOF between frames. A short pipe read may be the
            // whole remainder of the current line, even when the host is alive.
            let fd=output.fileHandleForReading.fileDescriptor
            var part=[UInt8](repeating:0,count:65536)
            while true {
                let count=part.withUnsafeMutableBytes {Darwin.read(fd,$0.baseAddress,$0.count)}
                if count<0 && errno==EINTR {continue}
                guard count>0 else {break}
                guard result.count+count<=16*1024*1024 else {throw Issue("地图数据过大。")}
                result.append(part,count:count)
                if part[count-1]==10 {return result}
            }
            throw Issue("地图核心已停止，请刷新重试。")
        }
    }
    private final class Ticket: @unchecked Sendable {
        private let lock=NSLock()
        private var cancelled=false
        func cancel(){lock.lock();cancelled=true;lock.unlock()}
        func check() throws {
            lock.lock();defer {lock.unlock()}
            if cancelled {throw CancellationError()}
        }
    }
    func stop() {
        state.lock()
        stopped=true
        let running=child
        state.unlock()
        running?.cancel()
    }
    deinit {stop()}
    private func open() throws -> Channel {
        state.lock()
        defer {state.unlock()}
        if stopped {throw CancellationError()}
        if let channel,channel.process.isRunning {return channel}
        let new=try Channel()
        channel=new
        child=new.exit
        return new
    }
    private func request(_ bytes:Data,_ ticket:Ticket) throws -> ExplorerFrame {
        try ticket.check()
        let reply:Data
        do {reply=try open().send(bytes)}
        catch {channel=nil;throw error}
        try ticket.check()
        let json=try parseObject(reply)
        guard json.flag("ok") else {throw Issue(json.str("error").word ?? "无法生成地图。")}
        return try ExplorerFrame(json.obj("value"))
    }
    func render(_ args:Object) async throws -> ExplorerFrame {
        try Task.checkCancellation()
        var data=try JSONSerialization.data(withJSONObject:args,options:.withoutEscapingSlashes)
        guard data.count<262144 else {throw Issue("地图参数过长。")}
        data.append(10)
        let bytes=data,ticket=Ticket()
        // A cancelled queued frame is skipped. Finish reading an in-flight
        // response to preserve framing, then discard it without repainting.
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                queue.async { [self] in
                    continuation.resume(with:Result {try request(bytes,ticket)})
                }
            }
        } onCancel: {ticket.cancel()}
    }
}

struct ExplorerFrame {
    let image:CGImage
    let center:CGPoint
    let pixelScale:Double
    let camera:ExplorerCamera
    let values:Object
    init(_ data:Object) throws {
        guard let x=data["x"] as? Double,let z=data["z"] as? Double,
              let cx=data["centerX"] as? Double,let cz=data["centerZ"] as? Double,
              let scale=data["scale"] as? Double,let unit=data["pixelScale"] as? Double,
              scale.isFinite,unit.isFinite,unit>0,cx.isFinite,cz.isFinite,x.isFinite,z.isFinite
        else {throw Issue("地图位置数据无效。")}
        var position=ExplorerCamera()
        if data.flag("threeD"){position.move(x,z,scale:0.45)}
        position.move(x,z,scale:scale)
        position.turn(to:data["yaw"] as? Double ?? 0)
        image=try LFFrame.read(data)
        camera=position
        center=CGPoint(x:cx,y:cz)
        pixelScale=unit
        var meta=data
        meta.removeValue(forKey:"pixels")
        values=meta
    }
}
