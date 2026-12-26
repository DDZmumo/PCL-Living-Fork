using System;
using System.Globalization;
using System.Linq;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public class MinecraftOptiFineEntryData {
    public string DisplayName = null!, FileName = null!, InstanceName = null!;
    public bool IsPreview;
    private string inherit = null!;
    public string Inherit { get => inherit; set { if (value.EndsWithF(".0")) value = Strings.Left(value, value.Length - 2); inherit = value; } }
    public string ReleaseTime = null!;
    public string? RequiredForgeVersion;
    public string? RequiredNeoForgeVersion;

    internal void SetForgeRequirement(string raw) {
        // The upstream "forge" column also carries NeoForge labels. Never strip
        // "Forge " from the middle of a loader name or interpret Neo118 as #118.
        string value = raw.Trim();
        RequiredNeoForgeVersion = null;
        if (NeoRequirement(value) is { } neo) {
            RequiredNeoForgeVersion = neo;
            RequiredForgeVersion = null;
            return;
        }
        if (value.StartsWith("Forge ", StringComparison.OrdinalIgnoreCase))
            value = value["Forge ".Length..].TrimStart();
        if (value.StartsWith("#", StringComparison.Ordinal)) value = value[1..].TrimStart();
        RequiredForgeVersion = string.IsNullOrWhiteSpace(raw) || TryRevision(value, out _) || Version.TryParse(value, out _)
            ? value : null;
    }

    private static bool TryRevision(string value, out int revision) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out revision);

    private static string? NeoRequirement(string? value) {
        if (value is null) return null;
        if (value.StartsWith("NeoForge ", StringComparison.OrdinalIgnoreCase))
            return value["NeoForge ".Length..].Trim();
        // Manifests written by 1.8.3 stripped the "Forge " and "#" inside "NeoForge #118".
        if (value.StartsWith("Neo", StringComparison.OrdinalIgnoreCase) && TryRevision(value[3..], out _))
            return "#" + value[3..];
        return null;
    }

    public bool MatchesNeoForge(MinecraftForgelikeEntryData neo) {
        if (!neo.IsNeoForge || Inherit != neo.Inherit || neo.Version is null) return false;
        string? requirement = RequiredNeoForgeVersion ?? NeoRequirement(RequiredForgeVersion);
        if (string.IsNullOrWhiteSpace(requirement)) return false;
        if (requirement.StartsWith("#", StringComparison.Ordinal))
            return TryRevision(requirement[1..].Trim(), out int revision) &&
                revision == (neo.Version.Revision >= 0 ? neo.Version.Revision : neo.Version.Build);
        return Version.TryParse(requirement, out var exact) && Version.TryParse(neo.VersionName, out var actual) && actual == exact;
    }

    public bool MatchesForge(MinecraftForgelikeEntryData forge) {
        if (forge.IsNeoForge || Inherit != forge.Inherit || RequiredForgeVersion is null || RequiredNeoForgeVersion is not null) return false;
        string requirement = RequiredForgeVersion.Trim();
        if (requirement.Length == 0) return true;
        if (TryRevision(requirement, out int revision)) return forge.Version.Revision == revision;
        return Version.TryParse(requirement, out var version) && forge.Version == version;
    }
}
public abstract class MinecraftForgelikeEntryData : IComparable<MinecraftForgelikeEntryData> {
    public bool IsNeoForge;
    public abstract string LoaderName { get; }
    public abstract string FileExtension { get; }
    public Version Version = null!;
    public string VersionName = null!, Inherit = null!;
    public int CompareTo(MinecraftForgelikeEntryData? other) => Version != other!.Version ? Version.CompareTo(other.Version) : McUtils.CompareVersion(VersionName, other.VersionName);
}
public interface IMinecraftForgeVersionFields {
    string ReleaseTime { get; set; }
    string? Hash { get; set; }
    bool IsRecommended { get; set; }
    string Category { get; set; }
    string FileVersion { get; set; }
}
public interface IMinecraftNeoForgeFields {
    bool IsBeta { get; set; }
    string ApiName { get; set; }
}
public class MinecraftLiteLoaderEntryData {
    public string FileName = null!;
    public bool IsPreview;
    public string Inherit = null!;
    public bool IsLegacy;
    public string ReleaseTime = null!, MD5 = null!;
    public JToken JsonToken = null!;
}
public static class MinecraftDownloadEntries {
    public const string ForgeLoaderName = "Forge", NeoForgeLoaderName = "NeoForge", JarExtension = "jar";
    // Fixed CE ModDownload.cs constructor shape is reused selectively; exact LF
    // branch rules and NeoForge formatting are retained under the LF LICENCE.
    // CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 Plain Craft Launcher 2/LICENCE.
    public static void InitializeForge<T>(T target, string version, string? branch, string inherit) where T : MinecraftForgelikeEntryData, IMinecraftForgeVersionFields {
        if (version == "11.15.1.2318" || version == "11.15.1.1902" || version == "11.15.1.1890") branch = "1.8.9";
        if (branch is null && inherit == "1.7.10" && Conversions.ToDouble(version.Split('.')[3]) >= 1300) branch = "1.7.10";
        target.IsNeoForge = false; target.VersionName = version; target.Version = new Version(version); target.Inherit = inherit;
        target.FileVersion = version + (branch is null ? "" : "-" + branch);
    }
    public static string ForgeFileExtension(string? category) => category == "installer" ? "jar" : "zip";
    public static void InitializeNeoForge<T>(T target, string apiName) where T : MinecraftForgelikeEntryData, IMinecraftNeoForgeFields {
        target.IsNeoForge = true; target.ApiName = apiName; target.IsBeta = apiName.ContainsIgnoreCase("beta") || apiName.ContainsIgnoreCase("alpha");
        if (apiName.Contains("1.20.1")) {
            target.VersionName = apiName.Replace("1.20.1-", ""); target.Version = new Version("19." + target.VersionName); target.Inherit = "1.20.1";
        } else if (apiName.StartsWithF("0.")) {
            target.VersionName = apiName; string[] segments = apiName.BeforeFirst("-").Split('.');
            target.Version = new Version(0, 0, Conversions.ToInteger(segments.Last())); target.Inherit = segments[1];
        } else {
            target.VersionName = apiName; target.Version = new Version(apiName.BeforeFirst("-"));
            target.Inherit = target.Version.Major >= 24 ? $"{target.Version.Major}.{target.Version.Minor}.{target.Version.Build}" : $"1.{target.Version.Major}.{target.Version.Minor}";
            if (target.Inherit.EndsWithF(".0")) target.Inherit = Strings.Left(target.Inherit, target.Inherit.Length - 2);
            if (target.VersionName.Contains("+")) target.Inherit += "-" + target.VersionName.AfterFirst("+");
        }
    }
    public static string NeoForgeUrlBase(MinecraftForgelikeEntryData target, string apiName) {
        string package = target.Inherit == "1.20.1" ? "forge" : "neoforge";
        return $"https://maven.neoforged.net/releases/net/neoforged/{package}/{apiName}/{package}-{apiName}";
    }
}
// Native models use the same actual constructor/rules as the legacy typed adapters.
public sealed class MinecraftForgeVersionEntry : MinecraftForgelikeEntryData, IMinecraftForgeVersionFields {
    public string ReleaseTime { get; set; } = null!;
    public string? Hash { get; set; }
    public bool IsRecommended { get; set; }
    public string Category { get; set; } = null!;
    public string FileVersion { get; set; } = null!;
    public override string LoaderName => MinecraftDownloadEntries.ForgeLoaderName;
    public override string FileExtension => MinecraftDownloadEntries.ForgeFileExtension(Category);
    public MinecraftForgeVersionEntry(string version, string? branch, string inherit) => MinecraftDownloadEntries.InitializeForge(this, version, branch, inherit);
}
public sealed class MinecraftNeoForgeEntry : MinecraftForgelikeEntryData, IMinecraftNeoForgeFields {
    public bool IsBeta { get; set; }
    public string ApiName { get; set; } = null!;
    public override string LoaderName => MinecraftDownloadEntries.NeoForgeLoaderName;
    public override string FileExtension => MinecraftDownloadEntries.JarExtension;
    public string UrlBase => MinecraftDownloadEntries.NeoForgeUrlBase(this, ApiName);
    public MinecraftNeoForgeEntry(string apiName) => MinecraftDownloadEntries.InitializeNeoForge(this, apiName);
}
