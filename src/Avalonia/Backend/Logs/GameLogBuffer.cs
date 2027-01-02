// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// Both JVM pipes report directly after line assembly and redaction. Keep a
// small live tail even when the panel is hidden, without a dispatcher post per
// line. The full log still goes to DesktopLogs independently.
public sealed class GameLogBuffer : IProgress<string>
{
    private readonly OptiFabricRemapping? remapping;

    public GameLogBuffer(Instance? game = null) => remapping = OptiFabricRemapping.For(game);

    public bool WaitingForOptiFabric
    {
        get { lock (entries) return remapping?.Waiting == true; }
    }

    private bool awaitingWindow;

    // A Cocoa GLFW error may be a blocking native dialog and never reach stderr.
    // The marker only suggests what to check, it does not prove a driver fault.
    public string? WindowStartupHint(DesktopTarget target)
    {
        lock (entries)
            return awaitingWindow && target.Family == DesktopFamily.MacOS
                ? "已加载 LWJGL。请查看游戏是否弹出 GLFW 错误。如果提示 65545，当前桌面可能不支持游戏所需的 OpenGL 像素格式，请在支持图形加速的本机桌面重试。"
                : null;
    }

    private const int MaxLines = 180, MaxLineLength = 1500;
    private readonly Queue<string> entries = new(MaxLines);
    private string? rendered;
    private Action? invalidate;
    private bool pending;
    private PCLCS.MinecraftLaunchLog? display;
    private WeakReference<PCLCS.Applications.LaunchLifetime>? lifetime;

    internal void BindGame(PCLCS.Applications.LaunchLifetime owner)
    {
        lock (entries)
        {
            lifetime = new(owner);
            if (display != null) owner.AttachLog(display);
        }
    }

    // Hidden launches only keep their small diagnostic tail. An open window
    // gets the same bounded display queue and opt-in stack recorder as WPF.
    public PCLCS.MinecraftLaunchLog OpenDisplay()
    {
        lock (entries)
        {
            if (display != null) return display;
            display = new(recordForExport: true);
            if (lifetime != null && lifetime.TryGetTarget(out var owner)) owner.AttachLog(display);
            foreach (var line in entries) display.Write(line);
            return display;
        }
    }

    public void CloseDisplay(PCLCS.MinecraftLaunchLog log)
    {
        lock (entries)
        {
            if (!ReferenceEquals(log, display)) return;
            display = null;
        }
        log.Close();
    }

    public void Observe(Action? callback)
    {
        lock (entries)
        {
            invalidate = callback;
            pending = false;
            if (callback == null) rendered = null;
        }
    }

    public void Report(string value)
    {
        if (value.Contains("<log4j:Event", StringComparison.Ordinal) ||
            value.Contains("</log4j:Event>", StringComparison.Ordinal)) return;
        Append(value.Trim().Replace("<log4j:Message><![CDATA[", "").Replace("]]></log4j:Message>", ""));
    }

    public void Append(string value)
    {
        Action? request = null;
        lock (entries)
        {
            remapping?.Observe(value);
            if (value.Contains("Backend library: LWJGL version", StringComparison.Ordinal)) awaitingWindow = true;
            else if (awaitingWindow && (value.Contains("Reloading ResourceManager:", StringComparison.Ordinal) ||
                value.Contains("minecraft:textures/atlas/", StringComparison.Ordinal))) awaitingWindow = false;
            display?.Write(value);
            if (entries.Count == MaxLines) entries.Dequeue();
            entries.Enqueue(value.Length > MaxLineLength ? value[..MaxLineLength] : value);
            rendered = null;
            if (!pending && invalidate != null)
            {
                pending = true;
                request = invalidate;
            }
        }
        request?.Invoke();
    }

    public string Snapshot()
    {
        lock (entries)
        {
            pending = false;
            return rendered ??= string.Join(Environment.NewLine, entries);
        }
    }
}
