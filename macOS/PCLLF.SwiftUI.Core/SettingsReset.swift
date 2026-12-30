// SPDX-License-Identifier: MPL-2.0
import Foundation

extension SettingsPane {
    // Match the reset affordance in the modern GlassSettingsSidebar. No reset
    // is offered on account, Java inventory, storage, language or update pages.
    var resetNote:String? {
        switch self {
        case .launch:return "同时清除全局高级启动参数与启动前命令，保留实例单独设置。"
        case .resources:return "恢复下载源、资源显示与并行数，不更改资源文件、收藏夹和 API 密钥。"
        case .backup:return "恢复自动备份与保留策略。现有备份和实例单独设置不受影响。"
        case .appearance:return "恢复壁纸、音乐列表、主页、主题和功能显隐。原文件会保留。"
        case .general:return "恢复检查、调试与缓存位置。保留账号、游戏目录和原缓存。"
        case .experiments:return "恢复自动渲染并停用启动实验。"
        default:return nil
        }
    }
}

extension Preferences {
    mutating func restoreDefaults(for page:SettingsPane) {
        let defaults=Preferences()
        switch page {
        case .launch:
            width=defaults.width; height=defaults.height; memory=defaults.memory
            defaultIsolation=nil; launcherVisibility=nil; gameWindowSize=nil; openLog=nil
        case .resources:
            transfers=nil; parallelTransfers=nil; snapshots=nil; autoSelect=nil
            matchLocalUpdates=nil; resourcePageSize=nil; resourceNaming=nil
            showModBanner=nil; firstChinese=nil; modTitleStyle=nil
            downloadModCompatibility=nil; downloadModDependencies=nil; downloadReleasePolicy=nil
            communitySource=nil; installVerifiedDependencies=nil
        case .backup:
            historyPolicy=nil; worldPolicy=nil
        case .appearance:
            theme=defaults.theme; material=defaults.material; liquidGlass=nil; transparency=defaults.transparency
            effects=defaults.effects; expanded=defaults.expanded; wallpaper=defaults.wallpaper
            selectionTone=nil; visualPreset=nil; skipWindowMotion=nil; wallpaperEffects=nil
            pictureFit=nil; pictureOpacity=nil; pictureBlur=nil; videoWallpaper=nil; videoPaused=nil
            hiddenNavigation=nil; music=nil; homeContent=nil
        case .general:
            checkDependencies=nil; fillDependencies=nil; showRecent=nil; noticeLevel=nil
            debugDelay=nil; debugMode=nil; motionRate=nil; cache=nil
        case .experiments:
            surfaceRenderer=nil; launchTiming=nil; fastLaunch=nil
        default:break
        }
    }
}

extension WorkbenchStore {
    func resetPage(_ page:SettingsPane) throws {
        guard page.resetNote != nil,writable,!preview,!locked,!scanning else {
            throw WorkbenchError("请等待任务结束并确认设置可以写入。")
        }
        var updated=settings
        updated.restoreDefaults(for:page)
        try storage.save(updated)
        do {
            if page == .launch {
                let global=try LaunchApprovalStore(storage:storage,root:root,instance:nil)
                try global.saveConfirmed(LaunchFields())
            }
        } catch {
            try storage.save(settings)
            throw error
        }
        settings=updated
        settingsRevision += 1
        nav.replace(.settings(page))
        schedule()
        show("已初始化「"+NativeText.localized(page.rawValue)+"」设置")
    }
}

extension InstancePane {
    var offersRefresh:Bool {
        switch self {
        case .components,.keys,.packExport,.history,.clone,.worlds,.screenshots,.mods,.packs,.shaders,.schematics:return true
        default:return false
        }
    }
}

struct InstanceSettingsReset:Identifiable {
    let id=UUID()
    let scope:InstanceRevision
    let approvals:LaunchApprovalStore
    private let previous:InstanceSettings?
    @MainActor init(id:String,store:WorkbenchStore)throws {
        scope=InstanceRevision(root:store.root.path,volume:store.settings.gameVolume ?? "",id:id,
                               revision:store.revision,shared:store.isShared(id))
        guard scope.canWrite(store),store.writable else {throw WorkbenchError("请等当前任务完成。")}
        approvals=try LaunchApprovalStore(storage:store.storage,root:store.root,instance:id)
        previous=store.settings.overrides[store.key(id)]
    }
    @MainActor func commit(_ store:WorkbenchStore)throws {
        let key=store.key(scope.id)
        guard scope.canWrite(store),store.writable,previous==store.settings.overrides[key],
              try LaunchApprovalStore(storage:store.storage,root:store.root,instance:scope.id)==approvals else {
            throw WorkbenchError("实例或设置已变化，请重新确认。")
        }
        var options=previous ?? InstanceSettings()
        options.memory=nil;options.java=nil
        var values=store.settings
        // Do not silently switch the player's saves, account or world scope.
        values.overrides[key]=options == InstanceSettings() ? nil:options
        try store.storage.save(values)
        do {try approvals.saveConfirmed(LaunchFields())}
        catch {try store.storage.save(store.settings);throw error}
        store.settings=values
        store.settingsRevision+=1
        store.nav.replace(.instance(scope.id,.setup))
        store.refresh()
        store.show("已初始化启动设置！")
    }
}
