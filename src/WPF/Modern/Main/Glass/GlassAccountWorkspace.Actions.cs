// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OfflinePlayerUuid = PCLCS.OfflinePlayerUuid;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    private void UseMethod(ModLaunch.McLoginType target)
    {
        if (_siteBusy || !LauncherAccountSession.SelectPrimary(target)) return;
        if (_sideMode != SideMode.Identity) CloseSideFlow();
        else Refresh();
    }

    // ---------- Delete ----------

    // Removes a saved account the same way the original account list's delete button does, then lifts its card away
    // and lets the stack close the gap. Deleting the account in use signs out of it first.
    private void Delete(string name, bool microsoft)
    {
        FrameworkElement? card = _cards.FirstOrDefault(item => AutomationProperties.GetName(item) == name);
        try
        {
            if (!LauncherAccountSession.RemoveSavedAccount(name, microsoft)) return;
        }
        catch (Exception error)
        {
            Logger.Error(error, "删除账号失败", LogBehavior.Toast);
            return;
        }
        if (card is null) { Refresh(); return; }
        int index = _cards.IndexOf(card);
        _cards.Remove(card);
        if (_dots.Children.Count > 0) _dots.Children.RemoveAt(_dots.Children.Count - 1);
        Leave(card, below: false);
        // The stack closes the gap on its own spring; the next refresh only rebuilds if more than this card changed.
        _front = Math.Clamp(index <= _front ? _front - (index < _front ? 1 : 0) : _front, 0, Math.Max(0, _cards.Count - 1));
        _deckMotion.Retarget(_front);
        _deckSignature = string.Empty;
        _skipNextRebuildIfSame = true;
        Refresh();
    }

    private bool _skipNextRebuildIfSame;

    private void EditOfflineUuid(string player)
    {
        bool CanEdit() => !_disposed && !_siteBusy && !SiteMode &&
            LauncherAccountSession.Current == ModLaunch.McLoginType.Legacy &&
            (LauncherAccountSession.OfflineName == player ||
             SkinLibraryApplicationService.ReadOfflinePlayers().Contains(player, StringComparer.Ordinal)) &&
            LauncherAccountSession.CanChangeAccount();
        if (!CanEdit()) return;
        var editor = new OfflineUuidEditor(player);
        if (ModMain.MyMsgBoxConfirmContent("", LauncherText.Format("{0} 的离线 UUID", player),
            LauncherText.Get("保存"), () => editor, LauncherText.Get("取消"), IsWarn: false) != 1 ||
            !editor.CanConfirm || !CanEdit()) return;
        try { editor.Save(); }
        catch (Exception error) { Logger.Warn(error, LauncherText.Get("未能保存离线 UUID。"), LogBehavior.Toast); return; }
        _offlineHeads.Remove(player);
        if (LauncherAccountSession.OfflineName == player) LauncherAccountSession.LoadActiveSkin(force: true);
        Refresh();
        ModMain.Hint(LauncherText.Get("离线 UUID 已更新。"), ModMain.HintType.Green);
    }

    internal sealed class OfflineUuidEditor : StackPanel, IGlassDialogContent, IGlassDialogConfirmation
    {
        private readonly string _player;
        private readonly TextBox _input;
        private readonly string _original, _default;
        public double PreferredWidth => 490;
        public bool CanConfirm { get; private set; }
        public event EventHandler? ConfirmationChanged;

        internal OfflineUuidEditor(string player)
        {
            _player = player;
            _original = OfflinePlayerUuid.Get(player);
            _default = OfflinePlayerUuid.GetDefault(player);
            _input = GlassDialogControls.TextBox(_original);
            _input.FontFamily = GlassControls.MonoFont;
            AutomationProperties.SetName(_input, "UUID");
            Children.Add(_input);
            var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
            var reset = GlassControls.Command(LauncherText.Get("恢复默认"), () => _input.Text = _default,
                size: GlassControls.Size.Compact);
            DockPanel.SetDock(reset, Dock.Right);
            bottom.Children.Add(reset);
            var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            bottom.Children.Add(feedback);
            Children.Add(bottom);
            Children.Add(GlassDialogControls.Notice(LauncherText.Get("更改 UUID 后，原存档或服务器可能将你视为新玩家，背包和进度可能不同。建议先备份存档。"), DialogTone.Warning));
            _input.TextChanged += (_, _) => Validate();
            Validate();
            void Validate()
            {
                bool valid = OfflinePlayerUuid.TryNormalize(_input.Text, out string value);
                feedback.Text = LauncherText.Get(valid ? "修改将在下次启动时生效，所有使用此离线角色的实例都会受影响。" : "请输入 32 位十六进制 UUID，可带连字符。");
                feedback.SetResourceReference(TextBlock.ForegroundProperty, valid ? "GlassPresentationSecondary" : "GlassPresentationDangerText");
                CanConfirm = valid && !string.Equals(value, _original, StringComparison.OrdinalIgnoreCase);
                ConfirmationChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        internal void Save()
        {
            if (!CanConfirm || !OfflinePlayerUuid.TryNormalize(_input.Text, out string value)) return;
            if (string.Equals(value, _default, StringComparison.OrdinalIgnoreCase)) OfflinePlayerUuid.Reset(_player);
            else OfflinePlayerUuid.Set(_player, value);
        }
    }

    // ---------- Account actions ----------

    private void UseMicrosoft(string name) => _ = SignInMicrosoft(name);
    private void AddMicrosoft() => _ = SignInMicrosoft(null);

    private Task SignInMicrosoft(string? name) {
        if (_siteBusy || _selection is { Current: false }) return Task.CompletedTask;
        var request = _selection;
        var login = LauncherAccountSession.SignInMicrosoftAsync(name);
        // A normal login must not retain its initiating workspace or window.
        return request == null ? login : FinishPickerLogin(request, login);
    }

    private async Task FinishPickerLogin(InstanceLogin.AccountChoice request, Task<bool> login) {
        bool signedIn = await login.ConfigureAwait(false);
        if (_view.Dispatcher.HasShutdownStarted) return;
        await _view.Dispatcher.InvokeAsync(() => {
            if (_disposed || request != _selection || request is { Current: false }) return;
            Refresh();
            if (signedIn) CompleteSelection(request);
        }).Task.ConfigureAwait(false);
    }

    private void UseOffline(string name) {
        try {
            var request = _selection;
            if (request is { Current: false }) return;
            bool selected = LauncherAccountSession.SelectOffline(name);
            Refresh();
            if (selected) CompleteSelection(request);
        } catch (Exception error) { Logger.Error(error, "切换离线账号失败", LogBehavior.Toast); }
    }

    private void OpenSkinMenu() {
        if (!SiteMode && (LauncherAccountSession.Current != ModLaunch.McLoginType.Ms || !MicrosoftSignedIn)) return;
        var menu = new GlassActionMenu(_skin, DarkText) { CanActivateOwner = () => !_disposed };
        if (SiteMode) {
            menu.AddCommand("刷新", () => LauncherSkinSessions.RefreshCache(LauncherSkinLoaders.SkinAuth));
        } else {
            menu.AddCommand("刷新皮肤", () => LauncherSkinSessions.RefreshCache(LauncherSkinLoaders.SkinMs));
            menu.AddSeparator();
            menu.AddCommand("使用 CDKEY 兑换奖励", () => ModBase.OpenWebsite("https://www.minecraft.net/zh-hans/redeem"));
        }
        menu.Show();
    }

    private void OpenEditMenu() {
        if (LauncherAccountSession.Current != ModLaunch.McLoginType.Ms || !MicrosoftSignedIn) return;
        var menu = new GlassActionMenu(_edit, DarkText) { CanActivateOwner = () => !_disposed };
        menu.AddCommand("修改密码", () => ModBase.OpenWebsite("https://account.live.com/password/Change"));
        menu.AddCommand("修改玩家名", () => ModBase.OpenWebsite("https://www.minecraft.net/zh-hans/msaprofile/mygames/editprofile"));
        menu.Show();
    }

    private void SignOut() {
        if (SiteMode) { if (!_siteBusy) OpenServers(); return; }
        if (LauncherAccountSession.Current == ModLaunch.McLoginType.Ms && MicrosoftSignedIn)
            LauncherAccountSession.SignOutMicrosoft();
        Refresh();
    }
}
