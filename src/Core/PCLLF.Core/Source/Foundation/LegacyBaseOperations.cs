using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using MeloongCore.Extensions;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.CompilerServices;

namespace PCLCS;

public static partial class LegacyBaseOperations {
    public static string CachePath(Func<string?> readCache) => LauncherRuntimePaths.TempFolder(readCache());

    // Keep every original branch read: these values can be backed by mutable legacy fields.
    public static string PurePath(Func<string> tempPath, Func<string> osDrive) {
        string portable = LauncherRuntimePaths.PortableFolder(Paths.Base);
        if (portable.IsAsciiOnly()) return PathUtils.AddSlashSuffix(portable);
        string roaming = LauncherRuntimePaths.RoamingFolder;
        if (roaming.IsAsciiOnly()) return PathUtils.AddSlashSuffix(roaming);
        string temp = tempPath();
        if (temp.IsAsciiOnly()) return temp;
        return PathUtils.AddSlashSuffix(LauncherRuntimePaths.SystemFolder(osDrive()));
    }
    public static double Val(object? value) {
        if (value is null) return 0;
        try { return value is string text && text == "&" ? 0 : Conversion.Val(value); }
        catch { return 0; }
    }
    public static T GetResultWithTimeout<T>(Task<T> targetTask, CancellationTokenSource tokenSource, int timeoutMs) {
        Task delayTask = Task.Delay(timeoutMs);
        if (ReferenceEquals(Task.WhenAny(targetTask, delayTask).ConfigureAwait(false).GetAwaiter().GetResult(), delayTask)) {
            tokenSource.Cancel();
            throw new TimeoutException($"任务超时（{timeoutMs} ms）");
        }
        return targetTask.Run();
    }
    public static void GetResultWithTimeout(Task targetTask, CancellationTokenSource tokenSource, int timeoutMs) {
        Task delayTask = Task.Delay(timeoutMs);
        if (ReferenceEquals(Task.WhenAny(targetTask, delayTask).ConfigureAwait(false).GetAwaiter().GetResult(), delayTask)) {
            tokenSource.Cancel();
            throw new TimeoutException($"任务超时（{timeoutMs} ms）");
        }
        targetTask.Run();
    }
    public static int GetUuid(ref int uuid, ref object? uuidLock) {
        if (uuidLock is null) uuidLock = new object();
        lock (uuidLock) { uuid = checked(uuid + 1); return uuid; }
    }
    public static long GetTimeMs() => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000L);
    public static long GetUnixTimestampUtc() => ToUnixTimestampUtc(DateTime.Now);
    public static long ToUnixTimestampUtc(DateTime time) => Conversions.ToLong((time.ToUniversalTime().Ticks - 621355968000000000L) / 10000000d);
    public static DateTime GetDate(int timeStamp) => DateTimeOffset.FromUnixTimeSeconds(timeStamp).LocalDateTime;
    public static DateTime GetLocalTime(DateTime utcDate) => DateTime.SpecifyKind(utcDate, DateTimeKind.Utc).ToLocalTime();
    public static Thread RunInNewThread(Action action, string? name, ThreadPriority priority, Func<int> newUuid) {
        Thread thread = new(() => {
            try { action(); }
            catch (Exception ex) { Logger.Error(ex, $"{name}：线程执行失败"); }
        }) { Name = name ?? "Runtime New Invoke " + newUuid() + "#", Priority = priority };
        thread.Start(); return thread;
    }
    public static List<T> SortByComparison<T>(IList<T> list, Func<T, T, bool> sortRule) {
        List<T> result = new();
        while (list.Any()) {
            T highest = list[0];
            // VB For evaluates its end once, even if an injected comparator mutates the source.
            int last = checked(list.Count - 1);
            for (int i = 1; i <= last; i = checked(i + 1)) if (sortRule(list[i], highest)) highest = list[i];
            list.Remove(highest); result.Add(highest);
        }
        return result;
    }
    public static object? GetProgramArgument(string name) => GetProgramArgument(name, "");
    public static object? GetProgramArgument(string name, object? defaultValue) {
        string[] arguments = Interaction.Command().Split(" ");
        for (int i = 0, last = checked(arguments.Length - 1); i <= last; i = checked(i + 1)) {
            if ((arguments[i] ?? "") == ("-" + name)) {
                if (arguments.Length == checked(i + 1) || arguments[checked(i + 1)].StartsWithF("-")) return true;
                return arguments[checked(i + 1)];
            }
        }
        return defaultValue;
    }
    public static T RandomOne<T>(ICollection<T> objects, Func<int, int, int> randomInteger) => objects.ElementAtOrDefault(randomInteger(0, checked(objects.Count - 1)))!;
    public static int RandomInteger(int min, int max, Random random) => Conversions.ToInteger(Math.Floor(checked(max - min + 1) * random.NextDouble()) + min);
    public static IEnumerable<T> Shuffle<T>(IEnumerable<T> raw, Func<int, int, int> randomInteger) {
        List<T> copy = new(raw);
        while (copy.Any()) { int index = randomInteger(0, checked(copy.Count - 1)); yield return copy[index]; copy.RemoveAt(index); }
    }
}
