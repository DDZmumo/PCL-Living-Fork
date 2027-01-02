// SPDX-License-Identifier: MPL-2.0
using System;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>The shared in-process result of the launcher update check.</summary>
public sealed class LauncherDeferredUpdateSession {
    public readonly record struct Policy(string VersionIdentity, int Channel, int PreferredSource);
    public readonly record struct Check(Policy Policy, long Revision) {
        internal LauncherDeferredUpdateSession? Owner { get; init; }
    }
    public sealed record Offer(JObject Release, int Source);

    private sealed record Observation(Policy Policy, string Tag, JObject? Release, int Source);
    private readonly object Gate = new();
    private Observation? observation;
    private long revision;

    public Check Capture(Policy policy) {
        lock (Gate) return new Check(policy, revision) { Owner = this };
    }

    public bool IsCurrent(Check check, Policy policy) {
        lock (Gate) return check.Owner == this && check.Policy == policy && check.Revision == revision;
    }

    /// <summary>Null means unchecked and empty means a check found no deferred offer.</summary>
    public string? CheckedTag(Policy policy) {
        lock (Gate) return observation is { } value && value.Policy == policy ? value.Tag : null;
    }

    public Offer? ReadOffer(Policy policy) {
        Observation? value;
        lock (Gate) value = observation;
        if (value is null || value.Policy != policy || value.Release is null) return null;
        return new Offer((JObject)value.Release.DeepClone(), value.Source);
    }

    public bool Complete(Check check, Policy policy, JObject? release, int source) {
        lock (Gate) {
            if (check.Owner != this || check.Policy != policy || check.Revision != revision) return false;
            var snapshot = (JObject?)release?.DeepClone();
            observation = new Observation(check.Policy, snapshot?["tag_name"]?.ToString() ?? "", snapshot, source);
            return true;
        }
    }

    public void Invalidate() {
        lock (Gate) {
            observation = null;
            revision++;
        }
    }
}
