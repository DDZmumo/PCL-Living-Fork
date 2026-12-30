// Extracted from LF ResourceSearcher.cs. Repository LICENCE applies.
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PCLCS.Platform;

[SupportedOSPlatform("windows")]
public static class WindowsSearchText {
    // Keep LF's traditional-to-simplified search rule without depending on
    // VisualBasic's locale availability check under the modern ICU runtime.
    public static string SimplifyChinese(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        const uint simplifiedChinese = 0x02000000;
        int count = LCMapStringEx("zh-CN", simplifiedChinese, value, value.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (count == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法转换中文搜索关键词。");
        char[] output = new char[count];
        int written = LCMapStringEx("zh-CN", simplifiedChinese, value, value.Length, output, output.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (written == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法转换中文搜索关键词。");
        return new string(output, 0, written);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int LCMapStringEx(string localeName, uint flags, string source, int sourceCount,
        [Out] char[]? destination, int destinationCount, IntPtr version, IntPtr reserved, IntPtr sortHandle);
}
