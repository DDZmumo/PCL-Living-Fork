// SPDX-License-Identifier: MPL-2.0
// Optional first-party JVM entry point. Operate on the game's own AppKit
// windows only, without changing other applications or needing AX access.
#import <AppKit/AppKit.h>

static dispatch_source_t monitor;

static BOOL isGameWindow(NSWindow *window) {
    if (!window.visible || window.level != NSNormalWindowLevel ||
        !(window.styleMask & NSWindowStyleMaskTitled) || window.isSheet ||
        NSWidth(window.frame) < 200 || NSHeight(window.frame) < 160) return NO;
    NSString *name = window.title.lowercaseString;
    return [name hasPrefix:@"minecraft"] && ![name containsString:@"launcher"] &&
        ![name containsString:@"console"] && ![name containsString:@"hidden utility window"];
}

static void observeWindows(NSString *title, BOOL maximize) {
    if (monitor) dispatch_source_cancel(monitor);
    NSHashTable<NSWindow *> *seen = [NSHashTable weakObjectsHashTable];
    monitor = dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER, 0, 0, dispatch_get_main_queue());
    dispatch_source_set_timer(monitor, DISPATCH_TIME_NOW, NSEC_PER_SEC / 2, NSEC_PER_SEC / 10);
    dispatch_source_set_event_handler(monitor, ^{
        @autoreleasepool {
            for (NSWindow *window in NSApp.windows) {
                BOOL tracked = [seen containsObject:window];
                if (!tracked && !isGameWindow(window)) continue;
                if (!tracked) {
                    [seen addObject:window];
                    // Do this once. The user is free to unzoom or move it afterwards.
                    if (maximize && (window.styleMask & NSWindowStyleMaskResizable) &&
                        !(window.styleMask & NSWindowStyleMaskFullScreen) && !window.zoomed) {
                        [window zoom:nil];
                    }
                }
                if (title.length && ![window.title isEqualToString:title]) window.title = title;
            }
        }
    });
    dispatch_resume(monitor);
}

// The two opaque pointer parameters match JavaVM* and the JVM's reserved
// argument. No JNI calls or platform JDK headers are needed at build time.
__attribute__((visibility("default")))
int Agent_OnLoad(void *vm, char *options, void *reserved) {
    @autoreleasepool {
        if (!options || strnlen(options, 2049) > 2048 || (options[0] != '0' && options[0] != '1') ||
            options[1] != ',') return -1;
        BOOL maximize = options[0] == '1';
        NSString *encoded = [NSString stringWithUTF8String:options + 2];
        if (!encoded) return -1;
        NSData *data = [[NSData alloc] initWithBase64EncodedString:encoded options:0];
        NSString *title = data ? [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding] : nil;
        if (!title || (!maximize && !title.length) || title.length > 256 ||
            [title rangeOfCharacterFromSet:NSCharacterSet.controlCharacterSet].location != NSNotFound) return -1;
        dispatch_async(dispatch_get_main_queue(), ^{ observeWindows(title, maximize); });
        return 0;
    }
}

__attribute__((visibility("default")))
void Agent_OnUnload(void *vm) {
    dispatch_async(dispatch_get_main_queue(), ^{
        if (monitor) dispatch_source_cancel(monitor);
        monitor = nil;
    });
}
