#!/usr/bin/env python3
# SPDX-License-Identifier: MPL-2.0
"""Index completed regression suites for the 32 workflows in PARITY.md.

Run only after both the managed and the native processes have exited cleanly.
The index links existing test results to their corresponding workflows.
The JSON deliberately excludes paths, launch output and live user input.
"""
import argparse
import json
from pathlib import Path
import re

WORKFLOWS = [
    ("已有实例改组件",
     ["Component add, remove", "PASS Swift IPC component preview"]),
    ("整合包更新与导出",
     ["Local & online package upgrade", "Prism component rollback"]),
    ("实例环境还原点",
     ["PASS 03 environment capture", "PASS 03/05 combined backup storage", "PASS environment and world backup relocation"]),
    ("跨启动器整合包",
     ["MultiMC, Prism, HMCL, MCBBS", "PASS Swift IPC component preview"]),
    ("存档自动备份",
     ["PASS 05 world auto/manual", "PASS 03/05 combined backup storage"]),
    ("崩溃原因分析",
     ["PASS LF crash analysis", "PASS game and launcher ZIP export", "PASS live task telemetry"]),
    ("登录与皮肤站",
     ["PASS Yggdrasil discovery", "PASS separate site identities"]),
    ("游戏内皮肤与披风",
     ["PASS official skin snapshot", "PASS separate site identities", "PASS account workspace"]),
    ("陶瓦联机",
     ["PASS 09 Terracotta host", "PASS 09 local component"]),
    ("启动器更新",
     ["PASS 10 Mac updater", "PASS 10 signed temporary app"]),
    ("启动参数与实例覆盖",
     ["PASS user JVM/game arguments", "PASS personal launch approval scope", "PASS direct pre-launch command execution"]),
    ("窗口与版本隔离",
     ["PASS isolation switch", "PASS AppKit hide and restore", "PASS isolation defaults"]),
    ("Java 管理",
     ["PASS macOS JDK catalog", "PASS Java import, priority"]),
    ("全局个人游戏设置",
     ["PASS persistent personal template", "PASS Swift personal profile IPC"]),
    ("实例概览操作",
     ["PASS folder rename", "PASS local image thumbnail", "PASS instance settings, favorites"]),
    ("旧版游戏和加载器",
     ["PASS legacy profile migration", "PASS local and simulated CurseForge OptiFabric"]),
    ("组件独立下载",
     ["Forge catalog, consent", "NeoForge catalog, consent", "OptiFine LF pin", "PASS 17 independent component"]),
    ("镜像、下载源和限速",
     ["PASS source ordering", "PASS 18/19 public MCIM", "PASS concurrent transfer limits", "PASS five translated filenames", "PASS first-run language"]),
    ("资源跨平台搜索",
     ["PASS LF combined catalog", "PASS 18/19 public MCIM", "PASS 19/20 verified pairs"]),
    ("资源详情与关系图",
     ["PASS 19/20 verified pairs", "PASS Modrinth + CurseForge stars", "PASS Modrinth and CurseForge release details"]),
    ("安装前审阅",
     ["PASS read-only range inspection", "PASS automatic dependencies", "PASS 18/21 source preferences"]),
    ("收藏批量安装与分享",
     ["PASS 22 favorite share", "PASS read-only range inspection", "PASS map preview, ZIP validation"]),
    ("模组筛选与依赖图",
     ["PASS 23 duplicate mods", "PASS shared dependency index refresh", "PASS 19/20 verified pairs"]),
    ("文件及截图操作",
     ["PASS resource rename", "PASS single, command, shift", "PASS resource export", "PASS dock 370."]),
    ("种子与世界探索器",
     ["PASS native seed, all dimensions", "PASS actual world explorer"]),
    ("投影预览",
     ["PASS Metal render, pixel picking", "PASS Sponge preview", "PASS actual world explorer"]),
    ("启动主页和首次引导",
     ["PASS 27 onboarding resumption", "PASS remote page image", "PASS tour ", "PASS homepage "]),
    ("LivingAgent",
     ["PASS 28 local OpenAI-compatible", "PASS assistant-settings ", "PASS assistant-chat "]),
    ("语言与实验功能",
     ["PASS local language switch", "PASS 29 measured startup stages", "PASS experiments "]),
    ("外观与音频",
     ["PASS 30 offline silent playback", "PASS modern default backdrop", "PASS local video wallpaper"]),
    ("帮助内容",
     ["PASS 31 bundled guides", "PASS local help XML"]),
    ("系统设置与工具箱",
     ["PASS 32 preference export", "PASS toolbox file URL", "PASS game cleanup preview", "PASS manual download model"]),
]


def index(log):
    lines = log.splitlines()
    count = re.findall(r"^PASS ([0-9]+) workbench checks$", log, re.MULTILINE)
    if not count or any(s.startswith(("FAILED ", "Unhandled exception.")) for s in lines):
        raise ValueError("工作台测试缺少完成记录或出现失败")
    if len(WORKFLOWS) != 32:
        raise ValueError("请核对迁移清单")
    workflows = []
    for number, (title, markers) in enumerate(WORKFLOWS, start=1):
        matches = []
        for marker in markers:
            evidence = next((s for s in lines if s.startswith(marker)), None)
            if not evidence:
                raise ValueError(f"{number}. {title} 缺少回归结果 {marker!r}")
            matches.append(evidence)
        workflows.append(dict(group=number, title=title, checks=matches))
    return dict(nativeAssertions=int(count[-1]), workflows=workflows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path, nargs="+")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    data = index("\n".join(p.read_text(encoding="utf-8") for p in args.log))
    args.out.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Indexed {len(data['workflows'])} migration workflows in {args.out.name}.")


if __name__ == "__main__":
    main()
