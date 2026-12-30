// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    // After signing in on a skin site: the account whose character is still to be chosen (shown on the right deck).
    private (SkinSite Site, SkinSiteAccount? Account)? _choosing;
    private CancellationTokenSource? _choosingHeads;

    private void CancelChoosingHeads()
    {
        _choosingHeads?.Cancel();
        _choosingHeads?.Dispose();
        _choosingHeads = null;
    }

    // ---------- Choosing a character ----------

    private void BeginChoosing(SkinSite site, SkinSiteAccount? account)
    {
        // The picker can outlive the open page. Keep the profile list without its login credentials.
        int index = account == null ? -1 : site.Accounts.IndexOf(account);
        if (account != null && index < 0) return;
        site = SkinSiteDisplay.CopyForDisplay(site);
        account = index < 0 ? null : site.Accounts[index];
        GlassSkinSites.BeginRoleSelection(this);
        _choosing = (site, account);
        _deckSignature = string.Empty;
        SetSideMode(SideMode.Characters, WaitingPanel(site, account), forward: true);
        Refresh();
    }

    // Left card while the character is being chosen: an empty head slot breathing softly, "等待选择角色", and the
    // site and account it belongs to.
    private FrameworkElement WaitingPanel(SkinSite site, SkinSiteAccount? account)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var slot = AvatarPlaceholder(84);
        ModTheme.WatchPulse(slot, .45, 1.1);
        panel.Children.Add(slot);
        var title = Text(LauncherText.Get("等待选择角色"), 19, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 14, 0, 0);
        var note = Text(account is null || Settings.Get<bool>("UiLauncherEmail") ? site.Name : (site.Name.Length > 0 ? site.Name + " · " : "") + account.Username, 12.5, FontWeights.Normal, secondary: true);
        note.HorizontalAlignment = HorizontalAlignment.Center; note.Margin = new Thickness(0, 4, 0, 0); note.TextTrimming = TextTrimming.CharacterEllipsis; note.MaxWidth = 220;
        var hint = Text(LauncherText.Get("在右侧选择要使用的角色"), 12, FontWeights.Normal, secondary: true);
        hint.HorizontalAlignment = HorizontalAlignment.Center; hint.Margin = new Thickness(0, 18, 0, 0); hint.Opacity = .8;
        panel.Children.Add(title); panel.Children.Add(note); panel.Children.Add(hint);

        var back = IconButton(ChevronLeft, LauncherText.Get(_selection is { ChooseServer: false } ? "返回" : "返回外置登录"), () => {
            if (_siteBusy) return;
            if (_selection is { ChooseServer: false }) _view.SetAccountWorkspaceOpen(false);
            else OpenServers(forward: false);
        }, 30);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.VerticalAlignment = VerticalAlignment.Top;
        back.Margin = new Thickness(4, 26, 0, 0);
        return new Grid { Children = { panel, back } };
    }

    // The account's characters as the deck: the usual stack, each card with the site's head and "选择此角色".
    private void RefreshChoosingDeck(SkinSite site, SkinSiteAccount? account)
    {
        var candidates = account is null ? GlassSkinSites.Characters(site) :
            account.Profiles.Select(profile => new SkinSiteCharacter(site, account, profile));
        _pendingSignature = null;
        _deckSignature = "choose";
        double delay = ClearDeck();
        CancelChoosingHeads();
        _choosingHeads = new CancellationTokenSource();
        foreach (SkinSiteCharacter character in candidates)
            _cards.Add(ChoiceCard(character, _choosingHeads.Token));
        ShowDeck(0, delay);
    }

    private FrameworkElement ChoiceCard(SkinSiteCharacter character, CancellationToken cancellationToken)
    {
        var body = new DeckProfile();
        var slot = AvatarPlaceholder(DeckAvatarSize);
        _ = ShowFetchedHead(slot, () => GlassSkinSites.Head(character.Site.Server, character.Profile.Id, cancellationToken), cancellationToken);
        body.Children.Add(slot);
        var title = Text(character.Profile.Name, 19, FontWeights.SemiBold); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 16, 0, 0); title.TextTrimming = TextTrimming.CharacterEllipsis;
        var subtitle = Text(character.Site.Name.Length > 0 ? character.Site.Name : LauncherText.Get("外置登录角色"), 12.5, FontWeights.Normal, secondary: true); subtitle.HorizontalAlignment = HorizontalAlignment.Center; subtitle.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(title); body.Children.Add(subtitle);
        var choose = Pill(LauncherText.Get("选择此角色"), PillKind.Primary, () =>
        {
            if (_siteBusy) return;
            _ = ChooseAsync(character);
        });
        choose.HorizontalAlignment = HorizontalAlignment.Center; choose.Margin = new Thickness(0, 22, 0, 0);
        body.Children.Add(choose);
        return DeckCard(body, character.Profile.Name);
    }

    private async System.Threading.Tasks.Task ChooseAsync(SkinSiteCharacter character)
    {
        if (!await UseCharacterAsync(character, fromSideFlow: false)) return;
        _rebuildInstantly = false;
        CloseSideFlow();
    }

    private void UseCharacter(SkinSiteCharacter character) => _ = UseCharacterAsync(character, fromSideFlow: _sideMode != SideMode.Identity);

    // Bind the saved session to the selected role before exposing it as the launch account.
    private async System.Threading.Tasks.Task<bool> UseCharacterAsync(SkinSiteCharacter character, bool fromSideFlow)
    {
        var request = _selection;
        bool OwnerClosed() => _disposed || _view.IsClosing || request != _selection || request is { Current: false };
        if (_siteBusy || OwnerClosed()) return false;
        try
        {
            SetSiteBusy(true, .4, LauncherText.Format("正在切换到 {0}", character.Profile.Name));
            if (!await LauncherAccountSession.SelectExternalCharacterAsync(this, character, _view.Dispatcher, OwnerClosed) || OwnerClosed()) return false;
            SetSiteBusy(true, .85, LauncherText.Get("即将完成"));
            LauncherAccountSession.LoadActiveSkin(force: true);
            SetSiteBusy(false);
            if (fromSideFlow) CloseSideFlow();
            else Refresh();
            CompleteSelection(request);
            return true;
        }
        catch (SkinSiteException failure) {
            if (!OwnerClosed()) ModMain.Hint(LauncherText.Format("切换外置登录角色失败：{0}", failure.Message), ModMain.HintType.Red);
            return false;
        }
        catch (Exception failure) {
            if (!OwnerClosed()) Logger.Error(failure, "切换外置登录角色失败", LogBehavior.Toast);
            return false;
        }
        finally { if (_siteBusy && !OwnerClosed()) SetSiteBusy(false); }
    }
}
