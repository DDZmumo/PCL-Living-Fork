// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS;

/// <summary>Display-only information. Device secrets and resulting grants never reach the presenter.</summary>
public sealed class MicrosoftDeviceChallenge {
    private readonly CancellationTokenSource stop;
    private readonly object gate = new();
    private Action<bool>? closed;
    private bool? result;
    public Uri VerificationUri { get; }
    public DateTimeOffset ExpiresAt { get; }
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public string UserCode { get; }
    internal MicrosoftDeviceChallenge(string code, Uri uri, DateTimeOffset expiresAt, CancellationTokenSource stop) {
        UserCode = code;
        VerificationUri = uri;
        ExpiresAt = expiresAt;
        this.stop = stop;
    }
    public void Cancel() {
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
    }
    public void WhenClosed(Action<bool> callback) {
        bool completed;
        lock (gate) {
            if (result is null) { closed += callback; return; }
            completed = result.Value;
        }
        callback(completed);
    }
    internal void Finish(bool success) {
        Action<bool>? listeners;
        lock (gate) {
            if (result.HasValue) return;
            result = success;
            listeners = closed;
            closed = null;
        }
        if (listeners is null) return;
        foreach (Action<bool> handler in listeners.GetInvocationList()) {
            try { handler(success); }
            catch (Exception e) { System.Diagnostics.Trace.TraceWarning("Authorization presenter: {0}", e.GetType().Name); }
        }
    }
}

public static partial class MicrosoftLoginNetwork {
    public static LegacyLaunchDeviceResult AuthorizeDevice(JObject prepared, string clientId,
        Func<LegacyLaunchRequest, string> send, Action<MicrosoftDeviceChallenge> present, CancellationToken token) =>
        AuthorizeDevice(prepared, clientId, send, present, token,
            (interval, cancellation) => Task.Delay(interval, cancellation).GetAwaiter().GetResult());

    internal static LegacyLaunchDeviceResult AuthorizeDevice(JObject prepared, string clientId,
        Func<LegacyLaunchRequest, string> send, Action<MicrosoftDeviceChallenge> present, CancellationToken token,
        Action<TimeSpan, CancellationToken> pause) {
        token.ThrowIfCancellationRequested();
        ValidateDeviceChallenge(prepared);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var lifetime = TimeSpan.FromSeconds(Seconds(prepared["expires_in"]));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        deadline.CancelAfter(lifetime);
        var challenge = new MicrosoftDeviceChallenge((string)prepared["user_code"]!,
            new Uri((string)prepared["verification_uri"]!), DateTimeOffset.UtcNow.Add(lifetime), stop);
        bool granted = false;
        try {
            present(challenge);
            var result = PollDevice(prepared, clientId, send, deadline.Token, pause);
            deadline.Token.ThrowIfCancellationRequested();
            granted = result.Kind == LegacyLaunchDeviceResultKind.Tokens;
            return result;
        } catch (OperationCanceledException) when (!stop.IsCancellationRequested && deadline.IsCancellationRequested) {
            throw new MicrosoftLoginMessage("$登录验证码已过期，请重新登录。");
        } finally { challenge.Finish(granted); }
    }
}
