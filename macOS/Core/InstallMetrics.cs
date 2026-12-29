// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using PCLCS;

namespace PCLLF.Mac;

// One request per host process. Count completed stream reads and writes, not
// file sizes or percentages. Network bytes include retries and metadata. The
// shared LF sampler accounts for local I/O, independently of the HTTP reads.
internal sealed class TransferMetrics : IAsyncDisposable {
    private static long downloaded;
    private static int remaining = -1;
    private static int inFlight, parallelism = 1;
    private static volatile bool external;
    private readonly FileTaskProgress.IoRateSampler rates = new();
    private readonly PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
    private readonly Action<object> emit;
    private readonly Task sampling;
    private readonly bool network, writes;
    private long previousDownload, stamp;
    private long? downloadRate, readRate, writeRate;

    internal static TransferMetrics? Observe(string operation, Action<object> emit) => operation switch {
        "saveComponent" or "components" or "packUpdate" or "completeDependencies" or "cursePack" or "updateLocal" or "install" or "repair" or "runtime" or "modpack" or "packFile" or "resource" or "saveVersion" or "saveResource" => new(emit, true, true),
        "packExport" or "localImport" or "worldResource" or "history" or "worldBackup" or "backup" or "restore" or "resourceExport" => new(emit, false, true),
        "terracotta" or "launcherUpdate" or "fileDownload" => new(emit,true,true),
        "launch" => new(emit, false, false),
        _ => null
    };

    private TransferMetrics(Action<object> emit, bool network, bool writes) {
        this.emit = emit;
        this.network = network;
        this.writes = writes;
        remaining = -1;
        parallelism = 1;
        previousDownload = Interlocked.Read(ref downloaded);
        stamp = Stopwatch.GetTimestamp();
        sampling = SampleLoop();
    }

    internal static void BeginBatch(int count,int limit = 1) {
        Volatile.Write(ref parallelism,limit);
        Volatile.Write(ref remaining,count);
    }
    internal sealed class DownloadSlot : IDisposable {
        public DownloadSlot() {Interlocked.Increment(ref inFlight);}
        public void Dispose() => Interlocked.Decrement(ref inFlight);
    }
    internal static void FileDone() => Interlocked.Decrement(ref remaining);
    internal static void Download(int bytes) => Interlocked.Add(ref downloaded, bytes);
    internal static void Write(int bytes) => FileTaskProgress.RecordWrite(bytes);
    internal static void Read(int bytes) => FileTaskProgress.RecordRead(bytes);

    // Do not report the launcher's idle counters as the Java installer's rates.
    internal static void ExternalInstaller(bool running) {
        Volatile.Write(ref remaining, -1);
        external = running;
    }

    private async Task SampleLoop() {
        while (await timer.WaitForNextTickAsync()) Publish();
    }

    private void Publish() {
        long now = Stopwatch.GetTimestamp();
        double seconds = Stopwatch.GetElapsedTime(stamp, now).TotalSeconds;
        if (seconds >= 0.25) {
            rates.Sample();
            long next = Interlocked.Read(ref downloaded);
            downloadRate = network ? (long)((next - previousDownload) / seconds) : null;
            previousDownload = next;
            stamp = now;
            readRate = (long)rates.ReadPerSecond;
            writeRate = writes ? (long)rates.WritePerSecond : null;
        }
        int pending = Volatile.Read(ref remaining);
        int active = Volatile.Read(ref inFlight);
        bool hidden = external;
        emit(new { metrics = new {
            downloadRate = hidden ? null : downloadRate,
            readRate = hidden ? null : readRate,
            writeRate = hidden ? null : writeRate,
            remainingFiles = hidden || pending < 0 ? (int?)null : pending,
            activeDownloads = hidden || !network ? (int?)null : active,
            downloadLimit = !hidden && network && (active > 0 || pending > 0) ? Volatile.Read(ref parallelism):0,
            estimated = false
        }});
    }

    public async ValueTask DisposeAsync() {
        timer.Dispose();
        await sampling; // no metrics may arrive after the terminal result/error
        Publish();
    }

    // HashDataAsync and ZipArchive own their read loops. This adapter borrows
    // their input file without changing its position or disposal semantics.
    internal sealed class Reader(Stream source) : Stream {
        public override bool CanRead => source.CanRead;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position { get => source.Position; set => source.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) {
            int count = source.Read(buffer);
            TransferMetrics.Read(count);
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) {
            int count = await source.ReadAsync(buffer, token);
            TransferMetrics.Read(count);
            return count;
        }
    }
}
