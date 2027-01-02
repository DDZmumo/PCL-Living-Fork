// SPDX-License-Identifier: MPL-2.0
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed partial record JobAccess
{
    private sealed class Review(Instance game)
    {
        internal readonly Instance Game = game;
        internal int Consumed;
        internal volatile bool Active;
    }

    private static readonly AsyncLocal<Review?> reviewed = new();
    private Review? ApprovedMods { get; init; }

    public static async Task<JobAccess?> ReviewModsAsync(Instance game, Func<string, string, Task<bool>> confirm)
    {
        PackGuard.ThrowIfLocked(PackFeature.Mods);
        if (PackGuard.ReadPolicy()?[PackFeature.Mods] != PackAccess.Warn) return Update(game) with { Feature = PackFeature.Mods };
        if (!await confirm("修改整合包模组", $"整合包作者提醒，修改「{game.Id}」的模组可能影响兼容性和后续更新。确认继续本次操作吗？"))
            return null;
        return Update(game) with { Feature = PackFeature.Mods, ApprovedMods = new(game) };
    }

    // Consent follows just this task attempt and this instance. A queued
    // retry, a second task or a late callback must obtain fresh consent.
    internal async Task RunReviewed(Func<Task> work)
    {
        if (ApprovedMods is not { } approval) { await work().ConfigureAwait(false); return; }
        if (Interlocked.Exchange(ref approval.Consumed, 1) != 0 || !Paths.SequenceEqual(Update(approval.Game).Paths))
            throw new IOException("请重新确认整合包模组修改。");
        approval.Active = true;
        reviewed.Value = approval;
        try { await work().ConfigureAwait(false); }
        finally { approval.Active = false; reviewed.Value = null; }
    }

    internal static void CheckMods(Instance game)
    {
        PackGuard.ThrowIfLocked(PackFeature.Mods);
        if (PackGuard.ReadPolicy()?[PackFeature.Mods] == PackAccess.Warn &&
            (reviewed.Value is not { Active: true } approval || approval.Game.Folder != game.Folder || approval.Game.Data != game.Data))
            throw new IOException("请先确认本次整合包模组修改。");
    }
}
