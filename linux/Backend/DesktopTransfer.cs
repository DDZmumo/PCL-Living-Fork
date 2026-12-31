// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Desktop.Backend;

/// <summary>Byte counts for one attempt, inherited by its parallel download workers.</summary>
public sealed class DesktopTransfer
{
    private static readonly AsyncLocal<DesktopTransfer?> current = new();
    private long downloaded, read, written;
    public long DownloadedBytes => Interlocked.Read(ref downloaded);
    public long ReadBytes => Interlocked.Read(ref read);
    public long WrittenBytes => Interlocked.Read(ref written);

    public static void Downloaded(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.downloaded, count);
    }
    public static void Read(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.read, count);
    }
    public static void Written(long count)
    {
        if (count > 0 && current.Value is { } meter) Interlocked.Add(ref meter.written, count);
    }

    internal async Task RunAsync(Func<Task> producer)
    {
        var previous = current.Value;
        current.Value = this;
        try { await producer().ConfigureAwait(false); }
        finally { current.Value = previous; }
    }
}
