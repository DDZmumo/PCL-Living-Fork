// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCLLF.Desktop.Backend;

// Deliberately separate from workspace.json. Importing settings must not change
// accounts, paths, Java executables, resource downloads, network endpoints or consent.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortableSettings(string Format, int Memory, bool AutomaticMemory, int GarbageCollector,
    int WindowMode, int WindowWidth, int WindowHeight, bool Fullscreen, int Priority, int Isolation,
    int Parallelism, string Language, bool RecentWorlds, bool ShowLog, bool DebugDetails)
{
    private const string Schema = "PCLLF.Desktop.Settings.1";
    public bool? DefaultChinese { get; init; }
    public bool? ShowModUpdateBanner { get; init; }
    public int? AnnouncementPreference { get; init; }
    public static PortableSettings Capture(WorkspaceData data) => new(Schema,
        data.Memory, data.AutomaticMemory, data.GarbageCollector, data.WindowMode,
        data.WindowWidth, data.WindowHeight, data.Fullscreen, data.Priority, data.Isolation,
        data.Parallelism, data.Language, data.RecentWorlds, data.ShowLog, data.DebugDetails)
    {
        DefaultChinese = data.DefaultChinese, ShowModUpdateBanner = data.ShowModUpdateBanner,
        AnnouncementPreference = data.AnnouncementPreference
    };

    public static PortableSettings Read(Stream input)
    {
        var buffer = new byte[65537];
        int length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length == buffer.Length) throw new InvalidDataException("设置文件过大。");
        try
        {
            var settings = JsonSerializer.Deserialize<PortableSettings>(buffer.AsSpan(0, length),
                new JsonSerializerOptions { RespectRequiredConstructorParameters = true });
            if (settings is { Format: Schema, Memory: >= WorkspaceData.MinimumMemoryMiB and <= WorkspaceData.MaximumMemoryMiB, GarbageCollector: >= 0 and <= 4,
                WindowMode: >= 0 and <= 4, WindowWidth: > 0 and <= 99999, WindowHeight: > 0 and <= 99999,
                Isolation: >= 0 and <= 4, Priority: >= 0 and <= 2, Parallelism: >= 1 and <= 12,
                Language: "en-US" or "zh-CN", AnnouncementPreference: null or >= 0 and <= 2 }) return settings;
        }
        catch (JsonException e) { throw new InvalidDataException("请选择由本启动器导出的设置文件。", e); }
        throw new InvalidDataException("设置文件版本错误或字段超出范围。");
    }

    public void Apply(WorkspaceData data)
    {
        data.Memory = Memory;
        data.AutomaticMemory = AutomaticMemory;
        data.GarbageCollector = GarbageCollector;
        data.WindowMode = WindowMode == 4 && !OperatingSystem.IsWindows() ? 1 : WindowMode;
        data.WindowWidth = WindowWidth;
        data.WindowHeight = WindowHeight;
        data.Fullscreen = Fullscreen;
        data.Priority = Priority;
        data.Isolation = Isolation;
        data.Parallelism = Parallelism;
        data.Language = Language;
        data.RecentWorlds = RecentWorlds;
        data.ShowLog = ShowLog;
        data.DebugDetails = DebugDetails;
        data.DefaultChinese = DefaultChinese ?? data.DefaultChinese;
        data.ShowModUpdateBanner = ShowModUpdateBanner ?? data.ShowModUpdateBanner;
        data.AnnouncementPreference = AnnouncementPreference ?? data.AnnouncementPreference;
    }
}
