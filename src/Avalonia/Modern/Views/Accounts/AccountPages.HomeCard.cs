// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    // Both account surfaces share the same identity keys and decoding limits.
    internal (string? Key, string Uuid) ActiveIdentity()
    {
        if (vm.External is { } site) return (ExternalKey(site.Server, site.Id), site.Id.Replace("-", ""));
        var local = vm.EffectiveMethod == LoginMethod.Offline ? Data.Profiles.Find(p => p.Name == vm.Player) : null;
        if (local == null && vm.Account == null) return (null, "");
        var identity = new Identity(local, vm.Account);
        return (identity.Key, identity.Id.Replace("-", ""));
    }

    internal static Bitmap LoadCardPicture(string path) => AccountBackground(path);

    internal void ChooseCardPicture(string key) => _ = Guard(async () =>
    {
        if (await Pick("选择卡片背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } file) return;
        using var test = await Task.Run(() => AccountBackground(file));
        if (vm.Lifetime.IsCancellationRequested || ActiveIdentity().Key != key) return;
        Data.AccountPictures[key] = file;
        vm.Save();
        vm.Redraw();
    });
}
