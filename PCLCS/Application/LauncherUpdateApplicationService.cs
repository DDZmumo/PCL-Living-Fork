// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// LF ModLauncherUpdate check, opt-in and deferred-offer behavior.
using Check = PCLCS.LauncherDeferredUpdateSession.Check;
using Policy = PCLCS.LauncherDeferredUpdateSession.Policy;

namespace PCLCS.Applications;

public sealed partial class LauncherSession {
    public LauncherUpdateApplicationService Updates { get; }

    // The switch and the decision use the same admission lock. A callback arriving between
    // commit and disposal must wait until the old view has detached, including on rollback.
    private Task? TryEnterUpdate(bool replacing, CancellationToken token, out LauncherUpdateInteraction? lease) {
        lock (shellGate) {
            token.ThrowIfCancellationRequested();
            var pending = transition?.Settled.Task ?? Updates.Interaction?.Completed.Task;
            lease = pending is null ? Updates.EnterInteraction(activeShell, replacing) : null;
            return pending;
        }
    }

    // Synchronous loader workers may be interrupted while waiting. Claim on the worker itself
    // so that an abandoned continuation can never take the next shell's decision lease.
    internal LauncherUpdateInteraction EnterUpdateInteraction(bool replacing, CancellationToken token) {
        LauncherUpdateInteraction? lease;
        while (TryEnterUpdate(replacing, token, out lease) is { } pending)
            pending.WaitAsync(token).GetAwaiter().GetResult();
        return lease!;
    }

    internal async ValueTask<LauncherUpdateInteraction> EnterUpdateDecisionAsync(CancellationToken token) {
        LauncherUpdateInteraction? lease;
        while (TryEnterUpdate(false, token, out lease) is { } pending)
            await pending.WaitAsync(token).ConfigureAwait(false);
        return lease!;
    }
}

/// <summary>A modal decision or the final replacement, never a background check or transfer.</summary>
public sealed class LauncherUpdateInteraction : IDisposable {
    private readonly LauncherUpdateApplicationService owner;
    internal readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ShellKind Shell { get; }
    public bool Replacing { get; }
    internal LauncherUpdateInteraction(LauncherUpdateApplicationService owner, ShellKind shell, bool replacing) {
        this.owner = owner;
        Shell = shell;
        Replacing = replacing;
    }
    public void Dispose() => owner.LeaveInteraction(this);
}

public enum LauncherUpdateChoice { Cancel, Download, Defer }
public readonly record struct LauncherUpdateDecision(LauncherUpdateChoice Choice, LauncherUpdateSource Source);
public sealed record LauncherUpdateSelection(JObject Release, LauncherUpdateSource Source, LauncherUpdateChannel Channel);

/// <summary>UI adapters supply consent, persisted preferences and optional splash data. No UI object is retained.</summary>
public sealed class LauncherUpdateCheckActions {
    public required Func<Policy> ReadPolicy { get; init; }
    public required Func<bool> AutomaticCheckEnabled { get; init; }
    public required Func<string> ReadIgnoredTag { get; init; }
    public required Action<string> SaveIgnoredTag { get; init; }
    public required Action DeferredChanged { get; init; }
    public required Action<string> NoUpdate { get; init; }
    public required Func<string, LauncherUpdateSource, LauncherUpdateDecision> Prompt { get; init; }
    public Func<LauncherUpdateSource, LauncherUpdateChannel, JObject?>? TakePreloaded { get; init; }
    public Func<bool>? WaitForStartupNotice { get; init; }
}

public sealed partial class LauncherUpdateApplicationService {
    private readonly LauncherSession session;
    internal LauncherUpdateApplicationService(LauncherSession session) => this.session = session;

    private LauncherUpdateInteraction? interaction;
    internal LauncherUpdateInteraction? Interaction => Volatile.Read(ref interaction);
    public bool BlocksShellSwitch => Interaction != null;
    public bool IsReplacing => Interaction?.Replacing == true;
    public string? SwitchBlockReason => Interaction switch {
        { Replacing: true } => "正在替换启动器，请稍后再切换界面。",
        { } => "请先完成当前启动器更新提示，再切换界面。",
        null => null
    };

    public ValueTask<LauncherUpdateInteraction> BeginDecisionAsync(CancellationToken token = default) =>
        session.EnterUpdateDecisionAsync(token);
    internal LauncherUpdateInteraction EnterInteraction(ShellKind shell, bool replacing) {
        var lease = new LauncherUpdateInteraction(this, shell, replacing);
        Volatile.Write(ref interaction, lease);
        return lease;
    }
    internal void LeaveInteraction(LauncherUpdateInteraction lease) {
        if (Interlocked.CompareExchange(ref interaction, null, lease) == lease) lease.Completed.TrySetResult();
    }

    public LauncherDeferredUpdateSession Deferred { get; } = new();
    private CheckLease? running;
    public bool IsChecking => Volatile.Read(ref running) is not null;

    private sealed class CheckLease(LauncherUpdateApplicationService owner) : IDisposable {
        public void Dispose() => Interlocked.CompareExchange(ref owner.running, null, this);
    }

    /// <summary>Reserve before queuing work. Hold through confirmation, download and helper startup.</summary>
    public IDisposable? TryBeginCheck() {
        var lease = new CheckLease(this);
        return Interlocked.CompareExchange(ref running, lease, null) is null ? lease : null;
    }

    public static LauncherUpdateChannel PreferredUpdateChannel(int value) =>
        value == 1 ? LauncherUpdateChannel.StableAndPrerelease : LauncherUpdateChannel.Stable;
    public static LauncherUpdateSource PreferredUpdateSource(int value) =>
        value == 1 ? LauncherUpdateSource.GitHub : LauncherUpdateSource.Cnb;

    public bool ChangeUpdateChannel(LauncherUpdateChannel current, int value, Func<bool>? confirm, Action<int> save, Action refresh) {
        if (value is not (0 or 1)) return false;
        if (value == (int)current) return true;
        if (value == 1 && confirm?.Invoke() != true) return false;
        save(value);
        Deferred.Invalidate();
        refresh();
        return true;
    }

    public void ChangeUpdateSource(LauncherUpdateSource current, int value, Action<int> save, Action refresh) {
        if (value is not (0 or 1) || value == (int)current) return;
        save(value);
        Deferred.Invalidate();
        refresh();
    }

    public string DeferredUpdateTag(Policy policy, LauncherUpdateVersion version, Func<string> readIgnoredTag) {
        string tag = Deferred.CheckedTag(policy) ?? readIgnoredTag();
        return version.NewerReleaseForChannel(tag, PreferredUpdateChannel(policy.Channel)) ? tag : "";
    }

    public LauncherDeferredUpdateSession.Offer? ReadDeferredUpdate(Policy policy, LauncherUpdateVersion version) {
        var offer = Deferred.ReadOffer(policy);
        return offer is not null && version.NewerReleaseForChannel(offer.Release["tag_name"]?.ToString(),
            PreferredUpdateChannel(policy.Channel)) ? offer : null;
    }

    public static string IgnoreTagAfterChoice(string ignoredTag, string tag, LauncherUpdateChoice choice) => choice switch {
        LauncherUpdateChoice.Defer => tag,
        LauncherUpdateChoice.Download when ignoredTag == tag => "",
        _ => ignoredTag
    };

    /// <summary>Check the captured policy again after each operation that can outlive the initiating shell.</summary>
    public LauncherUpdateSelection? CheckForUpdates(Check check, LauncherUpdateVersion version, bool startup,
        LauncherUpdateCheckActions actions, ILauncherUpdateTransport transport, JObject? selected = null,
        LauncherUpdateSource? selectedSource = null, CancellationToken token = default) {
        bool Current() {
            token.ThrowIfCancellationRequested();
            return (!startup || actions.AutomaticCheckEnabled()) && Deferred.IsCurrent(check, actions.ReadPolicy());
        }
        if (!Current()) return null;
        var source = selectedSource ?? PreferredUpdateSource(check.Policy.PreferredSource);
        var channel = PreferredUpdateChannel(check.Policy.Channel);
        void Publish(JObject? release) {
            if (Deferred.Complete(check, actions.ReadPolicy(), release, (int)source)) actions.DeferredChanged();
        }

        var cached = selected ?? (startup ? actions.TakePreloaded?.Invoke(source, channel) : null);
        if (!Current()) return null;
        var info = cached is null ? FindLatestReleaseForChannel(version, source, channel, transport, token) : (JObject)cached.DeepClone();
        if (!Current()) return null;
        string tag = ValidateReleaseInfo(info, channel).Tag;
        if (!version.NewerReleaseForChannel(tag, channel)) {
            if (selected is null) Publish(null);
            if (!startup && selected is not null) actions.NoUpdate(tag);
            else if (!startup) {
                using var notice = session.EnterUpdateInteraction(replacing: false, token);
                if (Current()) actions.NoUpdate(tag);
            }
            return null;
        }
        if (startup && actions.ReadIgnoredTag() == tag) {
            Publish(info);
            return null;
        }
        if (selected is null) Publish(null);
        if (startup && actions.WaitForStartupNotice?.Invoke() == false) return null;
        if (!Current()) return null;
        using var decision = session.EnterUpdateInteraction(replacing: false, token);
        if (!Current()) return null;
        var choice = actions.Prompt(tag, source);
        if (!Current() || choice.Choice is not (LauncherUpdateChoice.Download or LauncherUpdateChoice.Defer)) return null;
        if (choice.Choice == LauncherUpdateChoice.Defer && selected is not null) return null;
        actions.SaveIgnoredTag(IgnoreTagAfterChoice(actions.ReadIgnoredTag(), tag, choice.Choice));
        if (!Current()) return null;
        if (choice.Choice == LauncherUpdateChoice.Defer) {
            Publish(info);
            return null;
        }
        Publish(null);
        return new(info, choice.Source, channel);
    }
}
