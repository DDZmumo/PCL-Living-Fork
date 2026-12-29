// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct ToolsPage:View {
    @EnvironmentObject private var store:WorkbenchStore
    let tool:Tool
    var body:some View {
        switch tool {
        case .assistant:StackPage {AssistantSettings(agent:store.assistant)}
        case .schematics:MoreResources(worlds:false)
        case .explorer:MoreResources(worlds:true)
        case .toolbox:ToolboxPage()
        case .tasks:StackPage {TaskList()}
        case .console:StackPage {LogCards()}
        case .help:GuideBrowser()
        case .links:ToolsLinks()
        case .about:StackPage {ToolsAbout()}
        }
    }
}
