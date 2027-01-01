// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private async Task SignIn()
    {
        RequireIdle();
        if (vm.Page != Route.Login || vm.PickerMethod is not (LoginMethod.Follow or LoginMethod.Microsoft)) return;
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
                account = await MicrosoftSession.SignIn(progress, ct);
                ct.ThrowIfCancellationRequested();
            }, Retryable: false));
            vm.Redraw();
            await job.Completion;
            if (!accepting || !owner() || vm.Page != Route.Login || vm.Lifetime.IsCancellationRequested ||
                job.State != DesktopJobState.Succeeded || account == null) return;
            signedAccounts.RemoveAll(entry => entry.Id == account.Id);
            signedAccounts.Add(account);
            focusedAccount = null;
            Data.HintBuy = true;
            vm.SelectIdentity(null, account, null);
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
}
