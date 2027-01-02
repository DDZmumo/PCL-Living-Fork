// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
namespace PCL;

internal sealed record ShellStylePalette(string Panel, string Block, string Accent, string Soft);

/// <summary>Device-independent geometry for the workbench and classic style tiles.</summary>
internal static class ShellStyleLayout
{
    internal const double Width = 160, Height = 100;
    internal delegate void Paint(double x, double y, double width, double height, double radius, string brush);

    internal static void Draw(bool classic, ShellStylePalette palette, Paint block)
    {
        if (classic) DrawClassic(block, palette); else DrawWorkbench(block, palette);
    }

    private static void DrawWorkbench(Paint block, ShellStylePalette palette)
    {
        block(4, 8, 16, 88, 5, palette.Panel);                       // rail
        for (int index = 0; index < 4; index++) block(8, 16 + index * 11, 8, 6, 2, index == 0 ? palette.Accent : palette.Block);
        block(8, 84, 8, 8, 4, palette.Soft);                       // account head
        block(24, 8, 128, 88, 6, palette.Panel);                    // body
        block(30, 15, 38, 74, 4, palette.Block);                    // side panel
        block(41, 30, 16, 16, 3, palette.Soft);                     // instance icon
        block(35, 52, 28, 4, 2, palette.Soft);
        block(36, 62, 26, 9, 4.5, palette.Accent);                  // launch button
        block(74, 15, 72, 18, 3, palette.Block);                    // content tiles
        block(74, 37, 72, 18, 3, palette.Block);
        block(74, 59, 34, 30, 3, palette.Block);
        block(112, 59, 34, 30, 3, palette.Block);
        block(126, 3, 31, 10, 5, palette.Soft);                     // window-button capsule
    }

    private static void DrawClassic(Paint block, ShellStylePalette palette)
    {
        block(4, 8, 152, 88, 5, palette.Panel);                     // window
        block(4, 8, 152, 17, 5, palette.Accent);                    // title bar
        block(4, 18, 152, 7, 0, palette.Accent);                    //   (square bottom edge)
        block(9, 14, 14, 5, 2, palette.Soft);                       //   logo
        for (int index = 0; index < 5; index++) block(52 + index * 15, 14, 11, 5, 2.5, index == 0 ? palette.Panel : palette.Soft);
        block(9, 30, 42, 60, 4, palette.Block);                     // sidebar card
        for (int index = 0; index < 4; index++) block(14, 37 + index * 10, index == 0 ? 30 : 26, 5, 2, index == 0 ? palette.Accent : palette.Soft);
        block(56, 30, 95, 26, 4, palette.Block);                    // cards
        block(61, 36, 30, 4, 2, palette.Soft);
        block(56, 60, 95, 30, 4, palette.Block);
        block(61, 66, 40, 4, 2, palette.Soft);
        block(120, 78, 26, 7, 3.5, palette.Accent);
    }
}
