// SPDX-License-Identifier: MPL-2.0
import Foundation
import CoreServices

/// One coalesced event stream for the user-created Help tree. Do not
/// enumerate files in Swift; the C# reader owns validation and limits.
final class GuideWatcher:ObservableObject {
    private var stream:FSEventStreamRef?
    private final class Receiver {
        let handler:()->Void
        init(_ handler:@escaping ()->Void) {self.handler=handler}
    }

    func start(_ folder:URL,onChange:@escaping ()->Void) {
        stop()
        guard folder.isFileURL else {return}
        let relay=Receiver(onChange)
        var context=FSEventStreamContext(version:0,info:Unmanaged.passUnretained(relay).toOpaque(),
            retain:{ptr in
                if let ptr {_=Unmanaged<Receiver>.fromOpaque(ptr).retain()}
                return ptr
            },release:{ptr in
                if let ptr {Unmanaged<Receiver>.fromOpaque(ptr).release()}
            },copyDescription:nil)
        let watched=[LaunchCommand.absolutePath(folder)] as CFArray
        let flags=FSEventStreamCreateFlags(kFSEventStreamCreateFlagFileEvents | kFSEventStreamCreateFlagWatchRoot)
        let made=withExtendedLifetime(relay) {
            FSEventStreamCreate(kCFAllocatorDefault,{_,info,_,_,_,_ in
                guard let info else {return}
                Unmanaged<Receiver>.fromOpaque(info).takeUnretainedValue().handler()
            },&context,watched,FSEventStreamEventId(kFSEventStreamEventIdSinceNow),0.35,flags)
        }
        guard let made else {return}
        stream=made
        FSEventStreamSetDispatchQueue(made,.main)
        if !FSEventStreamStart(made) {stop()}
    }

    func stop() {
        guard let active=stream else {return}
        stream=nil
        FSEventStreamStop(active)
        FSEventStreamInvalidate(active)
        FSEventStreamRelease(active)
    }
    deinit {stop()}
}
