// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Presentation.Launch;
using OfflinePlayerUuid = PCLCS.OfflinePlayerUuid;
using Provider = PCL.ModLaunch.McLoginType;

namespace PCL;

internal sealed partial class GlassAccountWorkspace
{
    private string? _identityKey;
    private string? _pendingIdentity;
    private long _pendingIdentitySince;

    // Only display data lives across ticks. Login and selection still resolve their own current sessions.
    private readonly record struct AccountSnapshot(InstanceLogin Instance, Provider Provider, SkinSiteDisplay? Site,
        string Kind, string Name, bool SignedIn, LegacySkinRequest Skin, ImageSource? Avatar,
        IReadOnlyList<string> SavedNames, int UuidRevision, int BindingRevision);

    private AccountSnapshot? _display;
    private (string Player, int Binding, int Avatar, int Uuid, long Until, LegacySkinRequest Skin) _offlineRequest;
    private WeakReference<string>? _namesSource;
    private Provider _namesProvider;
    private IReadOnlyList<string> _savedNames = [];
    private long _nextNamesCheck;

    private IReadOnlyList<string> ReadSavedNames(Provider provider)
    {
        bool microsoft = provider == Provider.Ms;
        string key = microsoft ? "LoginMsJson" : "LoginLegacyName";
        long now = Environment.TickCount64;
        // Account writes invalidate the settings cache. Check the backing store periodically as well,
        // so a different launcher process can edit the list while this workspace remains open.
        string? source = Settings.Entries[key].GetCache(null) as string;
        if (source == null || provider != _namesProvider || now >= _nextNamesCheck) {
            source = Settings.Get<string>(key) ?? "";
            _nextNamesCheck = now + 2000;
        }
        // LoginMsJson contains refresh tokens. Do not extend its lifetime to remember a list of names.
        if (_namesProvider != provider || _namesSource == null || !_namesSource.TryGetTarget(out string? prior) || prior != source) {
            IReadOnlyList<string> names = microsoft ? LauncherAccountSession.SavedMicrosoftNames() : SkinLibraryApplicationService.ReadOfflinePlayers();
            if (!_savedNames.SequenceEqual(names)) _savedNames = names;
            _namesProvider = provider;
            _namesSource = new(source);
        } else _namesSource.SetTarget(source);
        return _savedNames;
    }

    private LegacySkinRequest ReadOfflineRequest(string player, int uuidRevision)
    {
        var store = LauncherApplicationServices.SkinLibrary.Store;
        int avatar = LauncherSkinAvatars.OfflineRevision;
        long now = Environment.TickCount64;
        if (_display is not { Kind: "Legacy" } || _offlineRequest.Player != player || _offlineRequest.Binding != store.OfflineAppearanceRevision ||
            _offlineRequest.Avatar != avatar || _offlineRequest.Uuid != uuidRevision || now >= _offlineRequest.Until) {
            // Resolving the current skin also checks the shared bindings file. Take its revision
            // afterwards so changes to other players reach the deck during this refresh.
            var request = LauncherSkinSessions.Skins.Input("Legacy");
            _offlineRequest = (player, store.OfflineAppearanceRevision, avatar, uuidRevision, now + 5000, request);
        }
        return _offlineRequest.Skin;
    }

    private AccountSnapshot ReadSnapshot()
    {
        var instance = InstanceLogin.Active;
        var provider = LauncherAccountSession.Current;
        var site = GlassSkinSites.CurrentForDisplay();
        bool external = site != null || instance.Method == Provider.Auth;
        bool microsoft = !external && provider == Provider.Ms;
        bool signedIn = microsoft && MicrosoftSignedIn;
        string kind = external ? "Auth" : microsoft ? "Ms" : "Legacy";
        int uuidRevision = kind == "Legacy" ? OfflinePlayerUuid.Revision : 0;
        string player = kind == "Legacy" ? LauncherAccountSession.OfflineName : "";
        LegacySkinRequest skin = site != null
            ? site.Request
            : signedIn ? LauncherSkinSessions.Skins.Input("Ms")
            : player.Length > 0 ? ReadOfflineRequest(player, uuidRevision) : new("", "");
        string name = kind == "Legacy" ? player : skin.Name;
        ImageSource? avatar = string.IsNullOrWhiteSpace(name) ? null : LauncherSkinSessions.Avatar(kind, skin);
        return new(instance, provider, site, kind, name, signedIn, skin, avatar,
            external ? Array.Empty<string>() : ReadSavedNames(provider), uuidRevision,
            player.Length > 0 ? _offlineRequest.Binding : 0);
    }

    internal void Refresh()
    {
        if (_disposed) return;
        if (_choosing != null && !GlassSkinSites.OwnsRoleSelection(this)) {
            CloseSideFlow();
            return;
        }
        if (_selection is { Current: false }) {
            if (_view.IsAccountWorkspaceOpen) _view.SetAccountWorkspaceOpen(false);
            else EndSelection();
            return;
        }
        RefreshLoginProgress();
        if (_libraryOpen) { _library.Refresh(); return; }
        if (_choosing is { } choosing) {
            if (_deckSignature.Length == 0) {
                SetDeckTitle(LauncherText.Get(_selection != null ? "选择角色" : "切换角色"));
                RefreshChoosingDeck(choosing.Site, choosing.Account);
            }
            return;
        }

        var next = ReadSnapshot();
        // Do not skip a pending swap: the same data must be observed again after the settle interval.
        if (_display == next && (_sideMode != SideMode.Identity || _identityKey != null) && _pendingIdentity == null &&
            _deckSignature.Length > 0 && _pendingSignature == null && _typeSignature.Length > 0) return;
        if (next.Kind == "Legacy") {
            if (_display is not { Kind: "Legacy" } previous || previous.BindingRevision != next.BindingRevision) _offlineHeads.Clear();
            else if (previous.Name == next.Name && previous.Skin != next.Skin) _offlineHeads.Remove(next.Name);
        }
        RefreshIdentity(next);
        RefreshTypes(next.Provider, next.Instance, next.Kind == "Auth");
        RefreshDeck(next);
        _display = next;
    }

    private void RefreshIdentity(AccountSnapshot next)
    {
        bool siteMode = next.Kind == "Auth";
        string siteName = next.Site?.SiteName ?? "";
        string method = siteMode
            ? (siteName.Length > 0 ? siteName + LauncherText.Get(" · 外置登录") : LauncherText.Get("外置登录账号"))
            : next.Kind == "Ms" ? (next.SignedIn ? LauncherText.Get("正版账号 · Microsoft") : LauncherText.Get("正版账号 · 未登录")) : LauncherText.Get("离线账号");
        string shownName = string.IsNullOrWhiteSpace(next.Name) ? LauncherText.Get("未登录") : next.Name;
        // Another account (or method) in use: the identity panel swaps in depth instead of changing in place.
        string key = next.Site?.Key ?? string.Join("|", next.Kind, shownName, method, next.Skin.Server, next.Skin.Id);
        bool settled = true;
        if (_sideMode == SideMode.Identity && _identityKey is not null && _identityKey != key)
        {
            // Switching updates the original pages in steps; swap once the new account has held for a moment.
            long now = Environment.TickCount64;
            if (_pendingIdentity != key) { _pendingIdentity = key; _pendingIdentitySince = now; settled = false; ScheduleSettle(); }
            else if (now - _pendingIdentitySince < 160) { settled = false; ScheduleSettle(); }
            else { _pendingIdentity = null; SwapStage(BuildIdentityPanel(), forward: true); }
        }
        else _pendingIdentity = null;
        if (_sideMode == SideMode.Identity && settled) _identityKey = key;
        if (settled)
        {
            _sideName.Text = shownName;
            _sideMethod.Text = method;
            _sideAvatar.Show(next.Avatar);
        }
        bool manage = _selection == null || _fromLauncher;
        _skin.Visibility = manage && (next.Site != null || next.SignedIn) ? Visibility.Visible : Visibility.Hidden;
        _libraryButton.Visibility = manage ? Visibility.Visible : Visibility.Collapsed;
        _edit.Visibility = manage && next.SignedIn ? Visibility.Visible : Visibility.Collapsed;
        _exit.Visibility = (_selection == null && siteMode || manage && next.SignedIn) ? Visibility.Visible : Visibility.Hidden;
        string exitTip = siteMode ? LauncherText.Get("切换外置登录服务器") : LauncherText.Get("切换账号");
        if (!Equals(_exit.ToolTip, exitTip)) { _exit.ToolTip = exitTip; AutomationProperties.SetName(_exit, exitTip); }
    }

    private bool SiteMode => InstanceLogin.Active.Method == Provider.Auth || GlassSkinSites.CurrentForDisplay() is not null;
    private bool MicrosoftSignedIn => LauncherAccountSession.MicrosoftSignedIn;

    private void RefreshTypes(Provider provider, InstanceLogin choice, bool siteMode)
    {
        bool external = siteMode || _sideMode != SideMode.Identity;
        string signature = $"{provider}:{external}:{choice.Value}";
        if (signature == _typeSignature) return;
        _typeSignature = signature;
        _types.Children.Clear();
        bool Visible(ModLaunch.McLoginType type) => choice.Allows(type) && (_selection == null || _selection.Method == type);
        if (Visible(ModLaunch.McLoginType.Ms)) AddType("正版", ModLaunch.McLoginType.Ms);
        if (Visible(ModLaunch.McLoginType.Legacy)) AddType("离线", ModLaunch.McLoginType.Legacy);
        // One bubble for every third-party (Yggdrasil) server: it opens the server list on the side card.
        var externalPill = Pill("外置登录", external ? PillKind.Primary : PillKind.Plain, () => { if (!_siteBusy && _sideMode != SideMode.Servers) OpenServers(); });
        externalPill.Margin = new Thickness(0, 0, 6, 0);
        externalPill.ToolTip = LauncherText.Get("Yggdrasil 外置登录（如 LittleSkin）");
        if (Visible(ModLaunch.McLoginType.Auth)) _types.Children.Add(externalPill);

        void AddType(string label, ModLaunch.McLoginType type) {
            var segment = Pill(label, provider == type && !external ? PillKind.Primary : PillKind.Plain, () => UseMethod(type));
            segment.Margin = new Thickness(0, 0, 6, 0);
            _types.Children.Add(segment);
        }
    }

    private string? _pendingSignature;
    private string? _followedCurrent;

    private long _pendingSince;
    private System.Windows.Threading.DispatcherTimer? _settle;

    private void ScheduleSettle()
    {
        _settle ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(200), System.Windows.Threading.DispatcherPriority.Normal,
            (_, _) => {
                _settle!.Stop();
                // An async sign-in can schedule another settle after the workspace was
                // dismissed. Don't poll a different instance behind the closed page.
                if (!_disposed && _view.IsAccountWorkspaceOpen) Refresh();
            }, _deck.Dispatcher) { IsEnabled = false };
        _settle.Stop(); _settle.Start();
    }

    // ---------- Login progress ----------

    // Microsoft sign-in reports one overall progress value (no per-step names), so the caption stays general.
    private bool _loginProgressVisible;

    private void RefreshLoginProgress()
    {
        if (_siteBusy) { _loginProgressVisible = true; _loginTide.Update(true, _siteProgress, _siteCaption); return; }
        var loader = ModLaunch.McLoginMsLoader;
        bool active = loader is not null && loader.State == ModBase.LoadState.Loading;
        if (!active && !_loginProgressVisible) return;
        _loginProgressVisible = active;
        double progress = active ? Math.Clamp(loader!.Progress, 0, 1) : 0;
        _loginTide.Update(active, progress, progress < .9 ? LauncherText.Get("正在登录 Microsoft 账号") : LauncherText.Get("即将完成"));
    }
}
