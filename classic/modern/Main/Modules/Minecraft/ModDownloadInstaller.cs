// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.IO;
using MeloongCore;
using PCLCS;

namespace PCL;

internal static partial class ModDownloadInstaller {
    // The classic modal closes after the check; prerequisites and compatibility findings follow in their own dialogs.
    private static void ShowCheck(ModDownloadProgressView panel, bool full, ResourceProjectModelData project, ResourceVersion version,
        ModMinecraft.McInstance owner) =>
        ModMain.MyMsgBoxConfirmContent("", "正在检测 Mod", full ? "跳过兼容性检测" : "取消下载",
            () => panel, CancelText: full ? "取消下载" : "", IsWarn: false);

    internal static void PresentInstall(ModFileInstallResult result) {
        if (result.ReplacedFiles > 0) ModMain.Hint($"已安装，并替换 {result.ReplacedFiles} 个同一模组的已有文件。", ModMain.HintType.Green);
        if (PageInstanceLeft.Instance is { } displayed &&
            PathUtils.IsSame(Path.GetDirectoryName(result.Destination), Path.Combine(displayed.PathIndie, "mods")))
            ModMain.FrmInstanceMod?.LoaderRun(ModLoader.LoaderFolderRunType.ForceRun);
    }

    private static void RefreshModButton() {
        ModMain.FrmMain?.BtnExtraDownload.ShowRefresh();
        ModMain.FrmMain?.BtnExtraDownload.Ribble();
    }
}
