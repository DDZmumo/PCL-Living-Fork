// SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace PCLLF.Desktop.Backend;

// Core owns both pipes. Reassemble each stream separately so credentials split
// across reads never reach a UI callback or the on-disk log as partial tokens.
internal sealed class DesktopGameOutput : IDisposable
{
    private const int Limit = 16384;
    private sealed class Line
    {
        public StringBuilder Text { get; } = new();
        public bool Overflow;
    }

    private readonly Line stdout = new(), stderr = new();
    private IProgress<string>? log;
    private IProgress<LaunchProgress>? status;
    private string[] secrets;
    internal TextWriter? Writer { get; set; }
    internal Func<string, string>? Redact { get; set; }
    internal bool DemoRejected { get; private set; }

    public DesktopGameOutput(IProgress<string> log, IProgress<LaunchProgress>? status, string? secret)
        : this(log, status, secret, []) { }

    internal DesktopGameOutput(IProgress<string> log, IProgress<LaunchProgress>? status, string? secret,
        params string?[] additionalSecrets)
    {
        this.log = log;
        this.status = status;
        secrets = additionalSecrets.Prepend(secret).OfType<string>().Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length).ToArray();
    }

    public void Receive(bool standardError, ReadOnlySpan<char> chunk)
    {
        var line = standardError ? stderr : stdout;
        lock (line)
        {
            if (log == null) return;
            if (chunk.IsEmpty) { Emit(line); return; }
            while (!chunk.IsEmpty)
            {
                int end = chunk.IndexOfAny('\n', '\r');
                var part = end < 0 ? chunk : chunk[..end];
                if (part.Length > Limit - line.Text.Length) line.Overflow = true;
                if (!line.Overflow) line.Text.Append(part);
                if (end < 0) break;
                Emit(line);
                chunk = chunk[(end + 1)..];
            }
        }
    }

    private void Emit(Line line)
    {
        if (!line.Overflow && line.Text.Length == 0) return;
        string text = line.Overflow ? "[已省略过长的游戏日志行]" : line.Text.ToString();
        line.Text.Clear();
        line.Overflow = false;
        if (text.Contains("DEMO MODE DETECTED, FML will not work.", StringComparison.Ordinal) ||
            text.Contains("FML will not run in demo mode", StringComparison.Ordinal))
            DemoRejected = true;
        if (Redact != null) text = Redact(text);
        foreach (var secret in secrets) text = text.Replace(secret, "[已隐藏]", StringComparison.Ordinal);
        try { Writer?.WriteLine(text); }
        catch (IOException) { /* The real-time view remains usable if the disk fills up. */ }
        log?.Report(text);
        if (text.Contains("Backend library: LWJGL")) status?.Report(new(LaunchPhase.Window));
        else if (text.Contains("Reloading ResourceManager")) status?.Report(new(LaunchPhase.Resources));
    }

    public void Dispose()
    {
        // The Unix runner can keep draining after the caller's cancellation.
        lock (stdout)
        lock (stderr)
        {
            log = null;
            status = null;
            secrets = [];
            try { Writer?.Dispose(); } catch (IOException) { }
            Writer = null;
            stdout.Text.Clear();
            stderr.Text.Clear();
        }
    }
}
