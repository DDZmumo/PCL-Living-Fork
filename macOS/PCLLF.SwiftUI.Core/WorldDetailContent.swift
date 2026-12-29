// SPDX-License-Identifier: MPL-2.0
import SwiftUI

extension Details.World {
    var summary: String {
        let day = metadata?.day.map { "第 \($0) 天" }
        return [metadata?.mode, metadata?.difficulty, day, played, seed.isEmpty ? nil : "种子 "+seed]
            .compactMap { $0 }.filter { !$0.isEmpty }.joined(separator:" · ")
    }

    struct Field: Identifiable {
        let id, value: String
        let copy: String?
    }

    var fields: [Field] {
        var result = [Field]()
        func add(_ label: String, _ value: String?, copy: String? = nil) {
            guard let value, !value.isEmpty else {return}
            result.append(.init(id:label, value:value, copy:copy))
        }
        func coordinates(_ value: String?, _ dimension: String?) -> String? {
            guard let value else {return nil}
            guard let dimension, !dimension.isEmpty else {return value}
            return dimension+" · "+value
        }
        let data = metadata
        add("存档文件夹", id)
        if !version.isEmpty {add("游戏版本", version + (data?.snapshot == true ? "（快照）" : ""))}
        add("最后游玩", played)
        add("游戏模式", data?.mode)
        add("难度", data?.difficulty)
        add("游戏日", data?.day.map { "第 \($0) 天" })
        add("世界种子", seed, copy:seed)
        add("世界出生点", coordinates(data?.spawn,data?.spawnDimension), copy:data?.spawn)
        add("玩家位置 X/Z", coordinates(data?.player,data?.playerDimension), copy:data?.player)
        add("极限模式", data?.hardcore.map { $0 ? "开启" : "关闭" })
        add("允许作弊", data?.commands.map { $0 ? "开启" : "关闭" })
        add("模组环境记录", data?.modded.map { $0 ? "使用过" : "未标记" })
        add("已启用数据包", data?.packs.map { "\($0) 个" })
        add("世界累计刻数", data?.ticks.map(String.init))
        add("数据版本", data?.dataVersion.map(String.init))
        add("位置", folder, copy:folder)
        return result
    }
}

struct WorldDetailContent: View {
    let world: Details.World
    @State private var copied: String?

    var body: some View {
        let fields = world.fields
        VStack(alignment:.leading, spacing:8) {
            if world.metadata == nil && world.folder != nil {
                Label("无法读取 level.dat，存档可能正在写入或格式不受支持。",systemImage:"exclamationmark.triangle")
                    .font(.callout).fixedSize(horizontal:false,vertical:true)
            }
            ForEach(fields) { field in
                HStack(alignment:.firstTextBaseline,spacing:8) {
                    Text(NativeText.localized(field.id)).foregroundStyle(.secondary).frame(width:NativeText.active == "en" ? 125:88,alignment:.leading)
                    Text(["存档文件夹","位置","游戏版本","世界种子"].contains(field.id) ? field.value:NativeText.message(field.value)).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                        .frame(maxWidth:.infinity,alignment:.leading)
                    if let value = field.copy {
                        IconAction(symbol:copied == field.id ? "checkmark":"doc.on.doc",
                                   help:NativeText.localized("复制 ")+NativeText.localized(field.id),size:22) {copyText(value);copied = field.id}
                    }
                }.font(.system(size:13))
            }
        }.id(world.id)
    }
}
