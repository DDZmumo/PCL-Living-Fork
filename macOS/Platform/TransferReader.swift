// SPDX-License-Identifier: MPL-2.0
import Foundation

enum TransferFailure:Error {
    case status(Int)
    case rangeUnsupported
    case tooLarge
}

/// Serial delegate callbacks validate headers and bound memory before reading.
/// No cookies, credentials or account requests are shared with download hosts.
final class TransferReader:NSObject,URLSessionDataDelegate,@unchecked Sendable {
    static let shared=TransferReader()
    typealias Receive = @Sendable (Int) -> Void
    struct Slice:Sendable {
        let lower:Int
        let upper:Int   // exclusive
        let length:Int
        var request:String {"bytes=\(lower)-\(upper-1)"}
        var response:String {"bytes \(lower)-\(upper-1)/\(length)"}
    }
    private final class Pending {
        let limit:Int
        let slice:Slice?
        let receive:Receive?
        let continuation:CheckedContinuation<Data,Error>
        var data=Data()
        var sampled=ProcessInfo.processInfo.systemUptime
        var previous=0
        var failure:Error?
        init(_ limit:Int,_ slice:Slice?,_ received:Receive?,_ continuation:CheckedContinuation<Data,Error>) {
            self.limit=limit;self.slice=slice;receive=received;self.continuation=continuation
        }
    }
    private let lock=NSLock()
    private var pending=[Int:Pending]()
    private var session:URLSession!
    private override init() {
        super.init()
        let c=URLSessionConfiguration.ephemeral
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        c.urlCache=nil;c.urlCredentialStorage=nil;c.httpCookieStorage=nil;c.httpShouldSetCookies=false
        c.timeoutIntervalForRequest=8;c.timeoutIntervalForResource=180
        c.httpMaximumConnectionsPerHost=16
        c.httpAdditionalHeaders=["User-Agent":Product.agent]
        c.waitsForConnectivity=false
        let queue=OperationQueue()
        queue.maxConcurrentOperationCount=1
        queue.qualityOfService = .userInitiated
        session=URLSession(configuration:c,delegate:self,delegateQueue:queue)
    }
    private func entry(_ task:URLSessionTask,remove:Bool=false) -> Pending? {
        lock.lock();defer {lock.unlock()}
        return remove ? pending.removeValue(forKey:task.taskIdentifier) : pending[task.taskIdentifier]
    }
    // If the caller was cancelled before registration, resume first, then
    // cancel. No completion can race ahead of the stored continuation.
    private final class RequestBox:@unchecked Sendable {
        private let lock=NSLock()
        private var active:URLSessionTask?
        private var cancelled=false
        func start(_ task:URLSessionTask) {
            lock.lock();defer{lock.unlock()}
            active=task;task.resume()
            if cancelled {task.cancel()}
        }
        func cancel() {
            lock.lock();defer{lock.unlock()}
            cancelled=true;active?.cancel()
        }
    }
    func read(_ request:URLRequest,limit:Int,slice:Slice?=nil,receive:Receive?=nil) async throws -> Data {
        try Task.checkCancellation()
        var req=request
        if let slice {
            req.setValue(slice.request,forHTTPHeaderField:"Range")
            req.setValue("identity",forHTTPHeaderField:"Accept-Encoding")
        }
        #if PCLLF_TESTS
        if let fixtures=HTTP.fixtures {
            guard req.httpMethod=="GET",let url=req.url,let file=fixtures[url.absoluteString],!file.isLink,
                  file.bytes>0,file.bytes<=Int64(slice?.length ?? limit) else {throw Issue("No local fixture for \(req.url?.lastPathComponent ?? "")")}
            var data=try Data(contentsOf:file,options:.mappedIfSafe)
            if let part=slice {
                guard data.count==part.length else {throw TransferFailure.rangeUnsupported}
                data = data.subdata(in:part.lower..<part.upper)
            }
            receive?(data.count);return data
        }
        if let mock=Self.mock {
            let (response,data)=try await mock(req)
            try Self.validate(response,slice,limit)
            guard data.count<=limit else {throw TransferFailure.tooLarge}
            receive?(data.count);return data
        }
        #endif
        let box=RequestBox()
        return try await withTaskCancellationHandler(operation:{
            try await withCheckedThrowingContinuation { continuation in
                let task=session.dataTask(with:req)
                let item=Pending(limit,slice,receive,continuation)
                lock.lock();pending[task.taskIdentifier]=item;lock.unlock()
                box.start(task)
            }
        },onCancel:{box.cancel()})
    }
    #if PCLLF_TESTS
    @TaskLocal static var mock:(@Sendable (URLRequest) async throws -> (HTTPURLResponse,Data))?
    #endif
    static func validate(_ response:URLResponse,_ slice:Slice?,_ limit:Int) throws {
        guard let http=response as? HTTPURLResponse else {throw Issue("服务器响应无效。")}
        if let part=slice {
            guard http.statusCode==206,http.value(forHTTPHeaderField:"Content-Range")==part.response else {throw TransferFailure.rangeUnsupported}
        } else {
            guard (200...299).contains(http.statusCode),http.statusCode != 206 else {throw TransferFailure.status(http.statusCode)}
        }
        guard response.expectedContentLength <= Int64(limit) else {throw TransferFailure.tooLarge}
    }
    func urlSession(_ session:URLSession,dataTask:URLSessionDataTask,didReceive response:URLResponse,
                    completionHandler:@escaping (URLSession.ResponseDisposition)->Void) {
        guard let item=entry(dataTask) else {completionHandler(.cancel);return}
        do {try Self.validate(response,item.slice,item.limit);item.sampled=ProcessInfo.processInfo.systemUptime;completionHandler(.allow)}
        catch {item.failure=error;completionHandler(.cancel)}
    }
    func urlSession(_ session:URLSession,dataTask:URLSessionDataTask,didReceive data:Data) {
        guard let item=entry(dataTask),item.failure==nil else {return}
        guard data.count<=item.limit-item.data.count else {
            item.failure=TransferFailure.tooLarge;dataTask.cancel();return
        }
        item.data.append(data)
        item.receive?(data.count)
        // Receiving a trickle of bytes resets URLSession's idle clock. If the
        // first verified source has a fallback, measure useful throughput too.
        if dataTask.originalRequest?.timeoutInterval==6,
           dataTask.countOfBytesExpectedToReceive-Int64(item.data.count)>1024*1024 {
            let now=ProcessInfo.processInfo.systemUptime
            let interval=now-item.sampled
            if interval>=8 {
                if Double(item.data.count-item.previous)/interval<24*1024 {
                    item.failure=URLError(.timedOut);dataTask.cancel()
                }
                item.previous=item.data.count;item.sampled=now
            }
        }
    }
    func urlSession(_ session:URLSession,task:URLSessionTask,didCompleteWithError error:Error?) {
        guard let item=entry(task,remove:true) else {return}
        if let error=item.failure ?? error { item.continuation.resume(throwing:error) }
        else {item.continuation.resume(returning:item.data)}
    }
    func urlSession(_ session:URLSession,task:URLSessionTask,willPerformHTTPRedirection response:HTTPURLResponse,
                    newRequest request:URLRequest,completionHandler:@escaping (URLRequest?)->Void) {
        guard let first=task.originalRequest,let start=first.url,let target=request.url,first.httpMethod=="GET",
              (start.host==TransferPolicy.gateway ? TransferPolicy.mirrorNode(target) :
                OriginPolicy.valid(start,hosts:OriginPolicy.downloads) && OriginPolicy.valid(target,hosts:OriginPolicy.downloads)) else {
            completionHandler(nil);return
        }
        var redirected = URLRequest(url:target,timeoutInterval:first.timeoutInterval)
        if let range=first.value(forHTTPHeaderField:"Range") {
            redirected.setValue(range,forHTTPHeaderField:"Range")
            redirected.setValue("identity",forHTTPHeaderField:"Accept-Encoding")
        }
        completionHandler(redirected)
    }
}

extension TransferFailure:LocalizedError {
    var errorDescription:String? {
        switch self {
        case .status(429):return "请求过于频繁，请稍后重试。"
        case .status(let code):return "下载服务返回 HTTP \(code)。"
        case .rangeUnsupported:return "该下载源不支持分段传输。"
        case .tooLarge:return "下载文件超出大小限制。"
        }
    }
}
