// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace PCLCS;

public sealed class WindowsJavaInstallerPlatform : Platform.IJavaInstallerPlatform {
    public void VerifyPublisher(string path, string vendor) => WindowsInstallerTrust.Verify(path, vendor);
    public int RunInstaller(ProcessStartInfo start) {
        try {
            using var process = Process.Start(start) ?? throw new IOException(LauncherText.Get("无法启动 Windows Installer。"));
            process.WaitForExit();
            return process.ExitCode;
        } catch (Win32Exception e) when (e.NativeErrorCode == 1223) {
            throw new IOException(LauncherText.Get("已取消管理员授权，未安装 Java。安装包已留在桌面。"), e);
        }
    }
}

// WinVerifyTrust checks the Authenticode policy. The MSI API recovers the actual signer
// of the package. A trusted signature by a different publisher is not sufficient.
public static partial class WindowsInstallerTrust {
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FileInfo {
        internal uint Size;
        internal char* Path;
        internal nint Handle, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct TrustData {
        internal uint Size;
        internal nint Policy, Client;
        internal uint Ui, Revocation, Choice;
        internal FileInfo* File;
        internal uint StateAction;
        internal nint State, Url;
        internal uint Flags, Context;
        internal nint Settings;
    }

    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int WinVerifyTrust(nint hwnd, Guid* action, TrustData* data);
    [LibraryImport("msi.dll", EntryPoint = "MsiGetFileSignatureInformationW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetSigner(string path, uint flags, out nint signer, nint hash, nint hashSize);
    [LibraryImport("crypt32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CertFreeCertificateContext(nint context);

    public static unsafe void Verify(string path, string vendor) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* text = path) {
            var file = new FileInfo { Size = (uint)sizeof(FileInfo), Path = text };
            var trust = new TrustData { Size = (uint)sizeof(TrustData), Ui = 2, Revocation = 1, Choice = 1, File = &file };
            if (WinVerifyTrust(-1, &policy, &trust) != 0)
                throw new InvalidDataException(LauncherText.Get("Windows 未能验证安装包签名，已停止安装。"));
        }
        nint context = 0;
        try {
            if (GetSigner(path, 1, out context, 0, 0) == 0 && context != 0) {
                using var cert = new X509Certificate2(context);
                if (PublisherMatches(vendor, cert.GetNameInfo(X509NameType.SimpleName, false))) return;
            }
            throw new InvalidDataException(LauncherText.Get("安装程序签名与 Java 发行商不符，已停止安装。"));
        } finally { if (context != 0) CertFreeCertificateContext(context); }
    }

    internal static bool PublisherMatches(string vendor, string publisher) => vendor switch {
        "temurin" => publisher is "Eclipse Foundation" or "Eclipse Foundation, Inc." or "Eclipse.org Foundation, Inc." or "Eclipse Foundation AISBL" or "Eclipse Adoptium",
        "microsoft" => publisher is "Microsoft Corporation",
        "zulu" => publisher is "Azul Systems, Inc." or "Azul Systems Inc.",
        "liberica" => publisher is "BellSoft" or "BellSoft Inc." or "BellSoft, Inc.",
        "corretto" => publisher is "Amazon.com Services LLC" or "Amazon Web Services, Inc." or "Amazon.com, Inc.",
        "semeru" => publisher is "International Business Machines Corporation" or "IBM Corporation",
        "sap_machine" => publisher is "SAP SE",
        _ => false
    };
}
