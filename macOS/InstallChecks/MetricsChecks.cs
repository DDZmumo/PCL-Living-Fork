// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task CheckMetrics(JObject request) {
        Require(TransferMetrics.Observe("status", _ => {}) == null, "A non-transfer operation started a sampler.");
        var samples = new List<JToken>();
        var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Sample(object frame) {
            var value = JObject.FromObject(frame)["metrics"]!;
            samples.Add(value);
            if (value.Value<int?>("remainingFiles") == 3) tick.TrySetResult();
        }
        long reads = FileTaskProgress.ReadBytes, writes = FileTaskProgress.WrittenBytes;
        await using (TransferMetrics.Observe("install", Sample)) {
            await Install(request, default);
            Require(FileTaskProgress.ReadBytes > reads && FileTaskProgress.WrittenBytes > writes,
                "The installer missed file reads or writes.");
            TransferMetrics.BeginBatch(1003,8);
            Parallel.For(0, 1000, _ => TransferMetrics.FileDone());
            using (new TransferMetrics.DownloadSlot())
            using (new TransferMetrics.DownloadSlot())
                await tick.Task.WaitAsync(TimeSpan.FromSeconds(4));
            for (int i = 0; i < 3; ++i) TransferMetrics.FileDone();
        }
        Require(samples.Any(s => s.Value<long?>("downloadRate") > 0 && s.Value<long?>("readRate") > 0 &&
                s.Value<long?>("writeRate") > 0) && samples.Last().Value<int?>("remainingFiles") == 0,
                "Missing transfer rates or stale final batch.");
        Require(samples.Any(s => s.Value<int?>("activeDownloads") == 2 && s.Value<int>("downloadLimit") == 8)
             && samples.Last().Value<int>("downloadLimit") == 0,"Active download count or worker release failed.");
        await using (TransferMetrics.Observe("launch", Sample)) { }
        Require(samples.Last()["remainingFiles"]?.Type == JTokenType.Null &&
                samples.Last()["downloadRate"]?.Type == JTokenType.Null &&
                samples.Last()["writeRate"]?.Type == JTokenType.Null,
                "Missing metrics were reported as available.");
        Console.WriteLine("Transfer rates, concurrent batch counts and unavailable fields passed.");
    }
}
