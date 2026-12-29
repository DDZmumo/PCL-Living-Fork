// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit

struct ResourceSelection {
    var selected:Set<String>
    var anchor:String?
    var cursor:String?

    mutating func click(_ id:String,order:[String],modifiers:NSEvent.ModifierFlags,toggle:Bool,double:Bool = false) {
        guard let index = order.firstIndex(of:id) else {return}
        cursor = id
        if !double,modifiers.contains(.shift),let anchor,let start = order.firstIndex(of:anchor) {
            let range = Set(order[min(start,index)...max(start,index)])
            selected = modifiers.contains(.command) ? selected.union(range):range
            return
        }
        anchor = id
        if !double && (toggle || modifiers.contains(.command)) {
            if !selected.insert(id).inserted {selected.remove(id)}
        } else {selected = [id]}
    }
}

// App-local shortcuts are installed only while this view is attached to its
// window. Never take navigation or text editing keys from a sheet, popover or
// search editor, and leave system shortcuts untouched on every other page.
struct ResourceKeyboard:NSViewRepresentable {
    let receive:(NSEvent)->Bool
    func makeNSView(context:Context)->Observer {Observer()}
    func updateNSView(_ observer:Observer,context:Context) {observer.receive = receive}
    static func dismantleNSView(_ observer:Observer,coordinator:()) {observer.detach()}

    final class Observer:NSView {
        var receive:((NSEvent)->Bool)?
        private var handler:Any?
        override func hitTest(_ point:NSPoint)->NSView? {nil}
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            detach()
            if window == nil {return}
            handler = NSEvent.addLocalMonitorForEvents(matching:.keyDown) { [weak self] event in
                guard let self,let window,window === event.window,window.isKeyWindow,
                      window.attachedSheet == nil,NSApp.modalWindow == nil,!isHiddenOrHasHiddenAncestor,
                      !(window.firstResponder is NSText),!(window.firstResponder is NSTextField),
                      receive?(event) == true else {return event}
                return nil
            }
        }
        func detach() {
            if let handler {NSEvent.removeMonitor(handler)}
            handler = nil
        }
    }
}

extension ManagedResources {
    var folderNavigation:some View {
        let levels = scope.folders
        return HStack(spacing:8) {
            IconAction(symbol:"arrow.up",help:"上一级 · ⌘↑") {upFolder()}.disabled(levels.isEmpty)
            ScrollView(.horizontal,showsIndicators:false) {
                HStack(spacing:7) {
                    Button("投影目录"){navigateFolder?([])}.buttonStyle(Feedback())
                    ForEach(levels.indices,id:\.self) {idx in
                        Image(systemName:"chevron.right").font(.caption).opacity(0.7)
                        Button(levels[idx].name){navigateFolder?(Array(levels.prefix(idx+1)))}.buttonStyle(Feedback())
                    }
                }.font(.system(size:13))
            }
        }.padding(8).frosted(radius:10)
    }
    func upFolder() {
        guard pane == .schematics,!scope.folders.isEmpty else {return}
        navigateFolder?(Array(scope.folders.dropLast()))
    }
    func enter(_ entry:ManagedEntry) {
        guard pane == .schematics,scope.current(store),let level = ResourceFolderLevel(entry.file) else {return}
        guard scope.folders.count < 64 else {problem = "投影目录层级过深。";return}
        detail = nil
        navigateFolder?(scope.folders+[level])
    }
    func clearSelection() {
        selectionAnchor = nil
        selectionCursor = nil
        selected.removeAll()
    }
    func selectAll(_ entries:[ManagedEntry],toggle:Bool) {
        let ids = entries.map(\.id)
        let deselect = toggle && RowSelection(visible:ids,selected:selected) == .all
        withAnimation(style.motion ? SelectionDock.spring:nil) {
            clearSelection()
            if !deselect {selected = Set(ids);selectionAnchor = ids.first;selectionCursor = ids.last}
        }
    }
    func clickEntry(_ entry:ManagedEntry,order:[String],checkbox:Bool = false) {
        let event = NSApp.currentEvent
        let mouse = event?.type == .leftMouseUp || event?.type == .leftMouseDown
        let double = !checkbox && mouse && event?.clickCount == 2
        select(entry.id,order:order,flags:event?.modifierFlags ?? [],toggle:checkbox || pane != .screenshots,double:double)
        if double {openEntry(entry)}
    }
    private func select(_ id:String,order:[String],flags:NSEvent.ModifierFlags,toggle:Bool,double:Bool = false) {
        var result = ResourceSelection(selected:selected,anchor:selectionAnchor,cursor:selectionCursor)
        result.click(id,order:order,modifiers:flags,toggle:toggle,double:double)
        withAnimation(style.motion ? SelectionDock.spring:nil) {selected = result.selected}
        selectionAnchor = result.anchor
        selectionCursor = result.cursor
    }
    func openEntry(_ entry:ManagedEntry) {
        if pane == .screenshots {reveal([entry],openImage:true)}
        else if pane == .schematics && entry.file.directory {enter(entry)}
        else {showDetail(entry)}
    }
    func handleKey(_ event:NSEvent,entries:[ManagedEntry])->Bool {
        guard !store.preview,!store.nav.accountsVisible,store.panel == nil,scope.current(store),previewURL == nil,
              detail == nil,renaming == nil,!sorting,!showingGraph,networkOrigin == nil,pendingDelete.isEmpty,
              pendingUpdates.isEmpty,pendingImport.isEmpty,!confirmFill,!confirmLookup,
              store.nav.page == .instance(item.id,pane) || (pane == .schematics && store.nav.page == .tools(.schematics)) else {return false}
        let modifiers = event.modifierFlags.intersection([.command,.option,.control,.shift])
        let key = event.keyCode
        let values = entries.filter{selected.contains($0.id)}
        if key == 0,modifiers == .command,!entries.isEmpty {selectAll(entries,toggle:false);return true}
        if key == 53,modifiers.isEmpty,!values.isEmpty {clearSelection();return true}
        if key == 126,modifiers == .command,!scope.folders.isEmpty {upFolder();return true}
        guard !values.isEmpty else {return false}
        if key == 51 || key == 117 {
            guard modifiers == .command,canWrite else {return false}
            pendingDelete = values
            return true
        }
        if key == 1,modifiers == [.command,.shift],canWrite,values.count == 1 || pane != .mods {
            exportSelection(values);return true
        }
        if key == 125 || key == 126,modifiers.isEmpty || modifiers == .shift,
           let index = entries.firstIndex(where:{$0.id == selectionCursor}) {
            let next = max(0,min(entries.count-1,index+(key == 125 ? 1:-1)))
            select(entries[next].id,order:entries.map(\.id),flags:modifiers,toggle:false)
            page = next/pageSize
            return true
        }
        guard values.count == 1,let entry = values.first else {return false}
        if (key == 36 || key == 76),modifiers.isEmpty,canWrite {beginRename(entry);return true}
        if key == 49,modifiers.isEmpty {
            if pane == .screenshots {reveal([entry],quickLook:true)}
            else {showDetail(entry)}
            return true
        }
        if key == 125 || key == 31,modifiers == .command {openEntry(entry);return true}
        return false
    }
}
