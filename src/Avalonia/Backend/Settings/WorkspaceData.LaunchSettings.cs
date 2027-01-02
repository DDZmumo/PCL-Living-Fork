// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

public sealed partial class GameSettings
{
    public string Information { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string AutoServer { get; set; } = "";
    public bool DisableModUpdates { get; set; }
    public bool? DisableJavaWrapper { get; set; }
    public bool? DisableKeybindPatch { get; set; }
    public bool? DisableLwjglAgent { get; set; }

    public static string ValidateServer(string? input)
    {
        string address = (input ?? "").Trim().Replace('：', ':').Replace('。', '.');
        if (address.Length == 0) return "";
        if (address.Length > 260 || address.StartsWith('-') || address.Any(char.IsWhiteSpace) ||
            address.Any(char.IsControl) || address.IndexOfAny(['/', '\\', '@', '#', '?', '%']) >= 0)
            throw new InvalidDataException("服务器地址无效。");
        if (!address.StartsWith('[') && System.Net.IPAddress.TryParse(address, out var ip) &&
            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return "[" + ip + "]";
        if (address.EndsWith(':') || !Uri.TryCreate("https://" + address, UriKind.Absolute, out var uri) ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            uri.UserInfo.Length != 0 || uri.Port is < 1 or > 65535 || uri.AbsolutePath != "/")
            throw new InvalidDataException("请填写服务器地址，可附加 1 到 65535 的端口号。");
        return address;
    }
    public bool AutomaticMemory { get; set; }
    public int? GarbageCollector { get; set; }
    public string JvmArguments { get; set; } = "";
    public string GameArguments { get; set; } = "";
}

public sealed partial class WorkspaceData
{
    public bool RecentWorlds { get; set; } = true;
    public bool DebugDetails { get; set; }
    public bool FastPrepare { get; set; }
    public bool DisableJavaWrapper { get; set; }
    public bool DisableKeybindPatch { get; set; }
    public bool DisableLwjglAgent { get; set; }
    public int GarbageCollector { get; set; } = 3;
    public string JvmArguments { get; set; } = "";
    public string GameArguments { get; set; } = "";
    public HashSet<string> HiddenFeatures { get; set; } = [];

    // Keep persistence in MiB. Only the presentation uses WPF's non-linear tick index.
    public const int MaximumRamTick = 49;
    public const int MinimumMemoryMiB = 307;
    public const int MaximumMemoryMiB = 48 * 1024;
    public static int RamMiB(int tick) =>
        (int)Math.Round(PCLCS.InstanceRamPolicy.Manual(Math.Clamp(tick, 0, MaximumRamTick)) * 1024);
    public static int RamTick(int memoryMiB) =>
        Enumerable.Range(0, MaximumRamTick + 1).MinBy(tick => Math.Abs((long)RamMiB(tick) - memoryMiB));

    public int ResolveMemory(GameSettings? local, long? availableBytes = null)
    {
        if (local is { AutomaticMemory: false, Memory: > 0 }) return Math.Clamp(local.Memory, MinimumMemoryMiB, MaximumMemoryMiB);
        if (!AutomaticMemory && local?.AutomaticMemory != true) return Math.Clamp(Memory, MinimumMemoryMiB, MaximumMemoryMiB);
        var limit = availableBytes ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return (int)Math.Clamp(limit / (2 * 1024 * 1024), 768, 8192);
    }

    // Snapshot once. Settings can change again while probing Java or checking dependencies.
    public AdvancedLaunchOptions LaunchSettings(GameSettings local, int memory) => new(
        local.GarbageCollector ?? GarbageCollector,
        string.IsNullOrWhiteSpace(local.JvmArguments) ? JvmArguments : local.JvmArguments,
        string.IsNullOrWhiteSpace(local.GameArguments) ? GameArguments : local.GameArguments, memory)
    {
        DisableJavaWrapper = DisableJavaWrapper || local.DisableJavaWrapper == true,
        DisableKeybindPatch = DisableKeybindPatch || local.DisableKeybindPatch == true,
        DisableLwjglAgent = DisableLwjglAgent || local.DisableLwjglAgent == true
    };

    public static bool IsJdk(JavaRuntime java, DesktopTarget? target = null)
    {
        var folder = Path.GetDirectoryName(java.Path);
        return !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder,
            (target ?? DesktopTarget.Current).Windows ? "javac.exe" : "javac"));
    }
}

// Treat settings files like other external inputs. Only individual, self-contained
// options are admitted. No class loaders, agents, command files or identity fields.
public sealed record AdvancedLaunchOptions(int Collector = 3, string Jvm = "", string Game = "", int HeapMiB = 2048)
{
    public bool DisableJavaWrapper { get; init; }
    public bool DisableKeybindPatch { get; init; }
    public bool DisableLwjglAgent { get; init; }

    public const string JvmHelp = "支持 -XX:+AlwaysPreTouch、-XX:+DisableExplicitGC、-XX:+UseStringDeduplication、-Dfile.encoding=UTF-8、-Djava.net.preferIPv4Stack=true。";
    public const string GameHelp = "支持 --disableMultiplayer、--disableChat、--checkGlErrors。";

    public static string[] Parse(string? text, bool jvm)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Length > 4000) throw new InvalidDataException("启动参数过长。");
        var args = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var arg in args)
        {
            bool valid = jvm
                ? arg is "-XX:+AlwaysPreTouch" or "-XX:+DisableExplicitGC" or "-XX:+UseStringDeduplication"
                    or "-Dfile.encoding=UTF-8" or "-Djava.net.preferIPv4Stack=true"
                : arg is "--disableMultiplayer" or "--disableChat" or "--checkGlErrors";
            if (!valid) throw new InvalidDataException(jvm ? "包含不支持的 Java 虚拟机参数。" : "包含不支持的游戏参数。");
        }
        return args;
    }

    public string[] GameArguments() => Parse(Game, false);

    public string[] JvmArguments(JavaRuntime java)
    {
        var custom = Parse(Jvm, true);
        if (Collector is < 0 or > 4) throw new InvalidDataException("内存管理策略无效。");
        if (Collector == 3 || java.Machine.Contains("OpenJ9", StringComparison.OrdinalIgnoreCase) ||
            java.Arch is "x86" or "i386" or "i686") return custom;

        // Match the GC modes of LegacyLaunchArguments. Do not test a Unix kernel
        // version against a Windows build number. Java 23 enables generational ZGC itself.
        bool useZgc = (Collector == 0 && java.Major >= 15 || Collector == 1 && java.Major >= 21)
            && (!OperatingSystem.IsWindows() || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763));
        var arguments = new List<string>(custom) { "-XX:+UnlockExperimentalVMOptions" };
        if (java.Major >= 24) arguments.Add("-XX:+UseCompactObjectHeaders");
        if (useZgc)
        {
            arguments.Add("-XX:+UseZGC");
            if (java.Major is 21 or 22) arguments.Add("-XX:+ZGenerational");
        }
        else
        {
            int region = Collector != 4 || java.Major is < 17 or > 24 ? 32 :
                HeapMiB switch { <= 2048 => 8, <= 4096 => 16, _ => 32 };
            arguments.AddRange(["-XX:+UseG1GC", "-XX:G1NewSizePercent=20", "-XX:G1ReservePercent=20",
                $"-XX:G1HeapRegionSize={region}M", "-XX:MaxGCPauseMillis=50"]);
            if (Collector == 4)
            {
                arguments.Add("-XX:+PerfDisableSharedMem");
                if (java.Major == 8) arguments.Add("-XX:+ParallelRefProcEnabled");
                if (java.Major >= 12) arguments.AddRange(["-XX:MinHeapFreeRatio=25", "-XX:MaxHeapFreeRatio=40"]);
            }
        }
        return arguments.ToArray();
    }
}
