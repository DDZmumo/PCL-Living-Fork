using System;
using System.Collections.Generic;
using System.Windows;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic.CompilerServices;
using PCLCS.Applications;
using PCLCS.Validation;
using PCLLF.Presentation.Controls;

namespace PCLLF.Presentation.Accounts;

public sealed class LegacyLoggedInView {
    public Action<string> SetName = null!, SetEmail = null!;
    public Action<bool> ShowEmail = null!;
    public Action StartSkin = null!, OpenEditMenu = null!, OpenSkinMenu = null!, SaveSkin = null!, RefreshSkin = null!, ChangeCape = null!;
    public Func<FrameworkElement> EditButton = null!, ExitButton = null!, ButtonsPanel = null!;
    public Func<bool> EditMenuOpen = null!, SkinMenuOpen = null!, DataMouseOver = null!;
    public Func<SkinLibraryTexture?> SelectSkin = null!;
    public Action RefreshUploadedSkin = null!;
}

public sealed class LegacyLoggedInPage<TLegacy, TMs, TServer> {
    private readonly LegacyLoginHost<TLegacy, TMs, TServer> host;
    private readonly LegacyLoggedInView view;
    private readonly string kind;
    private bool isChanging;
    private ControlAnimations Animations => ControlServices.Current.Animations;
    public LegacyLoggedInPage(LegacyLoginHost<TLegacy, TMs, TServer> host, LegacyLoggedInView view, string Kind) { this.host = host; this.view = view; kind = Kind; }
    public void Loaded() => view.StartSkin();
    public void Reload(bool KeepInput) {
        view.SetName(host.ReadString("Cache" + kind + "Name"));
        if (kind == "MsV2") return;
        view.SetEmail(host.ReadString("Cache" + kind + "Username")); view.ShowEmail(!host.ReadBoolean("UiLauncherEmail"));
        if (kind == "Auth") Loaded();
    }
    public TServer GetServerLoginData() {
        Dictionary<string, object?> cached = host.AccountSnapshot("Cache" + kind);
        string? server = kind == "Auth" ? PCLCS.AuthlibEndpoint.ForServer(host.HasSelectedInstance() ? host.ReadInstanceString("VersionServerAuthServer") : Conversions.ToString(cached["CacheAuthServerServer"])) :
            "https://auth.mc-user.com:233/" + (host.HasSelectedInstance() ? host.ReadInstanceString("VersionServerNide") : Conversions.ToString(cached["CacheNideServer"])) + "/authserver";
        bool scoped = kind != "Auth" || PCLCS.AuthlibEndpoint.Same(server, cached.GetValueOrDefault(PCLCS.AuthlibEndpoint.CredentialServerSetting) as string);
        return host.CreateServer(new LegacyLoginInput { Token = kind, BaseUrl = server, UserName = scoped ? Conversions.ToString(cached["Cache" + kind + "Username"]) : "", Password = scoped ? Conversions.ToString(cached["Cache" + kind + "Pass"]) : "", Description = kind == "Auth" ? "Authlib-Injector" : "统一通行证" });
    }
    public void ShowPanel() {
        if (kind == "MsV2") { Animations.Start(new[] { Animations.Opacity(view.ButtonsPanel(), 1 - view.ButtonsPanel().Opacity, new(120)) }, "PageLoginMsSkin Button"); return; }
        Animations.Start(new[] {
            Animations.Opacity(view.EditButton(), 1 - view.EditButton().Opacity, new(80)), Animations.Height(view.EditButton(), 25.5 - view.EditButton().Height, new(140, ease: ControlEase.OutFluent)), Animations.Height(view.EditButton(), -1.5, new(50, 140, ControlEase.InFluent)),
            Animations.Opacity(view.ExitButton(), 1 - view.ExitButton().Opacity, new(80)), Animations.Height(view.ExitButton(), 25.5 - view.ExitButton().Height, new(140, ease: ControlEase.OutFluent)), Animations.Height(view.ExitButton(), -1.5, new(50, 140, ControlEase.InFluent))
        }, "PageLogin" + kind + "Skin Button");
    }
    public void HidePanel() {
        if (kind == "MsV2") {
            if (view.EditMenuOpen() || view.SkinMenuOpen() || view.DataMouseOver()) return;
            Animations.Start(new[] { Animations.Opacity(view.ButtonsPanel(), -view.ButtonsPanel().Opacity, new(120)) }, "PageLoginMsSkin Button"); return;
        }
        Animations.Start(new[] {
            Animations.Opacity(view.EditButton(), -view.EditButton().Opacity, new(120, ease: ControlEase.OutFluent)), Animations.Height(view.EditButton(), 14 - view.EditButton().Height, new(120, ease: ControlEase.InFluent)),
            Animations.Opacity(view.ExitButton(), -view.ExitButton().Opacity, new(120, ease: ControlEase.OutFluent)), Animations.Height(view.ExitButton(), 14 - view.ExitButton().Height, new(120, ease: ControlEase.InFluent))
        }, "PageLogin" + kind + "Skin Button");
    }
    public void OpenEditMenu() => view.OpenEditMenu();
    public void EditClick(Func<TServer> GetLoginData, Action Reload) {
        if (kind == "MsV2") { view.OpenEditMenu(); return; }
        if (host.MainLogin.State() == LegacyLoginTaskState.Loading) {
            Logger.Warn("要求更换角色，但登录加载器繁忙");
            bool reselecting = host.IsReselectingServer(host.MainLogin.Input());
            host.Hint(reselecting ? "正在尝试更换，请稍候！" : "正在登录中，请稍后再更换角色！", reselecting ? LegacyLoginHint.Default : LegacyLoginHint.Red); return;
        }
        host.Hint("正在尝试更换，请稍候！", LegacyLoginHint.Default);
        try { host.SaveAccountGroup(new Dictionary<string, object?> { ["CacheAuthUuid"] = "", ["CacheAuthName"] = "" }); }
        catch (Exception) { Logger.Error("角色选择状态未能保存，原有状态已保留。", LogBehavior.Toast); return; }
        host.RunInThread(() => {
            try { TServer data = GetLoginData(); host.ForceReselectProfile(data, true); host.MainLogin.Wait(data, true); host.RunInUi(Reload); }
            catch (Exception error) { Logger.Error(error, "更换角色失败", LogBehavior.Toast); }
        });
    }
    public void ExitLogin() {
        try {
            var provider = kind == "MsV2" ? PCLCS.Applications.AccountProvider.Microsoft :
                kind == "Auth" ? PCLCS.Applications.AccountProvider.Auth : PCLCS.Applications.AccountProvider.Nide;
            host.SignOut(provider);
            host.RefreshLaunchPage(false, true);
        } catch (Exception) { Logger.Error("退出登录未能保存，原有账号状态已保留。请稍后重试。", LogBehavior.Toast); }
    }
    public void SkinClick() {
        if (kind == "MsV2") { view.OpenSkinMenu(); return; }
        if (kind == "Nide") host.OpenWebsite("https://login.mc-user.com:233/" + (host.HasSelectedInstance() ? host.ReadInstanceString("VersionServerNide") : host.ReadString("CacheNideServer")) + "/skin");
        else { string address = host.HasSelectedInstance() ? host.ReadInstanceString("VersionServerAuthRegister") : host.ReadString("CacheAuthServerRegister"); if (string.IsNullOrEmpty(new LegacyValidateHttp().Validate(address))) host.OpenWebsite(address.Replace("/auth/register", "/user/closet")); }
    }
    public async void SkinEditClick() {
        if (isChanging) { host.Hint("正在更改皮肤中，请稍候！", LegacyLoginHint.Default); return; }
        isChanging = true;
        try {
            // A modal file picker can pump account changes. Pin the target before opening it.
            var edit = host.BeginAppearance();
            var texture = view.SelectSkin();
            if (texture is null) return;
            host.Hint("正在更改皮肤……", LegacyLoginHint.Default);
            await edit.UploadAsync(texture);
            if (!edit.IsCurrent) return;
            view.RefreshUploadedSkin();
            host.Hint("更改皮肤成功！", LegacyLoginHint.Green);
        } catch (OperationCanceledException) {
            host.Hint("更改皮肤已取消。", LegacyLoginHint.Default);
        } catch (Exception error) {
            if (error.IsBadNetwork()) host.Hint("更改皮肤失败：连接 Mojang 服务器超时，请稍后再试，或使用 VPN 改善网络环境", LegacyLoginHint.Red);
            else Logger.Error(error, "更改皮肤失败", LogBehavior.Toast);
        } finally { isChanging = false; }
    }
    public void SaveSkin() => view.SaveSkin();
    public void RefreshSkin() => view.RefreshSkin();
    public void ChangeCape() => view.ChangeCape();
    public async void RefreshCape() {
        if (isChanging) return;
        isChanging = true;
        try {
            var edit = host.BeginAppearance();
            host.Hint("正在刷新披风列表……", LegacyLoginHint.Default);
            await edit.RefreshAsync();
            if (edit.IsCurrent) host.Hint("已刷新披风列表！", LegacyLoginHint.Green);
        } catch (OperationCanceledException) {
            host.Hint("刷新披风列表已取消。", LegacyLoginHint.Default);
        } catch (Exception error) { Logger.Error(error, "刷新披风列表失败", LogBehavior.Toast); }
        finally { isChanging = false; }
    }
}
