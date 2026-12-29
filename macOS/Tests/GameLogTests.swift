// SPDX-License-Identifier: MPL-2.0
import AppKit

@MainActor enum GameLogTests {
    static func run() async throws {
        func check(_ ok:Bool,_ message:String) throws {
            if !ok {throw WorkbenchError("游戏日志检查失败 · "+message)}
        }
        var parser = GameLogParser()
        let rows = [
            "[PCL] 检查启动条件",
            "[08:12:02] [Render thread/INFO]: 加载资源",
            "[08:12:03.229] [main/WARN] [mixin/]: configuration",
            "[08:12:04] [main/FATAL]: 测试异常",
            "    at test.Main.method(Main.java:25)",
            "[08:12:05] 启动器",
            "Caused by: test.Exception",
            "2013-04-13 12:34:56 [FINE] [Minecraft-Client] Debug"
        ]
        parser.read(rows)
        try check(parser.lines.map(\.kind) == [.launcher,.info,.warning,.error,.error,.launcher,.error,.debug],"等级与续行")
        let warning = parser.lines[2]
        try check((warning.text as NSString).substring(from:warning.prefix) == "configuration","Forge 续行缩进")
        try check(warning.styled(dark:true,wrap:true).string == warning.text + "\n","保留原文")
        let first = GameLogKind.toggling(.warning,in:[])
        let multiple = GameLogKind.toggling(.error,in:first)
        try check(first == [.warning] && multiple == [.warning,.error],"首选和复选")
        try check(GameLogKind.toggling(.warning,in:first).isEmpty,"取消最后一项后恢复全部")
        let log = GameLogText.Console(frame:.init(x:0,y:0,width:520,height:220))
        func update(_ wrap:Bool) {
            log.update(GameLogText(lines:parser.lines,dark:true,wrap:wrap,follow:true))
        }
        update(false)
        let oldLength = rows[0].utf16.count+1
        log.editor.setSelectedRange(NSRange(location:oldLength,length:3))
        let newRows = Array(rows.dropFirst()) + ["more"]
        parser.read(newRows)
        update(false)
        try check(log.editor.selectedRange() == NSRange(location:0,length:3),"缓冲区滚动后保留选区")
        try check(log.editor.string == newRows.joined(separator:"\n") + "\n","输出与缓冲区一致")
        update(true)
        try check(!log.hasHorizontalScroller && log.editor.textContainer?.widthTracksTextView == true,"换行开关")
        let visible = parser.lines
        for middle in [1,2] {
            let narrowed = [visible[0],visible[middle],visible.last!]
            log.update(GameLogText(lines:narrowed,dark:true,wrap:true,follow:true))
            try check(log.editor.string == narrowed.map(\.text).joined(separator:"\n") + "\n","更改中间行的等级筛选")
        }
        let stream = (0..<200).map{"[12:34:56] [main/INFO]: #"+String($0)}
        parser.read(stream)
        update(true)
        try check(log.contentView.bounds.maxY >= log.editor.frame.height-5,"首次加载跟随最新日志")
        log.contentView.scroll(to:.zero)
        parser.read(stream+["another"])
        update(true)
        try check(log.contentView.bounds.minY < 1,"向上查看时暂停自动滚动")
        var meter = GameLogMeters()
        meter.sample(getpid())
        try await Task.sleep(for:.milliseconds(40))
        meter.sample(getpid())
        try check(meter.cpu.points.count == 1 && meter.memory.points.count == 2,"本机进程 CPU 与内存采样")
        meter.sample(-1)
        try check(meter.memory.points.isEmpty && meter.cpu.points.isEmpty,"进程退出时清空曲线")
        print("PASS game log filters, continuation lines, wrapping, selection and process meters")
    }
}
