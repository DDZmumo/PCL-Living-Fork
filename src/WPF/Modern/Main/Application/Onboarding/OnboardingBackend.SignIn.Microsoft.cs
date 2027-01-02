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
    private static IDictionary<string, object?> AuthenticateOnboardingMicrosoft(Action<OnboardingDeviceCode> showCode, PCLCS.Applications.AccountRequest request)
    {
        var cancellation = request.Token;
        using var client = CreateOnboardingSignInClient();
        var input = new ModLaunch.McLoginMs();
        IDictionary<string, object?>? session = null;

        // Run the normal six-step Microsoft flow with presentation callbacks bound to the guide.
        var engine = new LaunchEngine(new()
        {
            AccountSnapshot = prefix => Settings.AccountSnapshot(prefix),
            OAuthClientId = () => ModSecret.OAuthClientId,
            Request = request => MicrosoftLoginNetwork.Send(client, request),
            PresentDeviceChallenge = item => showCode(new OnboardingDeviceCode(
                item.UserCode, item.VerificationUri.AbsoluteUri, item.ExpiresAt)),
            ResolveAccountIssue = issue => throw new OnboardingSignInFailure(issue switch {
                MicrosoftAccountIssue.PasswordRequired => "请在微软登录页面选择使用密码，再重试。",
                MicrosoftAccountIssue.Entitlement => "此账号没有有效的 Minecraft 游戏所有权。",
                MicrosoftAccountIssue.RegisterXbox => "请先注册 Xbox 账户。",
                MicrosoftAccountIssue.CreateProfile => "请先创建 Minecraft 玩家档案。",
                _ => "Microsoft 或 Xbox 拒绝了本次登录，请检查账号状态。"
            }),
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
            WriteProgress = request.ReportProgress,
            WriteOutput = _ => { }
        });
        return session ?? throw new OnboardingSignInFailure("Microsoft 未返回登录会话，请重试。");
    }

}
