// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeloongCore;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Presentation.Accounts;
using LaunchEngine = PCLCS.LegacyLaunchEngine<PCL.ModMinecraft.McInstance, PCL.ModMinecraft.McInstance.McInstanceState, PCL.ModMinecraft.McInstanceCardType, PCL.ModLaunch.McLaunchOptions, PCL.ModLaunch.McLoginData, PCL.ModLaunch.McLoginServer, PCL.ModLaunch.McLoginMs, PCL.ModLaunch.McLoginLegacy, PCL.ModWatcher.Watcher>;

namespace PCL;

internal sealed partial class OnboardingBackend
{
    private static IDictionary<string, object?> AuthenticateOnboardingMicrosoft(Action<OnboardingDeviceCode> showCode, CancellationToken cancellation)
    {
        using var client = CreateOnboardingSignInClient();
        var input = new ModLaunch.McLoginMs();
        IDictionary<string, object?>? session = null;

        // Run the normal six-step Microsoft flow with presentation callbacks bound to the guide.
        var engine = new LaunchEngine(new()
        {
            AccountSnapshot = prefix => Settings.AccountSnapshot(prefix),
            OAuthClientId = () => ModSecret.OAuthClientId,
            Request = request => SendOnboardingMicrosoftRequest(client, request, 20000, cancellation),
            DeviceLoginPrompt = prepared => new(PollOnboardingMicrosoftCode(client, prepared, showCode, cancellation)),
            Message = message => throw new OnboardingSignInFailure(message.Text.Split('\r', '\n')[0]),
            NewThread = (work, _) => work(),
            FilterAccessToken = ModMinecraft.FilterAccessToken,
            FilterUserName = ModMinecraft.FilterUserName,
            Debug = () => false,
            // Stage the resulting session so the dispatcher can save it and switch provider together.
            SaveMicrosoftSession = (values, _, _) => session = values,
            WriteSetting = (_, _) => { }
        });
        engine.McLoginMsStart(new LegacyLaunchTask<ModLaunch.McLoginMs, ILegacyLaunchLoginResult>
        {
            ReadInput = () => input,
            ReadForceRestarting = () => true,
            ReadCanceled = () => cancellation.IsCancellationRequested,
            WriteProgress = _ => { },
            WriteOutput = _ => { }
        });
        return session ?? throw new OnboardingSignInFailure("Microsoft 未返回登录会话，请重试。");
    }

    private static Func<LegacyLaunchDeviceResult?> PollOnboardingMicrosoftCode(HttpClient client, JObject prepared,
        Action<OnboardingDeviceCode> showCode, CancellationToken cancellation)
    {
        string? code = (string?)prepared["user_code"];
        int lifetime = (int?)prepared["expires_in"] ?? 0;
        int interval = (int?)prepared["interval"] ?? 0;
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace((string?)prepared["device_code"]) || lifetime <= 0 ||
            interval <= 0 || !Uri.TryCreate((string?)prepared["verification_uri"], UriKind.Absolute, out var address) ||
            address.Scheme != Uri.UriSchemeHttps)
            throw new OnboardingSignInFailure("Microsoft 返回的登录验证码无效，请重试。");

        var duration = TimeSpan.FromSeconds(lifetime);
        var expiresAt = DateTimeOffset.UtcNow + duration;
        using var polling = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        polling.CancelAfter(duration);
        cancellation.ThrowIfCancellationRequested();
        showCode(new OnboardingDeviceCode(code, address.AbsoluteUri, expiresAt));

        object? result = null;
        var stopwatch = Stopwatch.StartNew();
        var pollInterval = TimeSpan.FromSeconds(interval);
        TimeSpan nextPoll = TimeSpan.Zero;
        // The legacy poller already runs on this sign-in's worker. Its presentation actions are supplied by the guide.
        var poller = new LegacyDeviceLoginDialog<JObject>(new()
        {
            Content = value => value,
            IsExited = _ => result is not null || polling.IsCancellationRequested,
            SetExited = (_, _) => { },
            SetResult = (_, value) => result = value,
            SetTitle = _ => { },
            SetCaption = _ => { },
            SetWebEvent = _ => { },
            SetCopyEvent = _ => { },
            OpenWebsite = _ => { },
            ClipboardSet = _ => { },
            LaunchLog = _ => { },
            Hint = (_, _) => { },
            RunInNewThread = (work, _) => work(),
            OAuthClientId = () => ModSecret.OAuthClientId,
            RestartException = () => new OnboardingSignInFailure("请在微软登录页面选择使用密码，再重试。"),
            Request = (url, method, content, type, timeout, _, _) =>
            {
                // The legacy pending retry delay can be shorter than the interval returned by Microsoft.
                TimeSpan delay = nextPoll - stopwatch.Elapsed;
                if (delay > TimeSpan.Zero) Task.Delay(delay, polling.Token).GetAwaiter().GetResult();
                nextPoll = stopwatch.Elapsed + pollInterval;
                return SendOnboardingMicrosoftRequest(client, new()
                {
                    Url = url, Method = method, Content = content, ContentType = type
                }, timeout, polling.Token);
            }
        });
        poller.Initialize(prepared);
        cancellation.ThrowIfCancellationRequested();
        if (polling.IsCancellationRequested) throw new OnboardingSignInFailure("登录验证码已过期，请重试。");
        if (result is Exception error) return () => new() { Kind = LegacyLaunchDeviceResultKind.Error, Error = error };
        if (result is string[] { Length: 2 } tokens && !string.IsNullOrWhiteSpace(tokens[0]) && !string.IsNullOrWhiteSpace(tokens[1]))
            return () => new() { Kind = LegacyLaunchDeviceResultKind.Tokens, AccessToken = tokens[0], RefreshToken = tokens[1] };
        throw new OnboardingSignInFailure("Microsoft 未返回完整的登录凭据，请重试。");
    }

    private static string SendOnboardingMicrosoftRequest(HttpClient client, LegacyLaunchRequest data, int timeout, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        using var request = new HttpRequestMessage(data.Method ?? HttpMethod.Get, data.Url);
        if (data.Content is string content)
            request.Content = new StringContent(content, data.Encoding ?? Encoding.UTF8, data.ContentType ?? "application/json");
        if (data.Headers is { } headers)
            for (int index = 0; index < headers.GetLength(0); index++)
                request.Headers.TryAddWithoutValidation(headers[index, 0], headers[index, 1]);

        using var response = client.SendAsync(request, deadline.Token).GetAwaiter().GetResult();
        string body = response.Content.ReadAsStringAsync(deadline.Token).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestCodeException($"Microsoft 登录请求返回 HTTP {(int)response.StatusCode}。", response.StatusCode, body);
        return body;
    }
}
