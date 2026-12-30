// SPDX-License-Identifier: MPL-2.0
import Foundation

enum ResourcePageTests {
    static func run() throws {
        func require(_ value:Bool,_ message:String) throws {
            if !value {throw WorkbenchError("资源页检查失败 · "+message)}
        }
        let project = Project(id:"demo",title:"Test",author:"fixture",summary:"",kind:"mod",downloads:400000)
        let pack = Project(id:"pack",title:"Pack",author:"fixture",summary:"",kind:"modpack",downloads:1)
        var search = DownloadFilter(version:"1.20.1",loader:"Fabric")
        let detail = search.detail(for:pack)
        search.version = "1.21.1"
        guard case .project(_,let filter) = detail else {throw WorkbenchError("缺少整合包详情")}
        let older = PackVersions.Version(id:"old",number:"1",channel:"release",loaders:"fabric",
            minecraft:"1.20.4, 1.20.3, 1.20.2, 1.20.1",sha512:"",size:1)
        let newer = PackVersions.Version(id:"new",number:"2",channel:"beta",loaders:"forge",
            minecraft:"1.21.1",sha512:"",size:1)
        try require(filter.version == "1.20.1" && filter.loader == "fabric" &&
            [newer,older].filter{$0.matches(filter,channel:"")}.map(\.id) == ["old"],"整合包详情继承已应用的筛选")
        try require(!filter.matches(games:["1.20.1"],loaders:["forge"]) &&
            !filter.matches(games:["1.21.1"],loaders:["fabric"]) &&
            !older.matches(filter,channel:"alpha"),"不匹配时不回退到全部版本")
        try require(newer.matches(PackFilter(),channel:"") && search.detail(for:project) == .project(project) &&
            detail != .project(pack),"清空筛选和非搜索入口保持独立")
        let cursePack = Project(id:"cf:17",title:"Pack",author:"",summary:"",kind:"modpack",downloads:1)
        try require(search.detail(for:cursePack) == .project(cursePack,filter:PackFilter(version:"1.21.1",loader:"fabric")) &&
            ReleasePage.request(cursePack,game:filter.version,cursor:0)["version"] as? String == "1.20.1",
            "CurseForge 整合包的搜索条件和分页请求")
        print("PASS pack search to detail, exact version and loader, release channel and independent entry points")
        let file = ResourceRelease(id:"test",number:"2.0.0",channel:"release",games:["1.21.1","1.21.4"],
            loaders:["fabric"],date:"2025-01-31",size:11931,required:[.init(project:"support",revision:nil,file:nil)],file:"example.jar")
        let fabric = Instance(id:"Test",version:"1.21.1",loader:"Fabric 0.16.14",java:21,ready:true,needsJava:false,reason:"")
        let forge = Instance(id:"Test",version:"1.21.1",loader:"Forge 52.1.0",java:21,ready:true,needsJava:false,reason:"")
        try require(file.matches(fabric,kind:project.category),"兼容实例")
        try require(!file.matches(forge,kind:project.category),"不兼容加载器")
        try require(file.matches(version:"1.21.4",loader:"fabric",channel:""),"版本筛选")
        try require(!file.matches(version:"1.21.2",loader:"fabric",channel:""),"未声明的中间版本")
        try require(!file.matches(version:"",loader:"",channel:"alpha"),"发布类型筛选")
        var dual = project
        dual.gameVersions = ["1.21.1","1.21.4"]
        dual.loaders = ["fabric","forge"]
        dual.alternateID = "cf:456"
        let pairs = Project.versionPairs([file])
        try require(dual.compatibility(game:"1.21.1",loader:"Forge") == .unverified,"项目标签不能证明版本和加载器的组合")
        try require(dual.compatibility(game:"1.21.1",loader:"Forge",files:pairs,partial:true) == .unverified &&
                    dual.compatibility(game:"1.21.1",loader:"Fabric",files:pairs,partial:true) == .matches,
                    "按页读取未覆盖的版本仍标为未核实")
        try require(dual.compatibility(game:"1.21.1",loader:"Forge",files:pairs) == .mismatch &&
                    dual.compatibility(game:"1.21.1",loader:"Fabric",files:pairs) == .matches,"详情文件级核实")
        var feed = CombinedSearchFeed()
        feed.append(.init(projects:[dual],cursor:["curse":1,"modrinth":1],more:true,warning:nil))
        let alias = Project(id:"cf:456",title:"Other title",author:"fixture",summary:"",kind:"mod",downloads:50)
        var secondary = alias
        secondary.alternateID = dual.id
        feed.append(.init(projects:[secondary,alias],cursor:["curse":3,"modrinth":1],more:false,warning:"partial"))
        try require(feed.page(offset:0,limit:15).projects == [dual] && !feed.more && feed.warning == "partial",
                    "跨平台备用编号去重和末页")
        dual.wikiID = 2785
        dual.kinds = ["mod","datapack"]
        try require(dual.wikiURL?.absoluteString == "https://www.mcmod.cn/class/2785.html" && dual.otherKind == .datapack &&
                    dual.asType(.datapack).otherKind == .mod && dual.asType(.datapack).id == dual.id,"百科和项目类型切换")
        let code = try FavoriteShareCode.encode([dual.id,alias.id])
        try require(Set(try FavoriteShareCode.decode(code)) == [dual.id,alias.id],"整夹导出和导入")
        try require(try FavoriteShareCode.decode(#"["demo","demo","00456","Demo"]"#) == ["demo","cf:456","Demo"],"分享码的去重和平台身份")
        for invalid in [#"["../file"]"#,#"["0"]"#,#"[5]"#,"[]",String(repeating:"x",count:262145)] {
            try require((try? FavoriteShareCode.decode(invalid)) == nil,"错误接受无效分享码")
        }
        let partial = FavoriteImport(found:[dual,alias],missing:["absent"],warning:nil)
        var prefs = Preferences()
        prefs.projects = [project]
        prefs.resourceFolders = ["已有":[project.id]]
        let imported = try partial.applying(to:prefs,folder:"新文件夹")
        try require(imported.projects == [project,alias] && imported.resourceFolders?["已有"] == [project.id] &&
            FavoriteShareCode.keys(in:"新文件夹",settings:imported) == [project.id,alias.id],"部分导入不覆盖本地项目")
        print("PASS 22 favorite share code round trip, provider identities, invalid inputs, partial import and existing folders")
        let nodes = (0..<112).map{ModNetwork.Node(id:String($0),name:"Mod "+String($0),detail:"")}
        let links = (1..<112).map { index -> ModNetwork.Link in
            let alternative = index == 1
            return ModNetwork.Link(owner:"0",provider:String(index),kind:alternative ? "alternative":"required",
                                   uncertain:alternative,source:"")
        }
        let network = ModNetwork(origin:"0",nodes:nodes,links:links,total:112,next:-1,incomplete:false)
        for count in [15,30,50,100] {
            guard let layout = StarLayout(network,focus:"1",limit:count) else {throw WorkbenchError("空星图")}
            try require(layout.center.id == "1" && layout.roles["0"] == .alternative &&
                        layout.nodes.count == count && layout.total == 112,"星图上限、中心和可替代前置")
            let points = Array(layout.points.values)
            for i in points.indices {
                for j in points.indices where j > i {
                    try require(abs(points[i].x-points[j].x) >= StarLayout.card.width ||
                                abs(points[i].y-points[j].y) >= StarLayout.card.height,"多层星图节点重叠")
                }
            }
        }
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
        print("PASS 19/20 verified pairs, partial catalogs, alternate project ids, wiki, kind switching and star layout")
        print("PASS resource detail version, channel, target compatibility filters, release links and searchable choice cursor")
    }
}
