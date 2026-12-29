// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import Darwin
import IOKit

struct GameLogMeters {
    struct History {
        var value = "—"
        var points:[Double] = []
        mutating func append(_ percent:Double?,label:String? = nil) {
            guard let percent else {value = "—";points.removeAll();return}
            let clamped = min(100,max(0,percent))
            value = label ?? String(format:clamped < 9.95 ? "%.1f%%":"%.0f%%",clamped)
            points.append(clamped / 100)
            if points.count > 40 {points.removeFirst(points.count-40)}
        }
    }
    var cpu = History(),gpu = History(),memory = History()
    private var pid:Int32?
    private var previous:(ticks:UInt64,cpu:UInt64)?

    mutating func sample(_ id:Int32) {
        if pid != id {self = GameLogMeters();pid = id}
        var task = proc_taskinfo()
        let size = Int32(MemoryLayout.size(ofValue:task))
        guard id > 0,proc_pidinfo(id,PROC_PIDTASKINFO,0,&task,size) == size else {
            self = GameLogMeters()
            return
        }
        // proc_taskinfo and mach_absolute_time use the same mach timebase.
        // Normalize by the number of CPUs, matching GameResourceMonitor.
        let now = mach_absolute_time()
        let used = task.pti_total_user + task.pti_total_system
        if let previous,used >= previous.cpu,now > previous.ticks {
            cpu.append(Double(used-previous.cpu)*100/Double(now-previous.ticks)/Double(max(1,ProcessInfo.processInfo.activeProcessorCount)))
        }
        previous = (now,used)
        let bytes = Double(task.pti_resident_size)
        let label = bytes >= 1073741824 ? String(format:"%.2f GB",bytes/1073741824):String(format:"%.0f MB",bytes/1048576)
        memory.append(bytes*100/Double(ProcessInfo.processInfo.physicalMemory),label:label)
        gpu.append(Self.systemGPU())
    }

    // This counter is device-wide. Never report it as JVM-specific usage.
    private static func systemGPU()->Double? {
        let service = IOServiceGetMatchingService(kIOMainPortDefault,IOServiceMatching("IOAccelerator"))
        guard service != 0 else {return nil}
        defer {IOObjectRelease(service)}
        let counters = IORegistryEntryCreateCFProperty(service,"PerformanceStatistics" as CFString,kCFAllocatorDefault,0)?.takeRetainedValue()
        guard let data = counters as? [String:Any],let number = data["Device Utilization %"] as? NSNumber,
              (0...100).contains(number.doubleValue) else {return nil}
        return number.doubleValue
    }
}

struct GameLogMeter:View {
    @Environment(\.workbench) private var style
    let name:String
    let data:GameLogMeters.History
    let tint:Color
    var body:some View {
        GeometryReader {size in
            HStack(spacing:8) {
                VStack(alignment:.leading,spacing:1) {
                    Text(NativeText.localized(name)).font(.system(size:11,weight:.semibold)).opacity(0.78)
                        .lineLimit(1).minimumScaleFactor(0.8)
                    Text(data.value).font(.system(size:15,weight:.semibold)).monospacedDigit()
                        .lineLimit(1).minimumScaleFactor(0.74)
                }.frame(minWidth:60,alignment:.leading)
                if size.size.width >= (NativeText.active == "en" ? 166:154) {
                    Canvas {ctx,size in
                        guard data.points.count >= 2 else {return}
                        let dx = size.width/39
                        let x = size.width - dx*CGFloat(data.points.count-1)
                        var plot = Path()
                        for (i,value) in data.points.enumerated() {
                            let point = CGPoint(x:x+CGFloat(i)*dx,y:1+(size.height-2)*(1-value))
                            if i == 0 {plot.move(to:point)} else {plot.addLine(to:point)}
                        }
                        ctx.stroke(plot,with:.color(tint),style:StrokeStyle(lineWidth:1.5,lineJoin:.round))
                        plot.addLine(to:.init(x:size.width,y:size.height))
                        plot.addLine(to:.init(x:x,y:size.height))
                        plot.closeSubpath()
                        ctx.fill(plot,with:.color(tint.opacity(0.18)))
                    }.frame(width:64,height:26)
                }
            }.padding(.horizontal,10).frame(maxWidth:.infinity,maxHeight:.infinity,alignment:.leading)
        }.frame(height:42).logField(style,radius:10)
    }
}
