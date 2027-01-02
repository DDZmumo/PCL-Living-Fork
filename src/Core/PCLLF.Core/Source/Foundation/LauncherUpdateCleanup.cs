// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace PCLCS;

/// <summary>Only a committed replacement can retire LF's private update staging area.</summary>
public static class LauncherUpdateCleanup
{
    private const string Prefix = ".lf-installed-";

    // Old versions used PCL\Updates alongside the original launcher. Only LF filenames
    // belong to us there. Both private folders are reserved for LF staging.
    private static readonly Regex LegacyArtifact = new(
        @"\A(?:pcl-fork-[0-9a-f]{32}|LivingPCL|PCL Living Fork|PCL-Living-Fork-(?:dev_edition|\d+\.\d+\.\d+(?:-pre-\d+)?))(?:\.exe|\.zip)?(?:\.(?:tmp|part|download|downloading))?\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static IEnumerable<(DirectoryInfo Folder, bool Shared)> Staging(string executable)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        foreach (var (parent, child, shared) in new[] {
            (LauncherUpdatePaths.DataDirectoryName, LauncherUpdatePaths.CurrentStagingName, false),
            (LauncherUpdatePaths.DataDirectoryName, LauncherUpdatePaths.LegacyStagingName, true),
            (LauncherUpdatePaths.PortableDirectoryName, LauncherUpdatePaths.LegacyStagingName, false) })
        {
            var dir = new DirectoryInfo(Path.Combine(root, parent, child));
            if (dir.Exists && dir.Parent is { } data && (data.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (dir.Attributes & FileAttributes.ReparsePoint) == 0)
                yield return (dir, shared);
        }
    }

    // Called by the helper only after the restarted application has passed the
    // existing startup check and rollback has completed its success path.
    public static void MarkInstalled(string executable, string sha256, DateTime cutoffUtc)
    {
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) return;
        string name = Prefix + sha256.ToUpperInvariant() + "-" + cutoffUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        foreach (var (dir, _) in Staging(executable))
        {
            try
            {
                using var receipt = new FileStream(Path.Combine(dir.FullName, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static async Task AfterStartupAsync(string executable)
    {
        // The helper waits three seconds for the new process. Both the bridge and
        // the unpacked EXE can still be locked when the main window first appears.
        foreach (int delay in new[] { 4500, 5000, 15000 })
        {
            await Task.Delay(delay).ConfigureAwait(false);
            if (TryClean(executable)) break;
        }
    }

    internal static bool TryClean(string executable)
    {
        bool complete = true;
        string? expected = null;
        foreach (var (dir, shared) in Staging(executable))
        {
            try
            {
                var receipts = dir.GetFiles(Prefix + "*");
                if (receipts.Length == 0) { complete = false; continue; }
                if (expected == null)
                {
                    using var stream = File.OpenRead(executable);
                    expected = Prefix + Convert.ToHexString(SHA256.HashData(stream)) + "-";
                }
                var receipt = receipts.Where(file => file.Name.StartsWith(expected, StringComparison.Ordinal) &&
                    (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length == 0)
                    .OrderByDescending(file => file.Name, StringComparer.Ordinal).FirstOrDefault();
                if (receipt == null || !long.TryParse(receipt.Name.AsSpan(expected.Length), NumberStyles.None,
                        CultureInfo.InvariantCulture, out long cutoff) || cutoff <= 0 || cutoff > DateTime.UtcNow.Ticks)
                {
                    complete = false;
                    continue;
                }

                if (!CleanContents(dir, receipt.FullName, cutoff, shared)) { complete = false; continue; }
                receipt.Delete();
                if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return complete;
    }

    private static bool CleanContents(DirectoryInfo dir, string receipt, long cutoff, bool shared)
    {
        bool complete = true;
        foreach (var item in dir.EnumerateFileSystemInfos())
        {
            try
            {
                if (item.FullName.Equals(receipt, StringComparison.OrdinalIgnoreCase) ||
                    (item.Attributes & FileAttributes.ReparsePoint) != 0 || item.CreationTimeUtc.Ticks > cutoff) continue;
                if (shared && (item is DirectoryInfo || !LegacyArtifact.IsMatch(item.Name) &&
                    !item.Name.StartsWith(Prefix, StringComparison.Ordinal))) continue;
                if (item is DirectoryInfo nested)
                {
                    complete &= CleanContents(nested, receipt, cutoff, false);
                    if (!nested.EnumerateFileSystemInfos().Any()) nested.Delete(false);
                }
                else if (item.LastWriteTimeUtc.Ticks <= cutoff) item.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return complete;
    }
}
