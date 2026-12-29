// SPDX-License-Identifier: MPL-2.0
import Foundation
import Security
import SwiftUI

// Use the same environment override as LF. Raw keys stay out of preferences,
// the app bundle, process arguments, telemetry and public project models.
enum CurseAccess {
    private static let variable = "PCL_CURSEFORGE_API_KEY"
    static var override:String? {
        guard let key = ProcessInfo.processInfo.environment[variable], !key.isEmpty else {return nil}
        return key
    }

    static func attach(to input:inout Parameters) throws {
        try attach(to:&input,using:{try override ?? read()})
    }

    static func attach(to input:inout Parameters,using lookup:() throws -> String?) throws {
        let required = (input["source"] as? String) == "curseforge" ||
            (input["project"] as? String)?.hasPrefix("cf:") == true ||
            (input["cursePack"] as? Bool) == true
        guard required || input["useCurseForge"] as? Bool == true else {return}
        let key = required ? try lookup() : try? lookup()
        if let key {input["curseForgeKey"] = key}
        else if required {throw WorkbenchError("请先在「设置 → 下载与资源」配置 CurseForge API Key。")}
    }

    private static var query:[String:Any] {
        [kSecClass as String:kSecClassGenericPassword,
         kSecAttrService as String:"org.pcllf.workbench.macos.curseforge",
         kSecAttrAccount as String:"api-key"]
    }
    private static func read() throws -> String? {
        var q = query
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var value:CFTypeRef?
        let status = SecItemCopyMatching(q as CFDictionary,&value)
        if status == errSecItemNotFound {return nil}
        guard status == errSecSuccess,let data = value as? Data,
              let text = String(data:data,encoding:.utf8), !text.isEmpty else {
            throw WorkbenchError("无法读取 CurseForge 凭据，请检查钥匙串。")
        }
        return text
    }
    static func stored() -> Bool {
        var q = query
        q[kSecReturnAttributes as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var attributes:CFTypeRef?
        return SecItemCopyMatching(q as CFDictionary,&attributes) == errSecSuccess
    }
    static func save(_ value:String) throws {
        let key = value.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !key.isEmpty,key.utf8.count <= 512,key.utf8.allSatisfy({(33...126).contains($0)}) else {
            throw WorkbenchError("API Key 格式无效。")
        }
        let change = [kSecValueData as String:Data(key.utf8)]
        var status = SecItemUpdate(query as CFDictionary,change as CFDictionary)
        if status == errSecItemNotFound {
            var item = query
            item[kSecValueData as String] = Data(key.utf8)
            item[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            status = SecItemAdd(item as CFDictionary,nil)
        }
        guard status == errSecSuccess else {throw WorkbenchError("无法保存到钥匙串。")}
    }
    static func remove() throws {
        let status = SecItemDelete(query as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else {throw WorkbenchError("无法从钥匙串移除。")}
    }
}

struct CurseForgeSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var key = ""
    @State private var present = false
    @State private var removing = false
    var body:some View {
        Surface(title:"CurseForge") {
            Setting(title:"API Key",note:CurseAccess.override != nil ? "已从环境变量读取。" : present ? "已保存在本机钥匙串。":"请填写你获授权的应用密钥。") {
                Link("申请密钥",destination:URL(string:"https://console.curseforge.com/")!)
                if present {Action(title:"移除",tone:.danger){removing=true}}
            }
            if CurseAccess.override == nil {
                HStack {
                    SecureField("CurseForge API Key",text:$key).glassInput()
                    Action(title:present ? "替换":"保存",prominent:true) {
                        do {
                            try CurseAccess.save(key)
                            present=true
                            key=""
                            store.show("已保存 CurseForge 凭据。")
                        } catch {store.failure=Message(text:error.localizedDescription)}
                    }.disabled(key.isEmpty)
                }
            }
            Text("在资源中心的筛选设置中选择 CurseForge。部分作者限制第三方分发，此时请使用项目官网。")
                .font(.callout).opacity(0.8).fixedSize(horizontal:false,vertical:true)
        }.disabled(store.preview)
        .onAppear {if !store.preview {present = CurseAccess.stored()}}
        .alert("从本机钥匙串移除 CurseForge 密钥？",isPresented:$removing) {
            Button("移除",role:.destructive) {
                do {try CurseAccess.remove();present=false;key=""}
                catch {store.failure=Message(text:error.localizedDescription)}
            }
            Button("取消",role:.cancel){}
        }
    }
}

// Numeric category identifiers from the WPF ResourceBrowserCatalog.
extension ContentType {
    var curseTags:[(String,String)] {
        switch self {
        case .mod:return [("406","世界元素"), ("407","生物群系"), ("410","维度"), ("408","矿物与资源"), ("409","天然结构"), ("412","科技"), ("415","管道与物流"), ("4843","自动化"), ("417","能源"), ("4558","红石"), ("436","食物与烹饪"), ("416","农业"), ("414","运输"), ("420","仓储"), ("419","魔法"), ("422","冒险"), ("424","装饰"), ("411","生物"), ("5191","实用"), ("434","装备与工具"), ("9026","创造模式"), ("6814","性能优化"), ("423","信息显示"), ("435","服务器"), ("421","支持库")]
        case .modpack:return [("4484","多人"), ("4479","硬核"), ("4483","战斗"), ("4478","任务"), ("4472","科技"), ("4473","魔法"), ("4475","冒险"), ("4476","探索"), ("4477","小游戏"), ("4474","科幻"), ("4736","空岛"), ("5128","原版改良"), ("4487","FTB"), ("4480","基于地图"), ("4481","轻量整合"), ("4482","大型整合")]
        case .datapack:return [("6951","科技"), ("6952","魔法"), ("6948","冒险"), ("6949","幻想"), ("6953","实用"), ("6950","支持库"), ("6946","Mod 相关")]
        case .shader:return [("6555","原版风"), ("6554","幻想风"), ("6553","写实风")]
        case .pack:return [("403","原版风"), ("400","写实风"), ("401","现代风"), ("402","中世纪"), ("399","蒸汽朋克"), ("5244","含字体"), ("404","动态效果"), ("4465","兼容 Mod"), ("393","16x"), ("394","32x"), ("395","64x"), ("396","128x"), ("397","256x"), ("398","512x 或更高")]
        default:return []
        }
    }
}
