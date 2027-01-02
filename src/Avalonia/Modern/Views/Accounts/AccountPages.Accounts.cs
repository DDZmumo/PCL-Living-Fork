// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    private async Task SignIn(bool remember = false, SavedMicrosoftAccount? restore = null)
    {
        RequireIdle();
        if (vm.CancelDeviceLogin != null || vm.Page != Route.Login || vm.PickerMethod is not (LoginMethod.Follow or LoginMethod.Microsoft)) return;
        var client = ApplicationId;
        var setting = Data.MicrosoftClientId;
        if (client.Length == 0 || restore != null && !restore.Uses(client))
            throw new IOException("请先配置与账号对应的授权应用。");
        var credential = remember || restore != null
            ? new MicrosoftCredential(vm.Services.Credentials ?? throw new IOException("系统凭据服务不可用。"), restore)
            : null;
        var owner = vm.CaptureSelection();
        var accepting = true;
        MicrosoftSession? account = null;
        DesktopJobItem? job = null;
        vm.Prompt = null;
        void Cancel()
        {
            if (!accepting) return;
            accepting = false;
            vm.Prompt = null;
            if (job != null && job.CanCancel) vm.JobQueue.Cancel(job);
        }
        void Observe()
        {
            if (!accepting || job?.Cancelling != true) return;
            Cancel();
            if (vm.Page == Route.Login) vm.Redraw();
        }
        var progress = new Progress<DevicePrompt?>(value =>
        {
            if (!accepting || job?.State != DesktopJobState.Running || job.Cancelling ||
                vm.Page != Route.Login || !owner() || vm.Lifetime.IsCancellationRequested) return;
            vm.Prompt = value;
            vm.Redraw();
        });
        vm.CancelDeviceLogin = Cancel;
        vm.JobProgressChanged += Observe;
        try
        {
            job = vm.JobQueue.Enqueue(new("Microsoft 登录", async (_, ct) =>
            {
                account = await MicrosoftSession.SignIn(progress, ct, credential, setting);
                ct.ThrowIfCancellationRequested();
            }, Retryable: false));
            vm.Redraw();
            await job.Completion;
            if (credential is { Revoked: true } && restore != null && !vm.Lifetime.IsCancellationRequested)
            {
                Data.SavedMicrosoft.Remove(restore);
                foreach (var accountToRemove in signedAccounts.Where(restore.Matches).ToArray())
                {
                    signedAccounts.Remove(accountToRemove);
                    vm.ForgetSession(accountToRemove);
                }
                vm.TrySave();
            }
            if (!accepting || !owner() || vm.Page != Route.Login || vm.Lifetime.IsCancellationRequested ||
                job.State != DesktopJobState.Succeeded || account == null || ApplicationId != client) return;
            var before = signedAccounts.ToArray();
            var hints = Data.HintBuy;
            var saved = Data.SavedMicrosoft.ToList();
            var bookmark = credential?.Account;
            if (bookmark != null)
            {
                Data.SavedMicrosoft.RemoveAll(entry => entry.Matches(account));
                Data.SavedMicrosoft.Add(bookmark);
            }
            signedAccounts.RemoveAll(entry => entry.Id == account.Id);
            signedAccounts.Add(account);
            focusedAccount = null;
            Data.HintBuy = true;
            bool selected = false;
            try { selected = vm.SelectIdentity(null, account, null); }
            finally
            {
                if (!selected)
                {
                    signedAccounts.Clear();
                    signedAccounts.AddRange(before);
                    Data.SavedMicrosoft = saved;
                    Data.HintBuy = hints;
                }
            }
            if (selected && credential != null && !vm.Lifetime.IsCancellationRequested)
            {
                try { await credential.SaveAsync(vm.Lifetime.Token); }
                catch (OperationCanceledException) when (vm.Lifetime.IsCancellationRequested) { }
                catch (IOException error)
                {
                    Data.SavedMicrosoft = saved;
                    vm.TrySave();
                    vm.Notify(error.Message + " 本次登录仍然有效，本次授权未保存。");
                }
            }
        }
        finally
        {
            accepting = false;
            vm.CancelDeviceLogin = null;
            vm.JobProgressChanged -= Observe;
            vm.Prompt = null;
            if (vm.Page == Route.Login && !vm.Lifetime.IsCancellationRequested) vm.Redraw();
        }
    }

    private async Task ForgetSavedAsync(SavedMicrosoftAccount saved)
    {
        if (vm.CancelDeviceLogin != null) throw new IOException("请等待账号登录完成。");
        var store = vm.Services.Credentials ?? throw new IOException("系统凭据服务不可用。");
        await saved.RemoveAsync(store, vm.Lifetime.Token);
        Data.SavedMicrosoft.Remove(saved);
        vm.TrySave();
    }

    private async Task ForgetMicrosoftAsync(MicrosoftSession account)
    {
        if (vm.CancelDeviceLogin != null) throw new IOException("请等待账号登录完成。");
        if (Data.SavedMicrosoft.FirstOrDefault(item => item.Matches(account)) is { } saved)
        {
            // Never report success while a recoverable grant remains in a locked vault.
            await ForgetSavedAsync(saved);
        }
        signedAccounts.Remove(account);
        vm.ForgetSession(account);
    }
}
