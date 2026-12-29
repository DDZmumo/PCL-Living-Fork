// SPDX-License-Identifier: MPL-2.0
import Foundation

enum VersionDownloadChecks {
    static func run() throws {
        func check(_ condition:Bool,_ description:String)throws {
            guard condition else {throw WorkbenchError("版本下载测试失败 · "+description)}
        }
        let released = GameRelease(id:"1.21.4",type:"release",date:"2024-12-03")
        let newer = GameRelease(id:"25w02a",type:"snapshot",date:"2025-01-08")
        let older = GameRelease(id:"24w07a",type:"snapshot",date:"2024-02-15")
        let special = GameRelease(id:"24w14potato",type:"special",date:"2024-04-01")
        let ancient = GameRelease(id:"b1.8",type:"old_beta",date:"2011-09-14",canInstall:false)
        try check(GameRelease.pinned([newer,released,special,older]) == [released,newer],"正式版和更新的预览版")
        try check(GameRelease.pinned([released,special,older,ancient]) == [released],"略过较旧预览版")
        try check(ancient.icon == "CobbleStone" && special.icon == "GoldBlock","分类图标")
        let json = Data(#"{"id":"1.14_combat-3","type":"snapshot","date":"2019-01-01","wikiSlug":"Java版Combat_Test_3"}"#.utf8)
        let combat = try JSONDecoder().decode(GameRelease.self,from:json)
        try check(combat.wiki?.host == "zh.minecraft.wiki" && combat.wiki?.lastPathComponent == "Java版Combat_Test_3","使用共享核心的更新日志路径")
        try check(ancient.wiki == nil && GameRelease(id:"x",type:"",date:"",wikiSlug:"../external").wiki == nil,"缺失或不合法的更新日志路径不可打开")
        var choices = VersionOptions(game:released.id)
        choices.change(.forge,"52.1.3")
        try check(choices.name == "1.21.4-Forge_52.1.3","Forge 默认名称")
        choices.change(.fabric,"0.17.0+build.1")
        try check(choices.name == "1.21.4-Fabric 0.17.0","Fabric 默认名称")
        let api = ApiVersion(id:"abc123",version:"0.1.2+1.21.4",channel:"release",published:"")
        choices.chooseAPI(api,automatically:true)
        try check(choices.api?.title == "0.1.2","自动选用 Fabric API")
        choices.chooseAPI(nil)
        choices.chooseAPI(api,automatically:true)
        try check(choices.api == nil,"手动取消后不能重新自动选用")
        choices.chooseAPI(api)
        choices.name = "自定义 01"
        choices.nameEdited = true
        choices.change(.vanilla,"")
        try check(choices.api == nil && !choices.apiIsManual && choices.name == "自定义 01","清除组件与自定义名称")
        print("PASS WPF version groups, latest tiles, component selection and names")
    }
}
