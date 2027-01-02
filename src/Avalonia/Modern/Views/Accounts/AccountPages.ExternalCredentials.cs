// SPDX-License-Identifier: MPL-2.0
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class AccountPages
{
    private readonly HashSet<string> rememberSites = new(StringComparer.Ordinal);
    private bool editingSiteCredential;

    private void RequireSiteIdle()
    {
        RequireIdle();
        if (editingSiteCredential) throw new IOException("请等待系统凭据操作完成。");
    }

    private async Task SaveSelectedRole(ExternalAccount account, ExternalSession selected)
    {
        if (!rememberSites.Contains(account.Server) || vm.Services.Credentials is not { } vault) return;
        editingSiteCredential = true;
        try
        {
            await account.SaveAsync(selected, vault, vm.Lifetime.Token);
            if (vm.Lifetime.IsCancellationRequested || Data.RememberedSites.Contains(account.Server)) return;
            Data.RememberedSites.Add(account.Server);
            if (vm.TrySave()) return;
            Data.RememberedSites.Remove(account.Server);
            await ExternalAccount.ForgetAsync(account.Server, vault, vm.Lifetime.Token);
            vm.Notify("站点设置未能保存，仅保留本次会话。");
        }
        catch (OperationCanceledException) when (vm.Lifetime.IsCancellationRequested) { }
        catch (IOException error) { vm.Notify(error.Message + " 本次登录有效，新授权未保存。"); }
        finally { editingSiteCredential = false; }
    }

    private async Task RestoreSite(string server)
    {
        RequireSiteIdle();
        var page = Token;
        var owner = vm.CaptureSelection();
        if (!MayUseServer(server) || !Data.RememberedSites.Contains(server) || vm.Services.Credentials is not { } store)
            throw new IOException("当前站点没有可用的登录授权。");
        if (!await vm.Confirm("恢复外置登录", "仅向以下站点刷新上次记住的角色授权，确认后使用该角色。\n" + server) ||
            page.IsCancellationRequested || !owner()) return;
        RequireSiteIdle();
        (ExternalAccount Account, ExternalSession Session)? result = null;
        bool revoked = false;
        var job = vm.JobQueue.Enqueue(new("恢复外置登录", async (_, ct) =>
        {
            try { result = await ExternalAccount.RestoreAsync(server, store, ct); }
            catch (ExternalAccount.RejectedSession) { revoked = true; throw; }
            ct.ThrowIfCancellationRequested();
        }, Retryable: false));
        using var cancel = page.Register(() => vm.JobQueue.Cancel(job));
        await job.Completion;
        if (revoked && !vm.Lifetime.IsCancellationRequested)
        {
            Data.RememberedSites.RemoveAll(value => value == server);
            vm.TrySave();
            if (!page.IsCancellationRequested) vm.Redraw();
            return;
        }
        if (page.IsCancellationRequested || !owner() || !MayUseServer(server) ||
            job.State != DesktopJobState.Succeeded || result is not { } accepted) return;
        if (!vm.SelectIdentity(null, null, accepted.Session)) return;
        siteSessions[server] = accepted.Account;
        rememberSites.Add(server);
        displayedSite = server;
        siteForm = focusedAccount = null;
        if (vm.Page == Route.Accounts) vm.Redraw();
        await SaveSelectedRole(accepted.Account, accepted.Session);
    }

    private async Task ClearSiteGrant(string server)
    {
        if (!Data.RememberedSites.Contains(server)) return;
        var store = vm.Services.Credentials ?? throw new IOException("无法访问系统凭据，请先解锁后再移除授权。");
        await ExternalAccount.ForgetAsync(server, store, vm.Lifetime.Token);
        Data.RememberedSites.RemoveAll(value => value == server);
    }
}
