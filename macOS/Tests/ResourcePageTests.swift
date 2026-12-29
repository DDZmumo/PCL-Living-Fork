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
        print("PASS resource detail version, channel and target compatibility filters")
    }
}
