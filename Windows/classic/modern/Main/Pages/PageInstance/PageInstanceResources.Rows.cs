// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Windows;
using ResourceRow = PCLCS.IResourcePageRow<PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;
using ResourceTile = PCLCS.IResourcePageThumbnail<PCL.InstanceResourceEntry>;
using ResourceRowActions = PCLCS.ResourcePageRowActions<PCL.InstanceResourceEntry, PCL.InstanceResourceOnlineInfo>;

namespace PCL
{
    public partial class PageInstanceResources
    {
        private void RefreshResourceToolbar()
        {
            Controller?.RefreshResourceToolbar();
        }

        private sealed class RowAdapter : ResourceRow
        {
            private readonly MyLocalModItem Row;
            private readonly MyIconButton Preview;
            private readonly MyIconButton UpdateLock;
            private readonly bool SaveRow;
            public RowAdapter(PageInstanceResources Page, ResourceRowActions Actions)
            {
                Row = new MyLocalModItem()
                {
                    SelectionBar = Page.CardSelect
                };
                Row.Changed += (Sender, e) =>
                {
                    if (Actions.SelectionChanged(this))
                        e.Handled = true;
                };
                SaveRow = Page.Kind == InstanceResourceKind.Saves;
                Row.Click += (_, args) =>
                {
                    if (SaveRow && Entry is { IsDirectory: true } && Page.Controller.SelectedPaths.Count == 0 &&
                        System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
                    {
                        args.Handled = true;
                        Page.PreviewSave(Entry);
                    }
                    else Actions.Click(this);
                };
                Row.MouseRightButtonUp += (Sender, e) => Actions.Details(Row.ResourceEntry);
                Row.ResourceUpdateRequested = new Action(() => Actions.Update(Row.ResourceEntry));
                Row.ResourceDetailsRequested = new Action(() => Actions.Details(Row.ResourceEntry));
                if (Page.Kind == InstanceResourceKind.Schematics)
                    Row.ResourceFolderRequested = () => Actions.EnterFolder(Row.ResourceEntry);
                var buttons = NativeRowButtons(Page, Row, Actions, out Preview);
                if (InstanceResourceUpdates.Supported(Page.Kind)) {
                    UpdateLock = new MyIconButton();
                    UpdateLock.Click += (_, _) => Actions.ToggleUpdateLock(Row.ResourceEntry);
                    buttons.Insert(0, UpdateLock);
                }
                Row.Buttons = buttons;
                Row.MouseLeftButtonDown += (Sender, e) =>
                {
                    if (!SaveRow && e.ClickCount == 2)
                        Actions.EnterFolder(Row.ResourceEntry);
                };
            }

            public FrameworkElement Element
            {
                get
                {
                    return Row;
                }
            }

            public InstanceResourceEntry Entry
            {
                get
                {
                    return Row.ResourceEntry;
                }
            }

            public bool Checked
            {
                get
                {
                    return Row.Checked;
                }

                set
                {
                    Row.Checked = value;
                }
            }

            public void Bind(InstanceResourceEntry Value, InstanceResourceOnlineInfo Info)
            {
                Row.BindResource(Value, Info);
                if (UpdateLock != null) {
                    UpdateLock.Visibility = Value.IsDirectory ? Visibility.Collapsed : Visibility.Visible;
                    LocalResourceUi.SetUpdateLock(UpdateLock, PCLCS.ResourceUpdateLocks.IsLocked(Value.FullPath));
                }
                if (Preview != null) Preview.Visibility = (SaveRow ? Value.IsDirectory : !Value.IsDirectory && SchematicKit.SchematicFormats.IsSchematicFile(Value.FullPath))
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static List<MyIconButton> NativeRowButtons(PageInstanceResources page, MyLocalModItem Row, ResourceRowActions Actions, out MyIconButton previewButton)
        {
            var Kind = page.Kind;
            previewButton = null;
            var Buttons = new List<MyIconButton>();
            if (Actions.CanPlay())
            {
                var Play = new MyIconButton()
                {
                    Logo = LocalResourceUi.PlayLogo,
                    LogoScale = 0.9d,
                    ToolTip = "启动此版本并直接进入存档"
                };
                Play.Click += (Sender, Args) => Actions.Play(Row.ResourceEntry);
                Buttons.Add(Play);
            }

            if (Kind == InstanceResourceKind.Saves)
            {
                var map = previewButton = new MyIconButton { Logo = ClassicTools.MapGlyph, LogoScale = .9, ToolTip = LauncherText.Get("地图预览") };
                map.Click += (_, _) => page.PreviewSave(Row.ResourceEntry);
                Buttons.Add(map);
            }
            if (Kind == InstanceResourceKind.Schematics)
            {
                var preview = previewButton = new MyIconButton { Visibility = Visibility.Collapsed, Logo = LocalResourceUi.PlayLogo, ToolTip = LauncherText.Get("3D 投影预览") };
                preview.Click += (_, _) => {
                    if (Row.ResourceEntry is { IsDirectory: false } entry && PageInstanceLeft.Instance is { } instance)
                        ClassicOverlay.ShowSchematic(ModMain.FrmMain, entry, token => LauncherSchematicApplication.PreviewAsync(instance, entry, token));
                };
                Buttons.Add(preview);
            }
            var Details = new MyIconButton()
            {
                Logo = ModBase.Logo.IconButtonInfo,
                ToolTip = Kind == InstanceResourceKind.Screenshots ? LauncherText.Get("预览截图") : LauncherText.Get("详情")
            };
            Details.Click += (Sender, Args) => Actions.Details(Row.ResourceEntry);
            Buttons.Add(Details);
            var Open = new MyIconButton()
            {
                Logo = ModBase.Logo.IconButtonOpen,
                LogoScale = 1.05d,
                ToolTip = LauncherText.Get("打开文件位置")
            };
            Open.Click += (Sender, Args) => Actions.Open(Row.ResourceEntry);
            Buttons.Add(Open);
            var Rename = new MyIconButton()
            {
                Logo = ModBase.Logo.IconButtonEdit,
                ToolTip = LauncherText.Get("重命名")
            };
            Rename.Click += (Sender, Args) => Actions.Rename(Row.ResourceEntry);
            Buttons.Add(Rename);
            var Delete = new MyIconButton()
            {
                Logo = ModBase.Logo.IconButtonDelete,
                ToolTip = LauncherText.Get("删除")
            };
            Delete.Click += (Sender, Args) => Actions.Delete(Row.ResourceEntry);
            Buttons.Add(Delete);
            return Buttons;
        }

        private sealed class ThumbnailAdapter : ResourceTile
        {
            private readonly MyScreenshotItem Tile;
            public ThumbnailAdapter(Action<ResourceTile> Changed, Action<InstanceResourceEntry, int> Clicked, FrameworkElement Viewport)
            {
                Tile = new MyScreenshotItem();
                Tile.Changed += (Sender) => Changed(this);
                Tile.ClickRequested += (Sender, Count) => Clicked(Sender.Entry, Count);
            }

            public FrameworkElement Element
            {
                get
                {
                    return Tile;
                }
            }

            public InstanceResourceEntry Entry
            {
                get
                {
                    return Tile.Entry;
                }
            }

            public bool Checked
            {
                get
                {
                    return Tile.Checked;
                }

                set
                {
                    Tile.Checked = value;
                }
            }

            public void Bind(InstanceResourceEntry Value)
            {
                Tile.Bind(Value);
            }

            public void UpdateViewport(FrameworkElement Viewport)
            {
                Tile.UpdateViewport(Viewport);
            }

            public void ReleaseThumbnail()
            {
                Tile.ReleaseThumbnail();
            }
        }
    }
}
