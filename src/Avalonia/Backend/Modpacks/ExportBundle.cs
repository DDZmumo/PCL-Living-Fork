// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public enum ExportDelivery { Content, Launcher, Restricted }

public sealed partial class ExportCatalog
{
    public static string? DistributionSummary()
    {
        try
        {
            var payload = new StandalonePayload(AppContext.BaseDirectory, StandalonePayload.CurrentRid);
            payload.CheckExportable();
            return payload.Description;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or JsonException or
            UnauthorizedAccessException or ArgumentException or InvalidCastException) { return null; }
    }

    private static string? PolicyText(ExportOptions options)
    {
        if (!Enum.IsDefined(options.Delivery)) throw new InvalidDataException("未知的随包导出方式。");
        if (options.Delivery == ExportDelivery.Content) return null;
        InstanceInstaller.ValidateName(Leaf(options.Name.Trim()));
        if (options.Delivery == ExportDelivery.Launcher) return null;
        if (options.Policy is { Length: > 65536 }) throw new InvalidDataException("整合包策略过大。");
        return (options.Policy == null ? new ModpackPolicy() : ModpackPolicy.Parse(options.Policy)).Serialize();
    }

    internal async Task WriteBundleAsync(string destination, ExportOptions options, IEnumerable<string> selected,
        IProgress<Transfer> progress, CancellationToken ct, StandalonePayload payload)
    {
        PackGuard.ThrowIfLocked(PackFeature.Export);
        ct.ThrowIfCancellationRequested();
        ValidateIdentity(options);
        if (options.Delivery == ExportDelivery.Content || !Path.IsPathFullyQualified(destination) ||
            !Path.GetExtension(destination).Equals(".zip", StringComparison.OrdinalIgnoreCase) || Path.Exists(destination))
            throw new IOException("随包启动器需要一个尚不存在的 ZIP 文件。");
        var policy = PolicyText(options);
        var parent = Path.GetDirectoryName(destination)!;
        var directory = DirectoryBinding.Capture(parent);
        // The only public rename is the closed, complete outer ZIP. Neither
        // temporary name is an importable file or a launcher.
        string inner = Child(parent, $".content-{Guid.NewGuid():N}.partial");
        string partial = Child(parent, $".bundle-{Guid.NewGuid():N}.partial");
        bool ownsContent = false, ownsPartial = false;
        try
        {
            var content = options with { Delivery = ExportDelivery.Content, Policy = null };
            await WriteContentAsync(inner, content, selected, progress, ct, Lookup, staging: true).ConfigureAwait(false);
            ownsContent = true;
            directory.Validate();
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsPartial = true;
                using var zip = new ZipArchive(output, ZipArchiveMode.Create);
                await payload.VerifyAsync(zip, progress, ct).ConfigureAwait(false);
                string prefix = StandalonePayload.Folder + DesktopBundle.Folder + "/";
                string sha256;
                using (var source = OpenSource(inner))
                using (var entry = zip.CreateEntry(prefix + DesktopBundle.Archive, CompressionLevel.NoCompression).Open())
                    sha256 = await StandalonePayload.CopyAndHash(source, entry, ct).ConfigureAwait(false);
                string? policyHash = null;
                if (policy != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(policy);
                    policyHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    using var entry = zip.CreateEntry(prefix + ModpackPolicy.FileName).Open();
                    await entry.WriteAsync(bytes, ct).ConfigureAwait(false);
                }
                var descriptor = new { schema = 1, name = options.Name.Trim(), version = options.Version.Trim(),
                    rid = payload.Rid, sha256, policy = policyHash };
                using var identity = zip.CreateEntry(prefix + DesktopBundle.Descriptor).Open();
                await identity.WriteAsync(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(descriptor)), ct).ConfigureAwait(false);
            }
            directory.Validate();
            File.Delete(inner);
            ownsContent = false;
            PackGuard.ThrowIfLocked(PackFeature.Export);
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination);
            ownsPartial = false;
        }
        finally
        {
            directory.Validate();
            if (ownsPartial) File.Delete(partial);
            if (ownsContent) File.Delete(inner);
        }
    }
}
