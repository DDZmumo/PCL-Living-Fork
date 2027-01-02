// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

// Public client IDs are not secrets. Never accept a client secret, token,
// tenant URL or authority from a profile. Device flow uses the fixed consumer endpoint.
public static class MicrosoftApplication
{
    public static string Normalize(string? local)
    {
        if (string.IsNullOrWhiteSpace(local)) return "";
        if (!Guid.TryParseExact(local.Trim(), "D", out var id) || id == Guid.Empty)
            throw new IOException("请填写授权应用的客户端 ID（GUID），请勿填写客户端密钥。");
        return id.ToString("D");
    }

    public static string Resolve(string? local) => Resolve(local, Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID"));

    internal static string Resolve(string? local, string? environment)
    {
        try
        {
            var configured = Normalize(local);
            if (configured.Length > 0) return configured;
            var fallback = environment?.Trim();
            // Respect legacy public client IDs supplied by the host.
            if (fallback is { Length: 16 } && fallback.All(char.IsAsciiHexDigit)) return fallback;
            return Normalize(fallback);
        }
        catch (IOException) { return ""; }
    }
}

public sealed partial class WorkspaceData
{
    private string applicationId = "";
    public string MicrosoftClientId
    {
        get => applicationId;
        set
        {
            try { applicationId = MicrosoftApplication.Normalize(value); }
            catch (IOException) { applicationId = ""; }
        }
    }
}
