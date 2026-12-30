// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Threading;
using HashWriter = System.Action<System.Collections.Generic.IReadOnlyDictionary<string, string>, System.Threading.CancellationToken>;

namespace PCLCS;

// Owned by a single hash pass. A canceled or interrupted pass drops its uncommitted
// values without affecting independent callers or another running scan.
internal sealed class LocalResourceHashBatch {
    private Dictionary<HashWriter, Dictionary<string, string>>? pending;

    internal void Add(HashWriter writer, string key, string value) {
        pending ??= new();
        if (!pending.TryGetValue(writer, out var values)) pending[writer] = values = new(StringComparer.Ordinal);
        values[key] = value;
    }

    internal void Commit(Func<bool> canceled, CancellationToken token, Action<Exception, string> warn) {
        if (pending is not { } writes) return;
        pending = null;
        foreach (var (writer, values) in writes) {
            if (canceled()) return;
            token.ThrowIfCancellationRequested();
            try { writer(values, token); }
            catch (Exception ex) when (ex is not (OperationCanceledException or ThreadInterruptedException)) {
                // These are disposable hints. A failed save cannot invalidate a computed hash.
                warn(ex, "写入本地 Mod 哈希缓存失败，仍使用本次计算结果");
            }
        }
    }
}
