// SPDX-License-Identifier: MPL-2.0
import Foundation

enum OriginPolicy {
    static let downloads: Set<String> = [
        "piston-meta.mojang.com","launchermeta.mojang.com","piston-data.mojang.com","launcher.mojang.com",
        "libraries.minecraft.net","resources.download.minecraft.net","meta.fabricmc.net","maven.fabricmc.net",
        "meta.quiltmc.org","maven.quiltmc.org","repo.maven.apache.org","repo1.maven.org",
        "maven.minecraftforge.net","maven.neoforged.net","api.modrinth.com","cdn.modrinth.com","cdn-raw.modrinth.com"
    ]
    static let accounts: Set<String> = [
        "login.microsoftonline.com","user.auth.xboxlive.com","xsts.auth.xboxlive.com","api.minecraftservices.com"
    ]
    static func valid(_ url: URL, hosts: Set<String>) -> Bool {
        guard url.scheme?.lowercased() == "https", let host = url.host?.lowercased(), hosts.contains(host),
              url.user == nil, url.password == nil, url.port == nil || url.port == 443 else { return false }
        return true
    }
}

final class RedirectPolicy: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        guard let url = request.url, let first = task.originalRequest?.url,
              OriginPolicy.valid(first,hosts:OriginPolicy.downloads),OriginPolicy.valid(url,hosts:OriginPolicy.downloads),
              task.originalRequest?.httpMethod == "GET" else { completionHandler(nil);return }
        completionHandler(request)
    }
}

struct HTTP {
    #if PCLLF_TESTS
    // A test may replay a closed set of local responses. A fixture miss
    // is an error and never falls back to a live request.
    @TaskLocal static var fixtures:[String:URL]?
    #endif
    static let session: URLSession = {
        let c = URLSessionConfiguration.ephemeral
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        c.urlCache = nil
        c.httpCookieStorage = nil
        c.urlCredentialStorage = nil
        c.httpShouldSetCookies = false
        c.timeoutIntervalForRequest = 24
        c.timeoutIntervalForResource = 300
        c.httpMaximumConnectionsPerHost = 8
        c.httpAdditionalHeaders = ["User-Agent": Product.agent]
        return URLSession(configuration:c,delegate:RedirectPolicy(),delegateQueue:nil)
    }()
    static func url(_ string: String, params: [String:String] = [:]) throws -> URL {
        guard var c = URLComponents(string:string) else { throw Issue("下载地址无效。") }
        if !params.isEmpty { c.queryItems = params.sorted{$0.key<$1.key}.map { URLQueryItem(name:$0.key,value:$0.value) } }
        guard let result = c.url, OriginPolicy.valid(result,hosts:OriginPolicy.downloads) else { throw Issue("已阻止未识别的下载来源。") }
        return result
    }
    static func fetch(_ address: String, params: [String:String] = [:], post: Object? = nil, limit: Int = 16*1024*1024) async throws -> Data {
        let source = try url(address,params:params)
        var request = URLRequest(url:source,timeoutInterval:8)
        if let body = post {
            request.httpMethod = "POST"
            request.httpBody = try JSONSerialization.data(withJSONObject:body)
            request.setValue("application/json",forHTTPHeaderField:"Content-Type")
        }
        do {return try await TransferReader.shared.read(request,limit:limit)}
        catch {
            try Task.checkCancellation()
            guard post==nil else {throw error}
            switch error {
            case TransferFailure.status(500...599): break
            case let e as URLError where [.networkConnectionLost,.timedOut,.cannotConnectToHost,.cannotFindHost].contains(e.code):break
            default:throw error
            }
            try await Task.sleep(nanoseconds:280_000_000)
            return try await TransferReader.shared.read(request,limit:limit)
        }
    }
    static func json(_ address: String, params: [String:String] = [:], post: Object? = nil) async throws -> Object {
        try parseObject(await fetch(address,params:params,post:post))
    }
    static func list(_ address: String, params: [String:String] = [:]) async throws -> [Object] {
        let response = try await fetch(address,params:params)
        guard let list = try JSONSerialization.jsonObject(with:response) as? [Object] else { throw Issue("版本列表格式有误。") }
        return list
    }
    static func literal(_ data: Any) throws -> String {
        String(decoding:try JSONSerialization.data(withJSONObject:data,options:[.withoutEscapingSlashes]),as:UTF8.self)
    }
}

struct RemoteFile: Sendable {
    let address: String
    let local: URL
    let displayName: String
    var hash = ""
    var size = 0
    var executable = false
    var reuseKey:String?
    func reusing(_ key:String?) -> Self {
        var result=self;result.reuseKey=key;return result
    }
    var fixed: Bool { !hash.isEmpty && hash.isHex && [40,64,128].contains(hash.count) }
    init(_ address: String, _ local: URL, _ hash: String = "", _ size: Int = 0, executable: Bool = false,displayName:String? = nil) {
        self.address = address
        self.local = local
        self.displayName = displayName ?? local.leaf
        self.hash = hash.lowercased()
        self.size = size
        self.executable = executable
    }
    init(_ obj: Object,_ local: URL) {
        self.init(obj.str("url"),local,obj.str("sha512").word ?? obj.str("sha256").word ?? obj.str("sha1"),obj.num("size"))
    }
    func good(_ full: Bool) -> Bool {
        guard let length=local.residentSize,length>0,size==0 || length==Int64(size) else { return false }
        if full && fixed { return (try? Digest.file(local,count:hash.count)) == hash }
        return true
    }
    func load(_ full: Bool = false, allowNetwork: Bool = true,progress:TransferProgress?=nil,index:Int=0) async throws {
        try Task.checkCancellation()
        if good(full) {
            if executable && !fs.isExecutableFile(atPath:local.path) { try fs.setAttributes([.posixPermissions:0o755],ofItemAtPath:local.path) }
            return
        }
        guard allowNetwork else { throw Issue("缺少或损坏的文件：\(displayName)。请使用原启动器修复，或在下载页安装独立版本。") }
        do {
            guard !local.isLink, !local.up.isLink, !address.isEmpty else { throw Issue("无法安全地补全此文件。") }
            var expected = hash
            if expected.isEmpty {
                guard let host = try HTTP.url(address).host, ["maven.fabricmc.net","maven.quiltmc.org","repo.maven.apache.org","libraries.minecraft.net","maven.minecraftforge.net","maven.neoforged.net"].contains(host) else {
                    throw Issue("下载源未附带校验值。")
                }
                let digest = String(decoding:try await HTTP.fetch(address + ".sha1",limit:512),as:UTF8.self)
                expected = String(digest.prefix(while: { $0.isHexDigit })).lowercased()
                guard expected.count == 40 else { throw Issue("无法取得依赖校验值。") }
            }
            let origin=try HTTP.url(address)
            let bytes:Data
            if let reused=try TransferPolicy.current.existing(self,expected:expected) {bytes=reused}
            else { bytes=try await Self.download(origin,expected,size:size,progress:progress,index:index) }
            try Task.checkCancellation()
            try local.up.makeDir()
            try bytes.write(to:local,options:.atomic)
            if executable { try fs.setAttributes([.posixPermissions:0o755],ofItemAtPath:local.path) }
        } catch is CancellationError { throw CancellationError() }
        catch {
            if Task.isCancelled { throw CancellationError() }
            throw Issue("\(displayName) · \(localError(error))")
        }
    }
}

enum Batch {
    static func transfer(_ files: [RemoteFile], title: String, full: Bool, network: Bool, report: @escaping Report) async throws {
        var seen = Set<String>()
        let jobs = files.filter { seen.insert($0.local.path).inserted }.sorted{$0.size>$1.size}
        guard !jobs.isEmpty else { report(title,1);return }
        let total = jobs.count
        let meter=TransferProgress(jobs,title,report)
        // Bound the number of large in-memory responses while keeping
        // independent library and resource requests moving.
        let split=jobs.firstIndex{$0.size<8*1024*1024} ?? total
        let capacity=min(total,TransferPolicy.current.threads)
        try await withThrowingTaskGroup(of:Bool.self) { group in
            var large=0,small=split,bigInFlight=0
            func enqueue() {
                let i:Int
                let big=large<split && bigInFlight<2
                if big {i=large;large+=1;bigInFlight+=1}
                else if small<total {i=small;small+=1}
                else {return}
                let job=jobs[i]
                group.addTask {
                    try await job.load(full,allowNetwork:network,progress:meter,index:i)
                    meter.finished(i,size:job.size)
                    return big
                }
            }
            for _ in 0..<capacity {enqueue()}
            while let big=try await group.next() {
                try Task.checkCancellation()
                if big {bigInFlight-=1}
                enqueue()
            }
        }
    }
    static func scale(_ report: @escaping Report,_ start: Double,_ end: Double) -> Report {
        { label,p in report(label,start + (end-start)*p) }
    }
}


extension RemoteFile {
    static func download(_ url:URL,_ expected:String,size:Int,maximum:Int=512*1024*1024,progress:TransferProgress?=nil,index:Int=0) async throws -> Data {
        guard OriginPolicy.valid(url,hosts:OriginPolicy.downloads),[40,64,128].contains(expected.count),expected.isHex else {throw Issue("无法校验下载来源。")}
        let policy=TransferPolicy.current
        let urls=policy.candidates(url)
        let limit=size>0 ? min(size,maximum) : maximum
        guard size<=limit,!expected.isEmpty else {throw Issue("文件大小或校验值无效。")}
        let received:TransferReader.Receive = {progress?.received(index,$0)}
        for (attempt,target) in urls.enumerated() {
            try Task.checkCancellation()
            let mirror = target.host==TransferPolicy.gateway
            if attempt>0 {
                progress?.restart(index,mirror:mirror)
                if urls[attempt-1]==target || attempt>1 {try await Task.sleep(nanoseconds:350_000_000)}
            }
            let request=URLRequest(url:target,timeoutInterval:attempt==0 && urls[1] != target ? 6 : 9)
            do {
                let data:Data
                if !mirror,size>=8*1024*1024,size<=96*1024*1024,
                   ["piston-data.mojang.com","launcher.mojang.com","libraries.minecraft.net","maven.minecraftforge.net","maven.neoforged.net"].contains(target.host) {
                    do {data=try await Self.parts(request,size:size,receive:received)}
                    catch TransferFailure.rangeUnsupported {
                        try Task.checkCancellation()
                        progress?.restart(index,mirror:false)
                        data=try await TransferReader.shared.read(request,limit:limit,receive:received)
                    }
                } else {data=try await TransferReader.shared.read(request,limit:limit,receive:received)}
                try Task.checkCancellation()
                try Digest.check(data,expected,size)
                return data
            } catch {
                try Task.checkCancellation()
                if let e=error as? URLError,e.code == .notConnectedToInternet {throw error}
                if case TransferFailure.status(400...499)=error,!mirror {throw error}
                if !(error is CancellationError) {policy.health.backOff(target)}
                guard attempt+1<urls.count else {throw error}
            }
        }
        throw Issue("下载失败，请重试。")
    }
    /// The origin must return each exact requested interval. The assembled
    /// bytes still have to match the hash in the official manifest.
    static func parts(_ request:URLRequest,size:Int,receive:@escaping TransferReader.Receive) async throws -> Data {
        let count=min(4,(size+4194303)/4194304)
        let length=(size+count-1)/count
        return try await withThrowingTaskGroup(of:(Int,Data).self) {group in
            for i in 0..<count {
                let part=TransferReader.Slice(lower:i*length,upper:min((i+1)*length,size),length:size)
                group.addTask {
                    let amount=part.upper-part.lower
                    let data=try await TransferReader.shared.read(request,limit:amount,slice:part,receive:receive)
                    guard data.count==amount else {throw TransferFailure.rangeUnsupported}
                    return (i,data)
                }
            }
            var pieces=Array(repeating:Data(),count:count)
            for try await (i,data) in group {pieces[i]=data}
            var bytes=Data(capacity:size)
            for part in pieces {bytes.append(part)}
            return bytes
        }
    }
}
