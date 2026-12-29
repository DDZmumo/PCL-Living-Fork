// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct InstanceLoginView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let item:Instance
    @State private var draft = 0
    private var pinned:String? {store.settings.overrides[store.key(item.id)]?.playerID}
    private var selected:GameAccount? {store.resolvePlayer(pinned ?? store.settings.playerID)}
    private var original:Int {pinned == nil ? 0:pinned?.hasPrefix("external:") == true ? 3:selected?.isDemo == true ? 2:1}
    private let methods = [
        ("保持默认","跟随启动器的登录方式。","arrow.triangle.2.circlepath"),
        ("正版登录","选择或登录 Microsoft 账号。","person.crop.circle"),
        ("离线登录","使用最近选择的离线角色。","person"),
        ("外置登录","选择皮肤站和游戏角色。","globe")
    ]
    private var note:String {
        switch draft {
        case 1:return "确定后选择正版账号，可直接使用已登录的账号。"
        case 2:return "确定后前往离线账号页，选择或创建角色。"
        case 3:return "确定后选择验证服务器和角色。外置登录不会自动获得正版游戏权限。"
        default:return "确定后跟随启动器的登录方式，不再单独固定。"
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:16) {
            HStack(spacing:14) {
                InstanceIcon(item:item,size:48)
                VStack(alignment:.leading,spacing:5) {
                    Text(item.id).font(.system(size:19,weight:.semibold)).lineLimit(1)
                    Text(item.localizedSubtitle).font(.system(size:12.5)).opacity(0.8)
                }
                Spacer()
                Text(draft != original ? "待确定":pinned == nil ? "跟随默认":"实例固定")
                    .font(.system(size:12,weight:.medium)).padding(.vertical,5).padding(.horizontal,10)
                    .background(style.selection,in:Capsule())
            }.padding(18).frosted(radius:14)
            Text("登录方式").font(.system(size:15,weight:.semibold)).padding(.horizontal,10).padding(.vertical,4)
                .background {CaptionFrost()}
            LazyVGrid(columns:[GridItem(.adaptive(minimum:260),spacing:10)],spacing:10) {
                ForEach(methods.indices,id:\.self) {i in
                    let method = methods[i]
                    RadioChoice(selection:$draft,value:i) {
                        HStack(spacing:12) {
                            LauncherGlyph(symbol:method.2,size:22).frame(width:40,height:40)
                                .background(style.selection,in:RoundedRectangle(cornerRadius:12))
                            VStack(alignment:.leading,spacing:4) {
                                Text(NativeText.localized(method.0)).font(.system(size:15,weight:.semibold))
                                Text(NativeText.localized(method.1)).font(.system(size:12)).fixedSize(horizontal:false,vertical:true).opacity(0.86)
                            }
                            Spacer(minLength:0)
                        }
                    }
                }
            }.animation(style.spring,value:draft)
            VStack(spacing:12) {
                if let selected {
                    HStack(spacing:10) {
                        PlayerHead(account:selected,size:32)
                        Text(selected.name).font(.system(size:14,weight:.semibold))
                        Spacer()
                        Action(title:selected.mode == .microsoft ? "选择账号":"选择角色",symbol:"person") {
                            store.openAccounts(selected.mode,for:item.id)
                        }
                    }
                    Divider()
                }
                HStack(spacing:12) {
                    Text(NativeText.localized(note)).font(.system(size:13)).fixedSize(horizontal:false,vertical:true)
                    Spacer()
                    Action(title:"确定",prominent:true) {
                        if draft == 0 {store.pinPlayer(nil,to:item.id);store.show("已恢复默认登录方式")}
                        else {store.openAccounts(AccountMode.allCases[draft-1],for:item.id)}
                    }.frame(minWidth:100)
                }
            }.padding(15).frosted()
        }.disabled(store.locked)
            .onAppear {draft = original}
            .onChange(of:pinned) {_ in draft = original}
    }
}
