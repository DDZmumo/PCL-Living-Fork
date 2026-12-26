// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PCL;

/// <summary>Local template library. Creating an instance copies values out of the template; no live ownership link remains.</summary>
internal static class TemplateInstanceService
{
    private const string StoreName = "instance-templates";
    private static readonly object Gate = new();
    private static readonly string[] Loaders = ["Vanilla", "Fabric", "Forge", "NeoForge", "Quilt"];

    internal static IReadOnlyList<InstanceTemplate> List()
    {
        lock (Gate) return Normalize(LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument())).ToList();
    }

    internal static InstanceTemplate? Find(string id)
    {
        lock (Gate) return Normalize(LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument())).FirstOrDefault(item => item.Id == id);
    }

    internal static InstanceTemplate Create(InstanceTemplate draft)
    {
        Validate(draft);
        lock (Gate)
        {
            InstanceTemplateDocument document = LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument());
            List<InstanceTemplate> templates = Normalize(document);
            if (templates.Any(item => string.Equals(item.Name, draft.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("已经存在同名模板，请换一个名称。");
            InstanceTemplate created = draft.Clone();
            created.Id = Guid.NewGuid().ToString("N"); created.Name = draft.Name.Trim(); created.CreatedUtc = created.UpdatedUtc = DateTime.UtcNow;
            created.Mods = SanitizeMods(draft.Mods);
            templates.Add(created); LauncherFeatureStorage.Write(StoreName, document); return created;
        }
    }

    internal static void Update(InstanceTemplate draft)
    {
        Validate(draft);
        lock (Gate)
        {
            InstanceTemplateDocument document = LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument());
            List<InstanceTemplate> templates = Normalize(document);
            InstanceTemplate target = templates.FirstOrDefault(item => item.Id == draft.Id) ?? throw new InvalidOperationException("模板已经不存在。");
            if (templates.Any(item => item.Id != draft.Id && string.Equals(item.Name, draft.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("已经存在同名模板，请换一个名称。");
            target.Name = draft.Name.Trim(); target.GameVersion = draft.GameVersion; target.Loader = draft.Loader; target.LoaderVersion = draft.LoaderVersion;
            target.Description = draft.Description; target.DefaultMemoryMb = draft.DefaultMemoryMb; target.DefaultJvmArguments = draft.DefaultJvmArguments;
            target.Mods = SanitizeMods(draft.Mods); target.UpdatedUtc = DateTime.UtcNow;
            LauncherFeatureStorage.Write(StoreName, document);
        }
    }

    internal static InstanceTemplate Duplicate(string id)
    {
        lock (Gate)
        {
            InstanceTemplateDocument document = LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument());
            List<InstanceTemplate> templates = Normalize(document);
            InstanceTemplate source = templates.FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException("模板已经不存在。");
            string name = source.Name + " 副本";
            for (int index = 2; templates.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)); index++) name = source.Name + " 副本 " + index;
            InstanceTemplate copy = source.Clone(name); templates.Add(copy); LauncherFeatureStorage.Write(StoreName, document); return copy;
        }
    }

    internal static void Delete(string id)
    {
        lock (Gate)
        {
            InstanceTemplateDocument document = LauncherFeatureStorage.Read(StoreName, () => new InstanceTemplateDocument());
            List<InstanceTemplate> templates = Normalize(document);
            if (templates.RemoveAll(item => item.Id == id) == 0) throw new InvalidOperationException("模板已经不存在。");
            LauncherFeatureStorage.Write(StoreName, document);
        }
    }

    internal static InstanceTemplate Capture(ModMinecraft.McInstance instance, string name, string description = "")
    {
        var mods = new List<TemplateModRequirement>();
        foreach ((string file, bool enabled) in LaunchPresetService.ScanMods(instance))
            if (enabled) mods.Add(new TemplateModRequirement { Name = Path.GetFileNameWithoutExtension(file), FileName = file });
        object ramType = Settings.Get("VersionRamType", instance), ram = Settings.Get("VersionRamCustom", instance);
        return new InstanceTemplate
        {
            Name = name, Description = description ?? "", GameVersion = instance.Version?.VanillaName ?? instance.Name,
            Loader = instance.Version?.ModLoaderVersions is { Count: > 0 } loaders ? LoaderName(loaders.Keys.First()) : "Vanilla",
            DefaultMemoryMb = Convert.ToInt32(ramType, CultureInfo.InvariantCulture) == 1 ? Math.Max(128, Convert.ToInt32(ram, CultureInfo.InvariantCulture) * 1024) : null,
            DefaultJvmArguments = Convert.ToString(Settings.Get("VersionAdvanceJvm", instance), CultureInfo.InvariantCulture) ?? "", Mods = mods
        };
    }

    internal static string LoaderName(PCLCS.ModLoaders loader) => loader switch
    {
        PCLCS.ModLoaders.Fabric => "Fabric", PCLCS.ModLoaders.Forge => "Forge", PCLCS.ModLoaders.NeoForge => "NeoForge",
        _ => loader.ToString()
    };

    private static void Validate(InstanceTemplate template)
    {
        template.Name = (template.Name ?? "").Trim(); template.GameVersion = (template.GameVersion ?? "").Trim();
        template.Loader = (template.Loader ?? "Vanilla").Trim(); template.LoaderVersion = (template.LoaderVersion ?? "").Trim();
        template.Description = (template.Description ?? "").Trim(); template.DefaultJvmArguments = (template.DefaultJvmArguments ?? "").Trim();
        if (template.Name.Length is < 1 or > 50 || template.Name.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new ArgumentException("模板名称需为 1 到 50 个字符，且不能包含换行。");
        if (template.GameVersion.Length is < 1 or > 80 || !Regex.IsMatch(template.GameVersion, "\\A[A-Za-z0-9][A-Za-z0-9._+ -]*\\z")) throw new ArgumentException("游戏版本无效，例如应填写 1.20.1。");
        if (!Loaders.Contains(template.Loader, StringComparer.Ordinal)) throw new ArgumentException("加载器只能是 Vanilla、Fabric、Forge、NeoForge 或 Quilt。");
        if (template.LoaderVersion.Length > 80 || !Regex.IsMatch(template.LoaderVersion, "\\A[A-Za-z0-9._+ -]*\\z")) throw new ArgumentException("加载器版本格式无效，可留空使用推荐版本。");
        if (template.Description.Length > 1000 || template.Description.IndexOfAny(['\0']) >= 0) throw new ArgumentException("模板描述不能超过 1000 个字符。");
        if (template.DefaultJvmArguments.Length > 4000 || template.DefaultJvmArguments.IndexOf('\0') >= 0) throw new ArgumentException("默认 JVM 参数不能超过 4000 个字符。");
        if (template.DefaultMemoryMb is < 128 or > 131072 && template.DefaultMemoryMb.HasValue) throw new ArgumentOutOfRangeException(nameof(template.DefaultMemoryMb), "默认内存必须在 128 MB 到 131072 MB 之间，或留空。 ");
        if (template.Mods is null || template.Mods.Count > 100) throw new ArgumentException("模板预装模组不能超过 100 项。");
    }

    private static List<TemplateModRequirement> SanitizeMods(IEnumerable<TemplateModRequirement>? input)
    {
        var result = new List<TemplateModRequirement>();
        foreach (TemplateModRequirement mod in input ?? Array.Empty<TemplateModRequirement>())
        {
            string name = (mod.Name ?? "").Trim(), id = (mod.ProjectId ?? "").Trim();
            if (name.Length == 0 && id.Length == 0) continue;
            if (name.Length > 80 || id.Length > 120 || !Regex.IsMatch(id, "\\A[A-Za-z0-9._-]*\\z")) throw new ArgumentException("模组名称或 Modrinth 项目标识格式无效。");
            result.Add(new TemplateModRequirement { Name = name.Length == 0 ? id : name, ProjectId = id, Version = (mod.Version ?? "").Trim(), Source = "modrinth", FileName = Path.GetFileName(mod.FileName ?? "") });
        }
        return result;
    }

    private static List<InstanceTemplate> Normalize(InstanceTemplateDocument document)
    {
        document.Templates ??= new List<InstanceTemplate>(); document.Templates.RemoveAll(item => item is null);
        foreach (InstanceTemplate item in document.Templates)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
            item.Name ??= ""; item.GameVersion ??= ""; item.Loader ??= "Vanilla"; item.LoaderVersion ??= ""; item.Description ??= ""; item.DefaultJvmArguments ??= "";
            item.Mods ??= new List<TemplateModRequirement>();
        }
        return document.Templates;
    }
}
