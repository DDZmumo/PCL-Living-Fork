// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    // A draft belongs to a single selection. Merely opening the picker, backing
    // out or receiving an obsolete sign-in result must never change a binding.
    internal sealed record AccountChoice(LoginMethod Method, Func<bool> Current);
    internal AccountChoice? PickingAccount { get; set; }
    internal Action? CancelDeviceLogin { get; set; }
    internal ExternalSession? External { get; private set; }
    internal LoginMethod FixedMethod => Selected == null ? LoginMethod.Follow : Data.For(Selected).LoginMethod;
    public bool AccountMethodLocked => FixedMethod != LoginMethod.Follow;
    private LoginMethod globalMethod = LoginMethod.Offline;
    internal LoginMethod DefaultMethod => globalMethod;
    private MicrosoftSession? microsoft;
    private string? globalServer;
    private readonly Dictionary<string, ExternalSession> characters = new(StringComparer.Ordinal);
    internal LoginMethod EffectiveMethod => AccountMethodLocked ? FixedMethod : globalMethod;
    internal LoginMethod PickerMethod => PickingAccount?.Method ?? FixedMethod;
    internal bool PickingDefault => PickingAccount?.Method == LoginMethod.Follow;
    internal MicrosoftSession? DefaultMicrosoft => globalMethod == LoginMethod.Microsoft ? microsoft : null;
    internal ExternalSession? DefaultExternal => globalMethod == LoginMethod.External && globalServer != null
        ? characters.GetValueOrDefault(globalServer) : null;

    private void ApplyIdentity(GameSettings? options)
    {
        Account = EffectiveMethod == LoginMethod.Microsoft ? microsoft : null;
        var server = AccountMethodLocked ? options?.LoginServer : globalServer;
        External = EffectiveMethod == LoginMethod.External && server != null ? characters.GetValueOrDefault(server) : null;
        var local = EffectiveMethod == LoginMethod.Offline ?
            Data.Profiles.FirstOrDefault(p => p.Name == options?.Profile) ??
            Data.Profiles.FirstOrDefault(p => p.Name == Data.ProfileName) ?? Data.Profiles[0] : null;
        Player = Account?.Name ?? External?.Name ?? local?.Name ?? PCLCS.LauncherText.Get("未登录");
        LoadAvatar(local?.Skin);
        OnPropertyChanged(nameof(AccountMethod));
        OnPropertyChanged(nameof(AccountMethodLocked));
    }

    internal bool TrySaveAccountChoice(GameSettings? settings, LoginMethod method, Profile? local = null, string? server = null)
    {
        var previous = settings?.LoginMethod ?? LoginMethod.Follow;
        var oldProfile = settings?.Profile;
        var oldServer = settings?.LoginServer;
        var oldDefault = Data.ProfileName;
        if (settings != null)
        {
            settings.LoginMethod = method;
            settings.Profile = method == LoginMethod.Offline ? local?.Name : null;
            settings.LoginServer = method == LoginMethod.External ? server : null;
        }
        if (method == LoginMethod.Follow && local != null) Data.ProfileName = local.Name;
        if (TrySave()) return true;
        Data.ProfileName = oldDefault;
        if (settings != null)
        {
            settings.LoginMethod = previous;
            settings.Profile = oldProfile;
            settings.LoginServer = oldServer;
        }
        return false;
    }

    internal bool SelectIdentity(Profile? local, MicrosoftSession? ms, ExternalSession? external)
    {
        var method = local != null ? LoginMethod.Offline : ms != null ? LoginMethod.Microsoft : LoginMethod.External;
        var settings = Selected == null ? null : Data.For(Selected);
        var pending = PickingAccount;
        if (Running || pending != null && (!pending.Current() || settings == null) ||
            PickerMethod != LoginMethod.Follow && PickerMethod != method ||
            pending == null && settings != null && !settings.AllowsLogin(ms, external))
            throw new IOException("实例或登录方式已改变，请重新选择。");
        // Follow chooses the global identity. It must not pin the chosen provider to this instance.
        var binding = PickerMethod;
        if (!TrySaveAccountChoice(settings, binding, local, external?.Server)) return false;
        PickingAccount = null;
        if (binding == LoginMethod.Follow)
        {
            globalMethod = method;
            globalServer = external?.Server;
        }
        if (ms != null) microsoft = ms;
        if (external != null) characters[external.Server] = external;
        ApplyIdentity(settings);
        if (pending != null) Go(Route.GameAccount);
        else if (Page == Route.Login) Go(Route.Accounts);
        else Redraw();
        return true;
    }

    internal void ForgetSession(MicrosoftSession? ms, string? server = null)
    {
        if (ms != null && microsoft == ms)
        {
            microsoft = null;
            if (globalMethod == LoginMethod.Microsoft) globalMethod = LoginMethod.Offline;
        }
        if (server != null)
        {
            characters.Remove(server);
            if (server == globalServer) { globalServer = null; globalMethod = LoginMethod.Offline; }
        }
        ApplyGamePreferences();
    }
}
