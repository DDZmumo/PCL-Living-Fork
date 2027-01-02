// SPDX-License-Identifier: MPL-2.0
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace PCLLF.Host.Windows;

internal static class GameWindowNative
{
    internal const uint QueryLimited = 0x1000, Synchronize = 0x100000, WaitTimeout = 258;
    internal const uint SetText = 0x000C, SendFlags = 0x0001 | 0x0002 | 0x0020; // BLOCK | ABORTIFHUNG | ERRORONEXIT
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate int EnumCallback(nint window, nint parameter);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern SafeProcessHandle OpenProcess(uint access, int inherit, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref uint size);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int EnumWindows(EnumCallback callback, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int IsIconic(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int IsZoomed(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int GetClassNameW(nint window, StringBuilder type, int capacity);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int GetWindowTextW(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, string text,
        uint flags, uint timeout, out nuint result);
}
