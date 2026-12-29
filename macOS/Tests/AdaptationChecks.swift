// SPDX-License-Identifier: MPL-2.0
import AppKit

private final class Received:@unchecked Sendable {
    private let lock=NSLock()
    private(set) var requests=[URLRequest]()
    private(set) var progress=[Double]()
    func record(_ request:URLRequest) {lock.lock();requests.append(request);lock.unlock()}
    func update(_ value:Double) {lock.lock();progress.append(value);lock.unlock()}
}

extension Tests {
    static func response(_ request:URLRequest,_ code:Int,_ headers:[String:String]=[:])->HTTPURLResponse {
        HTTPURLResponse(url:request.url!,statusCode:code,httpVersion:"HTTP/1.1",headerFields:headers)!
    }
    static func transferChecks(_ l:Layout) async throws {
        let temp=l.cache.plus("local-reuse")
        let src=temp.plus("existing"),dest=temp.plus("new")
        let data=Data("verified contents".utf8)
        let sha=try Digest.calculate(data)
        let key="assets/objects/"+sha.prefix(2)+"/"+sha
        let path=src.plus(key)
        try path.up.makeDir()
        try data.write(to:path)
        let address="https://resources.download.minecraft.net/"+sha.prefix(2)+"/"+sha
        let job=RemoteFile(address,dest.plus(key),sha,data.count).reusing(key)
        let origin=try HTTP.url(address)
        let policy=TransferPolicy(roots:[src])
        let mirror=TransferPolicy.mirror(origin)!
        try expect(mirror.absoluteString=="https://bmclapi2.bangbang93.com/assets/"+sha.prefix(2)+"/"+sha,"original asset mirror mapping")
        try expect(TransferPolicy(source:2).candidates(origin).allSatisfy{$0==origin},"official only remains official")
        try expect(TransferPolicy(source:0).candidates(origin)[0]==mirror,"prefer mirror")
        try expect(TransferPolicy.mirror(URL(string:Microsoft.mc+"minecraft/profile")!)==nil,"no account mirrors")
        try expect(TransferPolicy.mirror(try HTTP.url(address+"?private=1"))==nil,"no query forwarding")
        for url in ["https://evil.example","https://127.0.0.1","https://fakebangbang93.com","http://cdn.bangbang93.com","https://a.mcsw.io:123"] {
            try expect(!TransferPolicy.mirrorNode(URL(string:url)!),"limit redirect destinations")
        }
        try expect(TransferPolicy.mirrorNode(URL(string:"https://bmclapi8.mcsw.io/data")!),"trusted mirror node")
        try expect(TransferPolicy.mirrorNode(URL(string:"https://mirror.nju.edu.cn/bmclapi/maven/")!),"campus mirror after CERNET")
        try expect(!TransferPolicy.mirrorNode(URL(string:"https://mirror.nju.edu.cn.example.org/maven")!),"campus lookalike rejected")
        try expect(TransferPolicy(threads:-2).threads==4 && TransferPolicy(threads:444).threads==48,"bound concurrency")
        try await TransferPolicy.$current.withValue(policy) {
            try await HTTP.$fixtures.withValue([:]) {try await job.load(true)}
            try expect(job.good(true) && path.residentSize==Int64(data.count),"verified reuse without network")
            try expect(job.local.fileInfo?.st_ino != path.fileInfo?.st_ino,"independent files")
            try data.write(to:src.plus("private"))
            try expect(try policy.existing(job.reusing("private"),expected:sha)==nil,"skip non-game files")
            try expect(try policy.existing(job.reusing("assets/../private"),expected:sha)==nil,"skip unsafe paths")
            let link=src.plus("assets/link")
            try fs.createSymbolicLink(at:link,withDestinationURL:path.up)
            try expect(try policy.existing(job.reusing("assets/objects/../link/"+sha),expected:sha)==nil,"refuse link traversal")
            let wrong=Data(repeating:1,count:data.count)
            try wrong.write(to:path);try wrong.write(to:job.local)
            try expect(try policy.existing(job,expected:sha)==nil,"same size damaged cache rejected")
            var blocked=false
            do {try await job.load(true,allowNetwork:false)} catch {blocked=true}
            try expect(blocked && !job.good(true),"external read-only launch cannot repair")
            let log=Received()
            try await TransferReader.$mock.withValue({request in
                log.record(request)
                return (response(request,200),request.url==origin ? wrong : data)
            }) {try await job.load(true)}
            try expect(log.requests.map(\.url)==[origin,mirror] && job.good(true),"bad official digest triggers verified fallback")
            try expect(policy.candidates(origin).first==mirror,"avoid stalled origin for batch")
            try expect(try Data(contentsOf:path)==wrong,"never overwrite external source")
            try expect(log.requests.allSatisfy{$0.value(forHTTPHeaderField:"Authorization")==nil},"no tokens on mirror")
            let bad=RemoteFile(address,temp.plus("never-written"),sha,data.count)
            var refused=false
            do {
                try await TransferReader.$mock.withValue({r in (response(r,200),wrong)}) {try await bad.load(true)}
            } catch {refused=true}
            try expect(refused && !bad.local.exists,"corrupt data never published")
        }
        let headers=["Content-Range":"bytes 0-9/20"]
        let slice=TransferReader.Slice(lower:0,upper:10,length:20)
        let test=URLRequest(url:origin)
        try TransferReader.validate(response(test,206,headers),slice,10)
        try rejects("range needs 206"){try TransferReader.validate(response(test,200),slice,10)}
        try rejects("wrong range"){try TransferReader.validate(response(test,206,["Content-Range":"bytes 1-10/20"]),slice,10)}
        try rejects("large body blocked"){try TransferReader.validate(response(test,200,["Content-Length":"3000"]),nil,100)}
        let large=Data(repeating:7,count:4*1024*1024)+Data(repeating:8,count:4*1024*1024+11)
        let largeHash=try Digest.calculate(large)
        let jar=RemoteFile("https://piston-data.mojang.com/big.jar",temp.plus("big.jar"),largeHash,large.count)
        for ranged in [true,false] {
            if jar.local.exists {try fs.removeItem(at:jar.local)}
            let log=Received()
            try await TransferReader.$mock.withValue({request in
                log.record(request)
                if let range=request.value(forHTTPHeaderField:"Range"),ranged {
                    let bounds=range.dropFirst(6).split(separator:"-").map{Int($0)!}
                    let bytes=large.subdata(in:bounds[0]..<(bounds[1]+1))
                    return (response(request,206,["Content-Range":"bytes \(bounds[0])-\(bounds[1])/\(large.count)"]),bytes)
                }
                return (response(request,200),large)
            }) {try await Batch.transfer([jar],title:"large",full:true,network:true,report:{_,p in log.update(p)})}
            try expect(jar.good(true),"verified range assembly or whole-file fallback")
            try expect(log.requests.contains{$0.value(forHTTPHeaderField:"Range") != nil},"large files requested in parts")
            try expect(log.requests.filter{$0.value(forHTTPHeaderField:"Range")==nil}.count==(ranged ? 0 : 1),"retry whole once only")
            try expect(log.progress.first==0 && log.progress.last==1 && log.progress.sorted()==log.progress,"monotonic batch progress")
        }
        let log=Received()
        let uncached=RemoteFile(address,temp.plus("stalled"),sha,data.count)
        try await TransferPolicy.$current.withValue(TransferPolicy()) {
            try await TransferReader.$mock.withValue({r in
                log.record(r)
                if r.url==origin {throw URLError(.timedOut)}
                return (response(r,200),data)
            }) {try await uncached.load(true)}
        }
        try expect(uncached.good(true) && log.requests.count==2,"network timeout changes host")
        let cancel=RemoteFile(address,temp.plus("cancelled"),sha,data.count)
        let task=Task {
            try await TransferReader.$mock.withValue({r in
                try await Task.sleep(nanoseconds:10_000_000_000)
                return (response(r,200),data)
            }) {try await cancel.load(true)}
        }
        try await Task.sleep(nanoseconds:25_000_000)
        task.cancel()
        var stopped=false
        do {try await task.value} catch is CancellationError {stopped=true}
        try expect(stopped && !cancel.local.exists,"cancelled tasks publish nothing")
        let old=Layout(temp.plus("prefs"))
        try old.prepare();try old.config.writeJSON(["light":true,"width":1234])
        var prefs=Preferences.read(old)
        try expect(prefs.modern && prefs.width==1234 && prefs.light,"default workbench, preserve previous preferences")
        try expect(prefs.nativeGlass && Preferences().nativeGlass,"native glass defaults on for new and old settings")
        for requested in [true,false] {
            for reduced in [true,false] {
                for contrast in [true,false] {
                    let active=GlassPolicy.enabled(requested:requested,reduceTransparency:reduced,increaseContrast:contrast)
                    try expect(active == (requested && !reduced && !contrast),"native glass respects accessibility and preference")
                }
            }
        }
        prefs.nativeGlass=false
        prefs.modern=false;prefs.downloadThreads=12;try prefs.save(old)
        let read=Preferences.read(old)
        try expect(!read.modern && read.downloadThreads==12,"persist classic and thread choice")
        try expect(!read.nativeGlass,"native glass stays disabled after a restart")
        let portable=try parseObject(read.portable())
        let restored=try Preferences().imported(portable)
        try expect(!restored.nativeGlass,"native glass preference import")
        try expect(try !read.imported(["PCLLF":1,"modern":true]).nativeGlass,"older exports do not overwrite the glass choice")
        try rejects("reject invalid glass setting"){_=try read.imported(["PCLLF":1,"nativeGlass":"yes"])}
        try rejects("reject unsafe concurrency"){_=try read.imported(["PCLLF":1,"downloadThreads":501])}
    }

    static func portraitChecks(_ l:Layout) async throws {
        let id=String(repeating:"a",count:32)
        let other=String(repeating:"c",count:32)
        let key=String(repeating:"f",count:64)
        let address="http://textures.minecraft.net/texture/"+key
        let active=URL(string:"https://textures.minecraft.net/texture/"+key)!
        let texture:Object=["profileId":id,"textures":["SKIN":["url":address]]]
        let payload=try JSONSerialization.data(withJSONObject:texture).base64EncodedString()
        let profile:Object=["id":id,"properties":[["name":"textures","value":payload]]]
        try expect(try ProfileSkin.publicTexture(profile,for:id)==active,"upgrade public skin to HTTPS")
        try rejects("wrong role cannot replace portrait"){_=try ProfileSkin.publicTexture(profile,for:other)}
        try rejects("foreign textures cannot replace portrait"){_=try ProfileSkin.publicTexture(["id":other,"properties":profile.list("properties")],for:other)}
        try expect(ProfileSkin.active(["skins":[["state":"INACTIVE","url":address]]])==nil,"ignore inactive skin")
        for bad in ["https://bad.example/texture/"+key,address+"?token=1",address+"/../"+key,"http://user@textures.minecraft.net/texture/"+key,"https://textures.minecraft.net:8443/texture/"+key, "file:///etc/example"] {
            try expect(ProfileSkin.texture(bad)==nil,"reject unexpected skin URL")
        }
        try expect(ProfileSkin.cache(l,"../private")==nil,"invalid player id cannot resolve")
        let pixels=NSBitmapImageRep(bitmapDataPlanes:nil,pixelsWide:64,pixelsHigh:64,bitsPerSample:8,samplesPerPixel:4,hasAlpha:true,isPlanar:false,colorSpaceName:.deviceRGB,bytesPerRow:256,bitsPerPixel:32)!
        memset(pixels.bitmapData!,0,64*256)
        for y in 8...15 {for x in 8...15 {pixels.bitmapData![y*256+x*4]=255;pixels.bitmapData![y*256+x*4+3]=255}}
        pixels.bitmapData![9*256+41*4+2]=255;pixels.bitmapData![9*256+41*4+3]=255
        let png=pixels.representation(using:.png,properties:[:])!
        let full=NSBitmapImageRep(cgImage:ProfileSkin.decode(png)!)
        try expect(full.pixelsWide==8 && full.pixelsHigh==8,"pixel-accurate face dimensions")
        try expect(full.colorAt(x:1,y:1)!.blueComponent>0.9 && full.colorAt(x:0,y:0)!.redComponent>0.9,"composite the hat over the face")
        let data=try JSONSerialization.data(withJSONObject:profile)
        let trace=Received()
        let result=try await TransferReader.$mock.withValue({r in
            trace.record(r)
            if r.url?.host=="sessionserver.mojang.com" {return (response(r,200),data)}
            guard r.url==active else {throw Issue("Unexpected skin host")}
            return (response(r,200),png)
        }) {
            guard let url=try await ProfileSkin.resolve(id) else {throw Issue("Missing profile texture")}
            return try await ProfileSkin.fetch(url)
        }
        try expect(result==png && trace.requests.count==2,"public profile lookup for saved account")
        try expect(trace.requests.allSatisfy{$0.value(forHTTPHeaderField:"Authorization")==nil},"no access token for public skin")
        try ProfileSkin.store(result,l,id)
        try expect(ProfileSkin.cached(l,id) != nil && ProfileSkin.cached(l,other)==nil,"separate per-account avatar caches")
        try rejects("bad skin image rejected"){try ProfileSkin.store(Data([0,1]),l,id)}
        try expect(ProfileSkin.cached(l,id) != nil,"corrupt response preserves cached face")
        ProfileSkin.clear(l,id)
        try expect(ProfileSkin.cached(l,id)==nil,"forget removes avatar")
        try expect(classic.image("Heads/Pumivicteap.jpeg") != nil,"packaged credit artwork")
        try await portraitLifecycle(l,id:id,other:other,data:data,png:png,active:active)
    }

    @MainActor static func portraitLifecycle(_ layout:Layout,id:String,other:String,data:Data,png:Data,active:URL) async throws {
        let isolated=Layout(layout.cache.plus("portrait-lifecycle"))
        try isolated.prepare()
        var saved=Preferences()
        saved.accounts=[Identity(id:id,name:"Player1"),Identity(id:other,name:"Player2")]
        saved.profile=id;saved.loginType=5
        try saved.save(isolated)
        let app=Desk(layout:isolated)
        let requests=Received()
        try await TransferReader.$mock.withValue({r in
            requests.record(r)
            if r.url==active {return (response(r,200),png)}
            guard r.url?.lastPathComponent==id else {throw URLError(.notConnectedToInternet)}
            return (response(r,200),data)
        }) {
            app.syncPortrait(force:true)
            await app.portraitTask?.value
            try expect(app.portraitID==id && app.portrait?.width==8 && requests.requests.count==2,"saved profile refreshes at startup")
            app.syncPortrait()
            await app.portraitTask?.value
            try expect(requests.requests.count==2,"avoid repeated public profile calls on focus")
            app.syncPortrait(from:active,force:true)
            await app.portraitTask?.value
            try expect(requests.requests.count==3 && requests.requests.last?.url==active,"authenticated skin skips second profile lookup")
            app.prefs.profile=other
            try expect(app.portrait==nil,"account switch immediately clears previous face")
            await app.portraitTask?.value
            try expect(app.portrait==nil && app.portraitID==other,"unreachable account cannot show a previous skin")
            app.prefs.profile=id
            try expect(app.portrait != nil,"cached player face appears without waiting for network")
            app.chooseMethod(0)
            await app.portraitTask?.value
            try expect(app.portrait==nil && app.portraitID.isEmpty,"offline player does not inherit a Microsoft face")
        }
        try await TransferReader.$mock.withValue({r in
            try await Task.sleep(nanoseconds:160_000_000)
            return (response(r,200),r.url==active ? png:data)
        }) {
            app.chooseMethod(5)
            let first=app.portraitTask
            try await Task.sleep(nanoseconds:15_000_000)
            app.prefs.profile=""
            ProfileSkin.clear(isolated,id)
            await first?.value
            try expect(app.portrait==nil && ProfileSkin.cached(isolated,id)==nil,"late response cannot repaint signed-out profile")
        }
    }
}
