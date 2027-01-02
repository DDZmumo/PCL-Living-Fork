// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using PCLLF.Desktop.Platform;

namespace PCLLF.Host.Windows;

// A short-lived shell balloon, independent of the launcher's restore tray icon.
// This also works for portable builds that have no installed AppUserModelID.
internal sealed class WindowsNotifications : DesktopNotifications
{
    internal Func<nint>? Window { get; set; }
    private int revision;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Notification
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", ExactSpelling = true)]
    private static extern bool Notify(uint action, ref Notification data);
    [DllImport("user32.dll", EntryPoint = "LoadIconW", ExactSpelling = true)]
    private static extern nint LoadIcon(nint instance, nint resource);

    protected override Task<bool> ShowAsync(string message, bool attention, CancellationToken token)
    {
        nint owner = Window?.Invoke() ?? 0;
        if (owner == 0) return Task.FromResult(false);
        var info = new Notification
        {
            Size = (uint)Marshal.SizeOf<Notification>(), Window = owner, Id = 0x50434C, Flags = 0x02 | 0x04,
            Tip = "PCL Living Fork", Title = "PCL Living Fork", Icon = LoadIcon(0, 32512),
            Info = message, InfoFlags = (attention ? 2u : 1u) | 0x80 // NIIF_RESPECT_QUIET_TIME
        };
        Notify(0, ref info); // NIM_ADD may fail if another notice is still visible.
        info.Flags = 0x10; // NIF_INFO
        bool shown = Notify(1, ref info);
        if (shown) _ = RemoveAsync(info, ++revision, token);
        else Notify(2, ref info);
        return Task.FromResult(shown);
    }

    private async Task RemoveAsync(Notification info, int current, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(12), token); }
        catch (OperationCanceledException) { }
        if (revision == current) Notify(2, ref info);
    }
}
