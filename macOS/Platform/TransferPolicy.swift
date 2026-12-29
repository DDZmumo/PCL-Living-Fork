// SPDX-License-Identifier: MPL-2.0
import Foundation

/// One policy per install/repair. Source health, directory choices and limits
/// stay with that operation (including child tasks), never with sign-in.
struct TransferPolicy: Sendable {
    @TaskLocal static var current = TransferPolicy()
    let roots:[URL]
    let source:Int
    let threads:Int
    let health = DownloadHealth()
    init(roots:[URL] = [],source:Int = 1,threads:Int = 24) {
        self.roots = roots
        self.source = source
        self.threads = min(48,max(4,threads))
    }
    init(_ layout:Layout,_ prefs:Preferences) {
        var candidates = [layout.game]
        if prefs.showInstalled {candidates.append(Product.standardGame)}
        if prefs.usePrism {candidates.append(Product.prism)}
        var seen = Set<String>()
        self.init(roots:candidates.filter{seen.insert($0.path).inserted && $0.folder && !$0.isLink},
                  source:prefs.downloadSource,threads:prefs.downloadThreads)
    }
    func existing(_ job:RemoteFile,expected:String) throws -> Data? {
        guard !job.executable,job.size>0,job.size<=512*1024*1024,!expected.isEmpty,
              let key=job.reuseKey,["assets/objects/","assets/indexes/","assets/log_configs/","libraries/","versions/"].contains(where:key.hasPrefix)
        else {return nil}
        for root in roots {
            try Task.checkCancellation()
            guard let file=try? root.confined(key),file.path != job.local.path,
                  file.residentSize == Int64(job.size),let data=try? Data(contentsOf:file),
                  (try? Digest.check(data,expected,job.size)) != nil else { continue }
            return data
        }
        return nil
    }
    // Same origin mapping as PCLCS MinecraftDownloadSources. Only immutable
    // inputs with a trusted expected digest may be requested via this path.
    static let gateway = "bmclapi2.bangbang93.com"
    static func mirror(_ url:URL) -> URL? {
        guard OriginPolicy.valid(url,hosts:OriginPolicy.downloads),
              var parts = URLComponents(url:url,resolvingAgainstBaseURL:false),
              parts.query==nil,parts.fragment==nil else {return nil}
        let prefix:String
        switch url.host {
        case "resources.download.minecraft.net":prefix="/assets"
        case "libraries.minecraft.net","maven.fabricmc.net","maven.minecraftforge.net","maven.neoforged.net":prefix="/maven"
        case "piston-data.mojang.com","launcher.mojang.com","piston-meta.mojang.com","launchermeta.mojang.com":prefix=""
        default:return nil
        }
        parts.host=gateway
        parts.percentEncodedPath = prefix+parts.percentEncodedPath
        return parts.url
    }
    static func mirrorNode(_ url:URL) -> Bool {
        guard let host=url.host?.lowercased(),OriginPolicy.valid(url,hosts:[host]) else {return false}
        // The national academic mirror first chooses a university node.
        let campus = (host.hasPrefix("mirror.") || host.hasPrefix("mirrors.")) && host.hasSuffix(".edu.cn")
        return campus || host==gateway || [".bangbang93.com",".bmclapi.net",".mcsw.io",".cernet.edu.cn",".sakura.sld.tw"].contains(where:host.hasSuffix)
    }
    func candidates(_ url:URL) -> [URL] {
        guard source != 2,let other=Self.mirror(url) else {return [url,url]}
        let primary = source == 0 ? other : url
        let secondary = source == 0 ? url : other
        if health.cooling(primary) && !health.cooling(secondary) {return [secondary,primary,secondary]}
        return [primary,secondary,primary]
    }
}

final class DownloadHealth: @unchecked Sendable {
    private let lock=NSLock()
    private var retryAt=[String:TimeInterval]()
    func cooling(_ url:URL) -> Bool {
        lock.lock();defer {lock.unlock()}
        return retryAt[url.host ?? "",default:0] > ProcessInfo.processInfo.systemUptime
    }
    func backOff(_ url:URL) {
        lock.lock();defer {lock.unlock()}
        retryAt[url.host ?? ""] = ProcessInfo.processInfo.systemUptime+45
    }
}

/// Aggregate byte deltas without publishing thousands of UI changes per second.
/// A failed/restarted part never counts towards completed, verified files.
final class TransferProgress: @unchecked Sendable {
    private let lock=NSLock()
    private let title:String
    private let total:Int
    private let weight:Double
    private let report:Report
    private var partBytes=[Int:Int]()
    private var networkBytes=0
    private var done=0
    private var complete=0.0
    private var updated=ProcessInfo.processInfo.systemUptime
    private var sampled=ProcessInfo.processInfo.systemUptime
    private var speed=0.0
    private var previous=0.0
    private var retry=""
    init(_ jobs:[RemoteFile],_ label:String,_ report:@escaping Report) {
        title=label;total=jobs.count;self.report=report
        weight=jobs.reduce(0.0){$0+Double(max(16*1024,$1.size))}
        report("\(title) · 0 / \(total)",0)
    }
    func received(_ i:Int,_ n:Int) {
        lock.lock();defer{lock.unlock()}
        partBytes[i,default:0]+=n;networkBytes+=n
        publish()
    }
    func restart(_ i:Int,mirror:Bool) {
        lock.lock();defer{lock.unlock()}
        partBytes[i]=0;retry=mirror ? "切换镜像":"正在重试"
        publish()
    }
    func finished(_ i:Int,size:Int) {
        lock.lock();defer{lock.unlock()}
        partBytes[i]=nil;done+=1;complete+=Double(max(16*1024,size))
        publish()
    }
    private func publish() {
        let now=ProcessInfo.processInfo.systemUptime
        guard done==total || now-updated>=0.16 else {return}
        updated=now
        if now-sampled>=0.7 {
            speed=Double(networkBytes)/(now-sampled);sampled=now;networkBytes=0
        }
        var label="\(title) · \(done)/\(total)"
        if !retry.isEmpty {label+=" · "+retry;retry=""}
        else if done != total && speed>0 {label+=" · "+formatBytes(Int64(speed))+"/s"}
        let active=partBytes.values.reduce(0.0){$0+Double($1)}
        previous = done==total ? 1 : max(previous,min(0.995,(complete+active)/weight))
        report(label,previous)
    }
}
