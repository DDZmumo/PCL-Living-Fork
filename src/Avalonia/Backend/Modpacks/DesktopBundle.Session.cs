// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed partial class DesktopBundle
{
    private const string Receipt = "PCL/BundleReceipt.txt";
    private sealed record State(string Identity, bool Prepared, bool Unlocked);
    private ProfileFile profile = null!;
    private State state = null!;
    private ModpackPolicy? rules;
    private string game = null!;
    private int preparing;
    private volatile bool temporaryUnlock;
    private string? stagingPack;
    internal static DesktopBundle? Current { get; private set; }
    public bool Enabled => Restricted && !temporaryUnlock && !state.Unlocked;
    public bool PermanentlyUnlocked => state.Unlocked;
    public bool Prepared => state.Prepared;
    public bool Preparing => Volatile.Read(ref preparing) == 1;
    internal ModpackPolicy? ActiveRules => Enabled ? rules : null;
    internal bool PinsInstance => ActiveRules?.Locked(PackFeature.Switch) == true;
    public string GameDirectory => game;

    internal static bool TryInitializeHost(out string? reason)
    {
        reason = null;
        try
        {
            var bundle = Read(AppContext.BaseDirectory, StandalonePayload.CurrentRid);
            if (bundle == null) return true;
            DesktopPaths.UseBundle(bundle.ProfileKey);
            bundle.Attach(DesktopPaths.Config, DesktopPaths.DefaultGame);
            Current = bundle;
            PackGuard.ModeEnabled = () => bundle.Enabled;
            PackGuard.ReadPolicy = () => bundle.ActiveRules;
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or FormatException or OverflowException or InvalidCastException or Newtonsoft.Json.JsonException or
            InvalidOperationException or NotSupportedException)
        {
            reason = "随包文件、权限或配置无效。请完整解压可信来源的 ZIP 后再试。未打开普通预览版配置。";
            return false;
        }
    }

    internal void Attach(string config, string gameDirectory)
    {
        CloneService.NoLinks(config);
        CloneService.NoLinks(gameDirectory);
        game = gameDirectory;
        rules = ReadRules();
        profile = new ProfileFile(Child(config, "bundle-state.json"));
        state = profile.Load(() => new State(Identity, false, false), value => value.Identity == Identity);
        // A crash after Directory.Move but before recording completion must
        // not start a second installation or adopt an unrelated instance.
        // A second invocation may still be handing off to the owner. Recovery
        // here is read-only, the next owner write persists the receipt.
        // A temporary unlock can leave a different folder selected or remove
        // the pinned instance. Last session's flag cannot identify its replacement.
        if (!state.Prepared || PinsInstance) state = state with { Prepared = HasReceipt() };
    }

    public void Unlock(bool permanently)
    {
        if (!Restricted || Preparing) throw new InvalidOperationException("当前无法解除整合包限制。");
        if (permanently)
        {
            var next = state with { Unlocked = true };
            profile.Save(next);
            state = next;
        }
        temporaryUnlock = true;
    }

    private void RecordPrepared()
    {
        var next = state with { Prepared = true };
        profile.Save(next);
        state = next;
    }

    internal bool HasReceipt()
    {
        var target = Child(game, "versions/" + Name);
        var receipt = Child(target, Receipt);
        return File.Exists(Child(target, Name + ".json")) && File.Exists(receipt) &&
            ExportCatalog.ReadBounded(receipt, 128).AsSpan().SequenceEqual(System.Text.Encoding.ASCII.GetBytes(Identity));
    }

    internal bool Matches(Instance candidate)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(game, candidate.Root, comparison)) return false;
        return string.Equals(Name, candidate.Id, comparison) || OperatingSystem.IsMacOS() &&
            string.Equals(Name.Normalize(), candidate.Id.Normalize(), StringComparison.Ordinal);
    }

    // Selection and launch are read-only. Only a catalog refresh can clear
    // Prepared together with the stale selection in the view model.
    internal bool Accepts(Instance candidate) => !PinsInstance || Prepared && Matches(candidate) && HasReceipt();

    internal bool RecheckPinnedReceipt()
    {
        if (PinsInstance && Prepared && !HasReceipt()) state = state with { Prepared = false };
        return Prepared;
    }

    // An installation capability is bound to this exact folder and request,
    // never a process-wide unlock. Other tasks still see the full policy.
    internal void CheckInstall(string root, string name, string? pack)
    {
        if (!Preparing || game != root || name != Name || pack == null || stagingPack != pack)
            throw new InvalidOperationException("首次准备请求与当前整合包不匹配。");
        binding.Validate();
        CloneService.NoLinks(root);
    }

    internal void WriteReceipt(string stage)
    {
        using var marker = new FileStream(Child(stage, Receipt), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        marker.Write(System.Text.Encoding.ASCII.GetBytes(Identity));
    }

    public JobAccess PreparationAccess => JobAccess.Install(game, Name) with { Preparation = this };

    public async Task PrepareAsync(int workers, IProgress<Transfer> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref preparing, 1, 0) != 0) throw new IOException("整合包正在准备中。");
        try
        {
            if (Prepared) return;
            if (HasReceipt()) { RecordPrepared(); return; }
            CloneService.NoLinks(game);
            Directory.CreateDirectory(game);
            var owner = DirectoryBinding.Capture(game);
            Downloads.NewTarget(game, Name);
            var temp = Directory.CreateTempSubdirectory("PCLLF-bundle-");
            try
            {
                string copy = Child(temp.FullName, Archive);
                await using (var destination = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await CopyVerifiedAsync(destination, progress, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                owner.Validate();
                stagingPack = Child(game, ".pack-" + Guid.NewGuid().ToString("N"));
                await Modpacks.InstallContent(copy, game, Name, workers, progress, ct, stagingPack, this).ConfigureAwait(false);
                owner.Validate();
                if (!HasReceipt()) throw new IOException("未能核实随包安装结果。请保留已有实例。");
                RecordPrepared();
            }
            finally { temp.Delete(true); }
        }
        finally
        {
            stagingPack = null;
            Interlocked.Exchange(ref preparing, 0);
        }
    }
}
