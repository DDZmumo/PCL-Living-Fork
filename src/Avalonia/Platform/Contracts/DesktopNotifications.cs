// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;

namespace PCLLF.Desktop.Platform;

public enum DesktopNotice { Test, Completed, Attention }

// The desktop and lock screen may retain notifications. Accept no file names,
// task labels, server output or arbitrary error text from the caller.
public abstract class DesktopNotifications
{
    private int sending;

    public async Task<bool> TryShowAsync(DesktopNotice notice, bool english, CancellationToken token)
    {
        if (token.IsCancellationRequested || Interlocked.Exchange(ref sending, 1) != 0) return false;
        try
        {
            string text = notice switch
            {
                DesktopNotice.Test => english ? "Desktop notifications are available." : "桌面通知可用。",
                DesktopNotice.Completed => english ? "Background tasks finished." : "后台任务已完成。",
                DesktopNotice.Attention => english ? "Open Tasks to review an issue." : "后台任务遇到问题，请打开任务页查看。",
                _ => throw new ArgumentOutOfRangeException(nameof(notice))
            };
            return await ShowAsync(text, notice == DesktopNotice.Attention, token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested) Trace.TraceWarning("Desktop notification unavailable: {0}", e.GetType().Name);
            return false;
        }
        finally { Volatile.Write(ref sending, 0); }
    }

    protected abstract Task<bool> ShowAsync(string message, bool attention, CancellationToken token);

    protected static async Task<bool> RunHelperAsync(ProcessStartInfo command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(command.FileName) || !File.Exists(command.FileName)) return false;
        command.UseShellExecute = false;
        command.RedirectStandardError = command.RedirectStandardOutput = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var child = Process.Start(command);
        if (child == null) return false;
        try
        {
            await Task.WhenAll(child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, deadline.Token),
                child.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token),
                child.WaitForExitAsync(deadline.Token)).ConfigureAwait(false);
            return child.ExitCode == 0;
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }
}
