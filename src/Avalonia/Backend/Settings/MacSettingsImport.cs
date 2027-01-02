// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    // The previous allowlisted values and the marker share workspace.json's
    // optimistic lock and atomic replace. Neither file paths nor source JSON are saved.
    [JsonInclude] internal MacSettingsHistory? MacImport { get; set; }
    [JsonIgnore] public bool HasMacImport => MacImport != null;
}

internal sealed record MacSettingChange(JsonElement Before, JsonElement After);
internal sealed record MacSettingsHistory(int Version, Dictionary<string, MacSettingChange> Fields);

/// <summary>One explicit review of the SwiftUI experiment's workbench or exported preferences.</summary>
public sealed partial class MacSettingsImport
{
    private readonly Dictionary<string, MacSettingChange> changes = new(StringComparer.Ordinal);
    private readonly MacSettingsHistory? undo;
    private readonly DirectoryBinding? directory;
    private readonly string? path;
    private readonly byte[]? digest;
    public string Format { get; }
    public IReadOnlyList<string> Names => changes.Keys.Select(k => Fields[k].Name).ToList();
    public int Preserved { get; private set; }

    public static MacSettingsImport Preview(WorkspaceData data, string path) => new(data, path);
    public static MacSettingsImport Rollback(WorkspaceData data) => new(data);

    private MacSettingsImport(WorkspaceData data, string source)
    {
        if (data.HasMacImport) throw new InvalidOperationException("已有 Mac 设置导入记录。如需重选，请先回退。");
        if (!Path.IsPathFullyQualified(source) || !source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("//", StringComparison.Ordinal) || source.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("请选择本地 Mac 设置 JSON。");
        path = Path.GetFullPath(source);
        directory = DirectoryBinding.Capture(Path.GetDirectoryName(path)!);
        byte[] bytes = Read(path, directory);
        digest = SHA256.HashData(bytes);
        try
        {
            using var json = JsonDocument.Parse(bytes, new() { MaxDepth = 32, AllowDuplicateProperties = false });
            var root = json.RootElement;
            JsonElement values;
            if (root.TryGetProperty("format", out var format))
            {
                if (format.GetString() != "PCLLF-macOS" || root.GetProperty("schema").GetInt32() != 1)
                    throw new InvalidDataException("不支持此 Mac 设置导出版本。");
                Format = "PCLLF-macOS · schema 1";
                values = root.GetProperty("values");
            }
            else if (Path.GetFileName(path) == "workbench-v1.json" &&
                     root.GetProperty("gameRoot").ValueKind == JsonValueKind.String &&
                     root.GetProperty("theme").GetString() is "深色" or "浅色" or "跟随系统" &&
                     root.GetProperty("effects").ValueKind is JsonValueKind.True or JsonValueKind.False &&
                     !root.TryGetProperty("schema", out _))
            {
                Format = "workbench-v1.json";
                values = root;
            }
            else throw new InvalidDataException("请选择实验版 workbench-v1.json 或导出的 Mac 设置。");

            var defaults = new WorkspaceData();
            if (values.ValueKind != JsonValueKind.Object) throw new InvalidDataException("缺少 Mac 工作台偏好。");
            foreach (var (key, setting) in Fields)
            {
                if (!values.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) continue;
                if (setting.Convert(value) is not { } next) continue;
                var before = setting.Read(data);
                if (JsonElement.DeepEquals(before, next)) continue;
                if (!JsonElement.DeepEquals(before, setting.Read(defaults))) { Preserved++; continue; }
                changes.Add(key, new(before, next));
            }
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        { throw new InvalidDataException("无法识别 Mac 设置格式或字段值，未修改设置。"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static byte[] Read(string path, DirectoryBinding directory)
    {
        directory.Validate();
        var file = new FileInfo(path);
        if (file.LinkTarget != null || directory.LogicalPath != directory.PhysicalPath)
            throw new InvalidDataException("Mac 设置文件及其上级目录不能是链接。");
        int limit = file.Name == "workbench-v1.json" ? 4 * 1024 * 1024 : 131071;
        if (!file.Exists || file.Length <= 0 || file.Length > limit)
            throw new InvalidDataException("Mac 设置文件不存在、为空或超过读取上限。");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] source = new byte[checked((int)file.Length)];
        stream.ReadExactly(source);
        file.Refresh();
        directory.Validate();
        if (file.LinkTarget != null || stream.ReadByte() >= 0) throw new IOException("Mac 设置文件已变化。");
        return source;
    }

    private MacSettingsImport(WorkspaceData data)
    {
        Format = "Mac 设置备份";
        if (data.MacImport is not { Version: 1, Fields.Count: > 0 } import)
            throw new InvalidDataException("没有可回退的 Mac 设置备份。");
        undo = import;
        var defaults = new WorkspaceData();
        foreach (var (key, value) in import.Fields)
        {
            if (value == null || !Fields.TryGetValue(key, out var setting) ||
                !JsonElement.DeepEquals(value.Before, setting.Read(defaults)))
                throw new InvalidDataException("Mac 设置备份无效，已保留当前设置。");
            if (!JsonElement.DeepEquals(value.After, setting.Read(data))) { Preserved++; continue; }
            changes.Add(key, new(value.After, value.Before));
        }
    }

    public void Commit(WorkspaceData data)
    {
        if (undo == null)
        {
            if (changes.Count == 0) throw new InvalidOperationException("没有可导入的更改。");
            var bytes = Read(path!, directory!);
            try
            {
                if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(digest))
                    throw new IOException("源文件在预览后已变化，请重新导入。");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        if (data.MacImport != undo || changes.Any(p => !JsonElement.DeepEquals(Fields[p.Key].Read(data), p.Value.Before)))
            throw new InvalidOperationException("设置在预览后已变化，请重新预览。");
        try
        {
            foreach (var (key, value) in changes) Fields[key].Write(data, value.After);
            data.MacImport = undo == null ? new(1, changes) : null;
            data.Save();
        }
        catch
        {
            foreach (var (key, value) in changes) Fields[key].Write(data, value.Before);
            data.MacImport = undo;
            throw;
        }
    }
}
