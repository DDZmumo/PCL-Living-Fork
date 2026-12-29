// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct DependencyAutoFill:View {
    @EnvironmentObject var store:WorkbenchStore
    @State private var confirm = false
    var body:some View {
        Toggle("自动补全依赖",isOn:Binding(get:{store.settings.fillDependencies == true},set:{on in
            if on {confirm = true} else {store.settings.fillDependencies = false}
        }))
        .alert("允许启动前自动补全依赖？",isPresented:$confirm) {
            Button("取消",role:.cancel){}
            Button("允许"){store.settings.fillDependencies = true}
        } message:{
            Text("启动前会向 Modrinth 和已配置的 CurseForge 查询模组文件指纹，并下载、校验和安装必需的第三方模组。只在信任这些来源时开启。")
        }
    }
}
