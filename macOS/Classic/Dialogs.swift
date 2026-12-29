// SPDX-License-Identifier: MPL-2.0
import SwiftUI
struct InstallSheet:View {
    @EnvironmentObject var model:Desk
    let plan:ContentPlan
    var body:some View {
        let p = Palette(light:model.isLight)
        VStack(alignment:.leading,spacing:16) {
            Text("确认安装").font(.system(size:17,weight:.semibold))
            Text(plan.target.name + " · " + plan.kind.rawValue + " · " + formatBytes(plan.bytes))
            ScrollView {
                VStack(alignment:.leading,spacing:8) {
                    ForEach(plan.changes){ row in
                        HStack {
                            Image(systemName:row.previous == nil ? "plus.circle" : "arrow.up.circle").foregroundStyle(p.tint)
                            VStack(alignment:.leading,spacing:5) {
                                Text(row.package.name).font(.system(size:13,weight:.medium)).lineLimit(2)
                                if let old = row.previous {Text("替换 "+old.file.leaf).font(.caption).foregroundStyle(p.muted).lineLimit(1)}
                            }
                            Spacer()
                            Text(formatBytes(Int64(row.package.size))).font(.caption).foregroundStyle(p.muted)
                        }.padding(11).tile(p)
                    }
                    ForEach(plan.warnings,id:\.self){ warning in Text(warning).font(.caption).foregroundStyle(p.warning) }
                }.padding(1)
            }.frame(maxHeight:245)
            Text("文件来自 Modrinth，安装前会校验 SHA-512。模组可以执行代码，请只安装信任的项目。替换的旧版保存在备份目录。")
                .font(.callout).foregroundStyle(p.muted).fixedSize(horizontal:false,vertical:true)
            HStack{
                Spacer()
                ActionButton("取消"){model.dialog = nil}.keyboardShortcut(.cancelAction)
                ActionButton("确认安装","arrow.down.to.line",primary:true){model.dialog = nil;model.applyPlan(plan)}
            }
        }.padding(24).frame(width:535).foregroundStyle(p.title)
    }
}
struct RenameSheet:View {
    @EnvironmentObject var model:Desk
    let item:Resource
    @State var text:String
    init(item:Resource){ self.item = item;_text = State(initialValue:item.file.leaf) }
    var body:some View {
        VStack(alignment:.leading,spacing:15) {
            Text("重命名\(item.kind.rawValue)").font(.title2.bold())
            TextField("文件名称",text:$text).textFieldStyle(.roundedBorder)
            Text("保留扩展名，更新锁会随文件名一起迁移。").font(.caption)
            HStack{
                Spacer()
                ActionButton("取消"){model.dialog = nil}.keyboardShortcut(.cancelAction)
                ActionButton("保存",primary:true){model.dialog = nil;model.rename(item,name:text)}.keyboardShortcut(.defaultAction)
            }
        }.padding(24).frame(width:440)
    }
}


struct PackSheet:View {
    @EnvironmentObject var model:Desk
    let pack:PackPreview
    var body:some View {
        let p = Palette(light:model.isLight)
        VStack(alignment:.leading,spacing:16) {
            Text("导入整合包").font(.system(size:17,weight:.semibold))
            Text("Modrinth · " + pack.base + " · " + pack.loader.rawValue + " " + pack.loaderVersion)
            VStack(alignment:.leading,spacing:10) {
                Text(pack.name).font(.title3.weight(.semibold)).lineLimit(2)
                Text("版本 \(pack.version)  ·  \(pack.downloads.count) 个下载  ·  \(pack.overrides.count) 个覆盖文件").font(.callout)
                Text("资源下载约 \(formatBytes(pack.downloads.reduce(0){$0 + Int64($1.bytes)}))，不含游戏与 Java。跳过 \(pack.optional) 个可选客户端文件。").foregroundStyle(p.muted).font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
            }.padding(16).frame(maxWidth:.infinity,alignment:.leading).tile(p)
            Text("将创建独立实例。包内的模组和脚本可执行代码，请只导入可信来源的文件。继续前请阅读 Minecraft 最终用户许可协议。").fixedSize(horizontal:false,vertical:true)
            HStack{
                Button("查看许可协议 ↗"){model.openLink("https://www.minecraft.net/zh-hans/eula")}.buttonStyle(.plain).foregroundStyle(p.tint)
                Spacer()
                ActionButton("取消"){model.dialog = nil}.keyboardShortcut(.cancelAction)
                ActionButton("安装","arrow.down.to.line",primary:true){model.dialog = nil;model.installPack(pack)}
            }
        }.font(.system(size:13)).lineSpacing(3).padding(24).frame(width:525).foregroundStyle(p.title)
    }
}

