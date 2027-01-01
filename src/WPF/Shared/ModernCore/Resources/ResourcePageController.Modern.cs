// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
namespace PCLCS;

public sealed partial class ResourcePageController<TInstance, TEntry, TOnline> {
    private string SortToolTip => Kind == 0
        ? "选择排序方式：最后游玩时间（取 level.dat 的 LastPlayed，未知时间排在最后）或文件名。"
        : "选择排序方式：添加时间（取本地创建时间，复制、解压和迁移可能改变它）或文件名。";
}
