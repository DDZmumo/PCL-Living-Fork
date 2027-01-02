// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;

namespace PCLLF.Desktop.Platform;

// Callers opt in to a specific service. No enumeration, arbitrary OS item names,
// generic password files or fallback to a different launcher's credentials.
public enum CredentialKind { Microsoft, Agent, External }

public abstract class DesktopCredentials(string profile)
{
    protected enum Operation { Read, Save, Remove }
    protected string Profile { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
    public abstract string Name { get; }

    public Task<string?> ReadAsync(CredentialKind kind, string identity, CancellationToken token) =>
        Execute(kind, identity, Operation.Read, null, token);
    public Task SaveAsync(CredentialKind kind, string identity, string secret, CancellationToken token) =>
        Execute(kind, identity, Operation.Save, secret, token);
    public Task RemoveAsync(CredentialKind kind, string identity, CancellationToken token) =>
        Execute(kind, identity, Operation.Remove, null, token);

    private async Task<string?> Execute(CredentialKind kind, string identity, Operation operation,
        string? secret, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        if (operation == Operation.Save && !Valid(secret)) throw new IOException("凭据内容无效，未保存。");
        var scope = Profile;
        if (OperatingSystem.IsWindows()) scope = scope.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"PCLLF.ModernPreview.v1\0{scope}\0{kind}\0{identity}")));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var value = await Task.Run(() => Access(operation, key, secret, timeout.Token), timeout.Token)
                .ConfigureAwait(false);
            if (value != null && !Valid(value)) throw new IOException();
            return value;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or
            OperationCanceledException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // A system error or an inner exception may include data provided by the service.
            token.ThrowIfCancellationRequested();
            throw new IOException($"{Name}不可用、已锁定或拒绝访问。请检查系统凭据权限。");
        }
    }

    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 32768 && !value.Any(char.IsControl);

    protected abstract string? Access(Operation operation, string key, string? secret, CancellationToken token);
}
