// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS;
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
            Request = request => MicrosoftLoginNetwork.Send(client, request),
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
            CreateCancellationToken = () => cancellation,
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
        int interval = (int?)prepared["interval"] ?? 5;
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace((string?)prepared["device_code"]) || lifetime <= 0 ||
            interval <= 0 || !Uri.TryCreate((string?)prepared["verification_uri"], UriKind.Absolute, out var address) ||
            address.Scheme != Uri.UriSchemeHttps)
            throw new OnboardingSignInFailure("Microsoft 返回的登录验证码无效，请重试。");

        cancellation.ThrowIfCancellationRequested();
        showCode(new OnboardingDeviceCode(code, address.AbsoluteUri, DateTimeOffset.UtcNow.AddSeconds(lifetime)));
        var result = MicrosoftLoginNetwork.PollDevice(prepared, ModSecret.OAuthClientId,
            request => MicrosoftLoginNetwork.Send(client, request), cancellation);
        if (result.Kind == LegacyLaunchDeviceResultKind.Restart)
            throw new OnboardingSignInFailure("请在微软登录页面选择使用密码，再重试。");
        return () => result;
    }
}
