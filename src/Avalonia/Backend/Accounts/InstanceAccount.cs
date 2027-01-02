// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

public enum LoginMethod { Follow, Microsoft, Offline, External }

public sealed partial class GameSettings
{
    public LoginMethod LoginMethod { get; set; }
    // A pinned server is an identity constraint only. Never use it to initiate
    // a login or send credentials until the user chooses the site explicitly.
    public string? LoginServer { get; set; }

    public bool AllowsLogin(MicrosoftSession? microsoft, ExternalSession? external)
    {
        if (microsoft != null && external != null) return false;
        return LoginMethod switch
        {
            LoginMethod.Follow => true,
            LoginMethod.Offline => microsoft == null && external == null,
            LoginMethod.Microsoft => microsoft != null,
            LoginMethod.External => external != null && AuthlibEndpoint.Same(LoginServer, external.Server),
            _ => false
        };
    }
}
