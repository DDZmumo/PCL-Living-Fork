// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct LogCards:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var report:RunReport?
    @State private var problem:String?
    @State private var refresh = 0
    @State private var pulse = false
    @State private var expanded = false

    private var run:GameRunRecord? {store.lastRun}
    private var active:Bool {store.running != nil && run?.interrupted != true && run?.ended == nil}
    private var outcome:(text:String,color:Color,symbol:String) {
        guard let run else {return ("暂无记录",.gray,"minus")}
        if run.interrupted {return ("状态未知",.gray,"questionmark")}
        if run.manuallyStopped {return (run.reachedWindow ? "手动结束":"启动已取消",.orange,"stop.fill")}
        if run.crashed {return ("游戏崩溃",.red,"xmark")}
        if run.ended != nil || store.launchFailed {
            guard let code = run.code else {return ("启动失败",.orange,"exclamationmark")}
            return code == 0 && run.reachedWindow ? ("正常关闭",.green,"checkmark"):
                (run.reachedWindow ? "非正常关闭":"启动失败",.orange,"exclamationmark")
        }
        return (active && run.reachedWindow ? "正在运行":"正在启动",.blue,"play.fill")
    }
    private var summary:String {
        guard let run else {return ""}
        if run.interrupted {return "启动器未能记录上次游戏如何结束。"}
        if run.manuallyStopped {return run.reachedWindow ? "游戏已被手动结束。":"启动已取消。"}
        let reportFound = report?.files.contains{$0.kind == "崩溃报告" || $0.kind == "JVM 错误"} == true
        if run.crashed {
            if reportFound {return "已找到崩溃报告或 JVM 错误日志。"}
            return report?.files.isEmpty == false ? "未生成独立崩溃报告，已检查本次游戏日志和输出。":"未找到本次游戏的崩溃报告。"
        }
        if run.ended == nil && !store.launchFailed {
            return active && run.reachedWindow ? "游戏正在运行，日志仍在更新。":"正在准备游戏，请在游戏日志中查看实时输出。"
        }
        if !run.reachedWindow || store.launchFailed {return "游戏未能完成启动。请检查本次启动输出。"}
        return run.code == 0 ? "游戏已正常关闭。":"游戏意外结束，请检查本次运行的日志。"
    }
    private var tone:Color {outcome.color}
    private var key:String {"\(run?.started.timeIntervalSince1970 ?? 0)-\(run?.ended?.timeIntervalSince1970 ?? 0)-\(active)-\(refresh)"}
    private static func stamp(_ date:Date)->String {
        let when = date.formatted(date:.omitted,time:.shortened)
        if Calendar.current.isDateInToday(date) {return NativeText.localized("今天 ")+when}
        if Calendar.current.isDateInYesterday(date) {return NativeText.localized("昨天 ")+when}
        return date.formatted(date:.abbreviated,time:.shortened)
    }
    private static func size(_ bytes:Int64)->String {
        ByteCountFormatter.string(fromByteCount:bytes,countStyle:.file)
    }
    private func chip(_ label:String,color:Color)->some View {
        Text(NativeText.message(label)).font(.system(size:11.5,weight:.medium)).lineLimit(1)
            .padding(.horizontal,9).padding(.vertical,4).background(color.opacity(0.16),in:Capsule())
    }
    private var header:some View {
        HStack(spacing:16) {
            ZStack {
                Circle().fill(tone.opacity(0.18)).scaleEffect(pulse ? 1.14:1)
                Circle().fill(tone.gradient).frame(width:44,height:44)
                Image(systemName:outcome.symbol).font(.system(size:17,weight:.semibold)).foregroundStyle(.white)
            }.frame(width:58,height:58).task(id:style.motion && active) {
                if !style.motion || !active {pulse = false;return}
                withAnimation(.easeInOut(duration:1.4).repeatForever(autoreverses:true)) {pulse = true}
            }
            VStack(alignment:.leading,spacing:1) {
                Text("上一次游戏运行").font(.system(size:12)).opacity(0.82)
                Text(NativeText.localized(outcome.text)).font(.system(size:20,weight:.semibold))
                Text(run.map{$0.id == $0.version ? $0.id:$0.id+" · "+$0.version} ?? NativeText.localized("启动一次游戏后，这里会记录它的结局与日志。"))
                    .font(.system(size:12.5)).opacity(0.82).lineLimit(2)
            }
            Spacer(minLength:0)
            if let run,!run.interrupted {
                TimelineView(.periodic(from:.now,by:1)) {context in
                    let s = max(1,Int((run.ended ?? context.date).timeIntervalSince(run.started)))
                    chip(s < 60 ? "\(s) 秒":s < 3600 ? "\(s/60) 分钟":"\(s/3600) 小时 \(s/60%60) 分钟",color:tone)
                }.fixedSize()
            }
        }
    }
    private func stamp(_ title:String,_ value:String,align:HorizontalAlignment = .leading)->some View {
        VStack(alignment:align,spacing:2) {
            Text(NativeText.localized(title)).font(.system(size:11)).opacity(0.82)
            Text(value).font(.system(size:13,weight:.semibold))
        }
    }
    private var dot:some View {
        Circle().fill(tone).frame(width:10,height:10).overlay(Circle().strokeBorder(.white.opacity(0.35),lineWidth:1.5))
    }
    private func timeline(_ run:GameRunRecord)->some View {
        HStack(spacing:14) {
            stamp("启动",Self.stamp(run.started))
            Capsule().fill(LinearGradient(colors:[tone.opacity(0.59),tone.opacity(run.ended == nil ? 0.08:0.59)],
                startPoint:.leading,endPoint:.trailing)).frame(height:2)
                .overlay(alignment:.leading) {dot}
                .overlay(alignment:.trailing) {if run.ended != nil {dot}}
            stamp(run.interrupted ? "结束":run.ended == nil ? (active ? "仍在运行":"准备中"):"结束",
                  run.ended.map(Self.stamp) ?? (run.interrupted ? "未记录":"—"),align:.trailing)
            if let code = run.code {chip("退出码 \(code)",color:code == 0 ? style.ink:tone)}
        }
    }
    private func list(_ files:[RunReport.File])->some View {
        VStack(alignment:.leading,spacing:0) {
            ForEach(files.prefix(expanded ? files.count:5)) {file in
                let severity = file.kind.contains("崩溃") || file.kind.contains("错误")
                HStack(spacing:6) {
                    chip(file.kind,color:severity ? .red:file.kind == "本次输出" ? .blue:style.ink)
                        .frame(width:84,alignment:.leading)
                    Text((file.name as NSString).lastPathComponent).font(.system(size:13)).lineLimit(1).truncationMode(.middle)
                        .help(file.name)
                    Spacer(minLength:4)
                    Text(Self.size(file.size)+" · "+Self.stamp(file.time)).font(.system(size:12)).opacity(0.82).lineLimit(1)
                }.padding(.horizontal,8).padding(.vertical,6)
            }
            if files.count > 5 {
                Action(title:expanded ? "收起":"展开其余 \(files.count-5) 个文件") {
                    withAnimation(style.spring){expanded.toggle()}
                }.padding(6)
            }
        }.padding(4).background(style.ink.opacity(0.055),in:RoundedRectangle(cornerRadius:10))
            .overlay(RoundedRectangle(cornerRadius:10).strokeBorder(style.border))
    }

    private var game:some View {
        VStack(alignment:.leading,spacing:16) {
            header
            if let run {
                Text(NativeText.localized(summary)).fixedSize(horizontal:false,vertical:true)
                timeline(run)
                if let analysis = report?.analysis {
                    RunAnalysisCard(run:run,analysis:analysis)
                        .transition(style.motion ? .opacity.combined(with:.move(edge:.top)):.identity)
                } else if report == nil && problem == nil && run.needsDiagnostics {
                    ProgressView("正在分析本次运行的日志…").controlSize(.small)
                }
                if let files = report?.files,!files.isEmpty {list(files)}
                if let problem {Text(NativeText.message(problem)).font(.callout).foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)}
            }
            ViewThatFits(in:.horizontal) {
                HStack(spacing:8) {actions}.fixedSize()
                VStack(alignment:.leading,spacing:8) {actions}
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
    }
    @ViewBuilder private var actions:some View {
        Action(title:"导出游戏日志",prominent:true) {store.exportLogArchive(game:true)}
            .disabled(store.preview || store.exportingLog || run == nil || (store.output.isEmpty && report?.files.isEmpty != false))
        Action(title:"打开日志文件夹") {
            guard let path = report?.logs,NSWorkspace.shared.open(URL(fileURLWithPath:path)) else {
                store.show("日志文件夹不可用，请刷新后重试。");return
            }
        }.disabled(report?.logs == nil)
        Action(title:"游戏日志") {store.openGameLog()}.disabled(store.output.isEmpty && !active)
        IconAction(symbol:"arrow.clockwise",help:"刷新文件信息"){refresh += 1}.disabled(run == nil)
    }

    var body:some View {
        game.task(id:key) {
            problem = nil
            report = nil
            expanded = false
            guard let run,!store.preview else {return}
            repeat {
                do {
                    let value = try await RunReport.read(run:run,lines:store.output,export:false)
                    guard !Task.isCancelled else {return}
                    withAnimation(value.analysis == nil ? nil:style.fade) {report = value}
                    problem = value.skipped == 0 ? nil:"部分游戏文件无法读取，仍可导出保留的游戏输出。"
                } catch is CancellationError {return}
                catch {problem = error.localizedDescription}
                guard active else {return}
                try? await Task.sleep(for:.seconds(5))
            } while !Task.isCancelled
        }
        VStack(alignment:.leading,spacing:14) {
            HStack(spacing:14) {
                Image(systemName:"doc.text").font(.system(size:22)).frame(width:44,height:44)
                    .background(style.selection,in:RoundedRectangle(cornerRadius:12))
                VStack(alignment:.leading,spacing:3) {
                    Text("PCLLF 启动器日志").font(.system(size:16,weight:.semibold))
                    Text("本次运行的任务记录 · \(store.taskHistory.count) 条").font(.system(size:12.5)).opacity(0.82)
                }
            }
            Text("导出时会隐藏常见凭据和用户路径。分享前请检查聊天、服务器地址及其他隐私信息。")
                .font(.system(size:12)).opacity(0.82).fixedSize(horizontal:false,vertical:true)
            if !store.taskHistory.isEmpty {
                list([.init(name:"启动器日志.log",kind:"启动器日志",
                            size:Int64(RunReport.bounded(store.taskHistory).utf8.count),modified:Int64(Date.now.timeIntervalSince1970*1000))])
            }
            HStack(spacing:8) {
                Action(title:"导出启动器日志",prominent:true){store.exportLogArchive(game:false)}
                    .disabled(store.taskHistory.isEmpty || store.exportingLog || store.preview)
                Action(title:"任务管理"){store.openTaskManager()}
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:14)
    }
}

private struct RunAnalysisCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let run:GameRunRecord
    let analysis:RunReport.Analysis
    @State private var expanded = false
    // A last-run record can belong to another external drive or to a deleted
    // instance. Never route its repair actions to an unrelated same-named one.
    private var available:Bool {
        run.folder.standardizedFileURL.path == store.folder(run.id).standardizedFileURL.path &&
            run.volume == store.settings.gameVolume && store.isShared(run.id) == (run.shared == true) &&
            store.scan.instances.contains{$0.id == run.id}
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            HStack(spacing:8) {
                Image(systemName:"stethoscope").foregroundStyle(.orange)
                Text("崩溃分析").font(.system(size:15,weight:.semibold))
                Spacer()
                IconAction(symbol:"sparkles",help:"在 LivingAgent 中预览诊断摘要") {
                    let notes = analysis.findings.map{$0.title+" · "+$0.suggestion}.joined(separator:"\n")
                    store.assistant.diagnose("请帮我分析本次 Minecraft "+run.version+" 崩溃的可能原因和排查顺序。\n"+notes)
                    if store.settings.assistant?.enabled == true {store.nav.visit(.home)}
                    else {store.nav.push(.tools(.assistant))}
                }.disabled(store.assistant.running)
                if available {
                    Action(title:"查看还原点",symbol:"clock.arrow.circlepath") {
                        store.nav.push(.instance(run.id,.history))
                    }
                }
            }
            ForEach(analysis.findings.indices,id:\.self) {index in
                let item = analysis.findings[index]
                VStack(alignment:.leading,spacing:6) {
                    Text(NativeText.localized(item.title)).font(.system(size:14,weight:.semibold))
                    Text(NativeText.localized(item.suggestion)).fixedSize(horizontal:false,vertical:true)
                    if !item.details.isEmpty {
                        Text(verbatim:item.details.joined(separator:"\n"))
                            .font(.system(size:12,design:.monospaced)).textSelection(.enabled)
                            .fixedSize(horizontal:false,vertical:true).padding(8)
                            .frame(maxWidth:.infinity,alignment:.leading)
                            .background(style.ink.opacity(0.06),in:RoundedRectangle(cornerRadius:7))
                    }
                    if available,let pane = item.pane {
                        Action(title:NativeText.format("查看{0}",NativeText.localized(pane.rawValue)),symbol:"arrow.right") {
                            store.nav.push(.instance(run.id,pane))
                        }
                    }
                }.font(.system(size:13))
            }
            if let warning = analysis.historyWarning {
                Text(NativeText.message(warning)).font(.caption).opacity(0.8)
            } else if let baseline = analysis.baseline {
                Divider()
                Text(NativeText.localized("对照最近正常运行的还原点 · ")+baseline).font(.system(size:13,weight:.medium))
                if analysis.changes.isEmpty {
                    Text("未发现已记录的环境变更。").font(.caption)
                } else {
                    Button {
                        withAnimation(style.spring) {expanded.toggle()}
                    } label:{
                        HStack(spacing:6) {
                            Image(systemName:"chevron.right").rotationEffect(.degrees(expanded ? 90:0))
                            Text(expanded ? "收起变更":"查看环境变更")
                            Text("仅供排查，文件变更不一定会导致崩溃。").opacity(0.8)
                        }.font(.system(size:12.5))
                    }.buttonStyle(Feedback())
                    if expanded {
                        Text(verbatim:analysis.changes.joined(separator:"\n"))
                            .font(.system(size:12)).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                            .transition(style.motion ? .opacity:.identity)
                    }
                }
            }
            if !available {
                Text("请切换回本次运行所在的游戏目录并重新扫描，才能打开对应的实例设置。")
                    .font(.caption).opacity(0.8)
            }
        }.padding(14).background(style.ink.opacity(0.05),in:RoundedRectangle(cornerRadius:11))
            .overlay(RoundedRectangle(cornerRadius:11).strokeBorder(style.border))
    }
}
