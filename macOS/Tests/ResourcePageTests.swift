// SPDX-License-Identifier: MPL-2.0
import Foundation

enum ResourcePageTests {
    static func run() throws {
        func require(_ value:Bool,_ message:String) throws {
            if !value {throw WorkbenchError("资源页检查失败 · "+message)}
        }
        let project = Project(id:"demo",title:"Test",author:"fixture",summary:"",kind:"mod",downloads:400000)
        let file = ResourceRelease(id:"test",number:"2.0.0",channel:"release",games:["1.21.1","1.21.4"],
            loaders:["fabric"],date:"2025-01-31",size:11931,required:[.init(project:"support",revision:nil,file:nil)],file:"example.jar")
        let fabric = Instance(id:"Test",version:"1.21.1",loader:"Fabric 0.16.14",java:21,ready:true,needsJava:false,reason:"")
        let forge = Instance(id:"Test",version:"1.21.1",loader:"Forge 52.1.0",java:21,ready:true,needsJava:false,reason:"")
        try require(file.matches(fabric,kind:project.category),"兼容实例")
        try require(!file.matches(forge,kind:project.category),"不兼容加载器")
        try require(file.matches(version:"1.21.4",loader:"fabric",channel:""),"版本筛选")
        try require(!file.matches(version:"1.21.2",loader:"fabric",channel:""),"未声明的中间版本")
        try require(!file.matches(version:"",loader:"",channel:"alpha"),"发布类型筛选")
        try require(project.webURL?.absoluteString=="https://modrinth.com/mod/demo" && file.required.count == 1,"来源与依赖")
        try require(project.releaseURL(file.id)?.absoluteString=="https://modrinth.com/mod/demo/version/test","Modrinth 版本链接")
        let curse = Project(id:"cf:43210",title:"Demo",author:"",summary:"",kind:"mod",downloads:10,
                            website:"https://www.curseforge.com/minecraft/mc-mods/demo")
        try require(curse.releaseURL("1234567")?.absoluteString=="https://www.curseforge.com/minecraft/mc-mods/demo/files/1234567","CurseForge 版本链接")
        try require(curse.releaseURL("test")==nil && project.releaseURL("../../other")==nil,"拒绝跨源或包含路径的版本编号")
        let options = ["","fabric","forge","neoforge","quilt"]
        let label:(String)->String = {$0.isEmpty ? "全部加载器":$0 == "fabric" ? "织物":$0}
        try require(DownloadChoiceCursor.filtered(options,query:"  FoRGe ",title:label)==["forge","neoforge"],"按键值不区分大小写筛选")
        try require(DownloadChoiceCursor.filtered(options,query:"织物",title:label)==["fabric"],"允许按可见名称筛选")
        try require(DownloadChoiceCursor.filtered(options,query:"全部",title:label)==[""],"空键仍可选择")
        try require(DownloadChoiceCursor.filtered(options,query:"  ",title:label)==options,"清空搜索恢复全部")
        try require(DownloadChoiceCursor.move("",by:-1,in:options)=="" &&
                    DownloadChoiceCursor.move("quilt",by:1,in:options)=="quilt","方向键停留在列表边界")
        try require(DownloadChoiceCursor.move("forge",by:1,in:options)=="neoforge" &&
                    DownloadChoiceCursor.move("forge",by:0,in:["fabric"])=="fabric" &&
                    DownloadChoiceCursor.move("",by:0,in:[])==nil,"键盘移动、过滤失效与空结果")
        print("PASS resource detail version, channel, target compatibility filters, release links and searchable choice cursor")
    }
}
