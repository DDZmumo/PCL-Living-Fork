// SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace PCLLF.Desktop.Backend;

// Game startup can write tens of thousands of lines from two pipes. Keep a
// fixed-size UTF-8 buffer and flush sparse output without polling an idle game.
// There is no queue of log strings and no background task per line.
internal sealed class GameLogWriter : TextWriter
{
    private readonly StreamWriter file;
    private readonly Timer flush;
    private readonly object gate = new();
    private bool pending, closed;

    public GameLogWriter(string path)
    {
        file = new StreamWriter(path, false, new UTF8Encoding(false), bufferSize: 8192);
        flush = new Timer(static state => ((GameLogWriter)state!).FlushTail(), this, Timeout.Infinite, Timeout.Infinite);
    }

    public override Encoding Encoding => file.Encoding;

    public override void WriteLine(string? value)
    {
        lock (gate)
        {
            if (closed) return;
            file.WriteLine(value);
            if (pending) return;
            pending = true;
            flush.Change(200, Timeout.Infinite);
        }
    }

    private void FlushTail()
    {
        try { Flush(); }
        catch (IOException) { /* Disk errors must not terminate the launcher. */ }
    }

    public override void Flush()
    {
        lock (gate)
        {
            if (closed || !pending) return;
            pending = false;
            file.Flush();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                flush.Dispose();
                file.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
