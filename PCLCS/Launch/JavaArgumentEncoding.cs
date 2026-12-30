// SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace PCLCS;

internal static class JavaArgumentEncoding {
    // Resolve the Windows ANSI code page without changing global encoding providers.
    private static readonly Encoding WindowsAnsi = CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.UTF8;
    internal static bool LosesText(string value) => OperatingSystem.IsWindows() && !value.All(char.IsAscii) &&
        !string.Equals(WindowsAnsi.GetString(WindowsAnsi.GetBytes(value)), value, StringComparison.Ordinal);
}
