// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System.Windows;

namespace PCLCS;

public sealed partial class ResourcePageController<TInstance, TEntry, TOnline> {
    private string SortToolTip => Kind == 0
        ? "点击切换最后游玩时间的正序／倒序；倒序为最近游玩在前。时间取 level.dat 的 LastPlayed，未知时间排在最后。"
        : "点击切换添加时间的正序／倒序；倒序为最近添加在前。时间取本地创建时间，复制、解压和迁移可能改变它。";

    partial void UpdateSelectionMargin(int count) =>
        View.CardList.Element.Margin = new Thickness(0, 0, 0, count > 0 ? 95 : 15);
}
