// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PCLLF.MMCC.Core;

namespace PCLCS;

public static partial class MmcJavaRuntimeSelector {
    internal static string HostPlatform => OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "linux" :
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "osx" :
        throw new PlatformNotSupportedException("当前架构不支持 MMC 运行环境。");

    internal static string JavaFile => OperatingSystem.IsWindows() ? "java.exe" : "java";
    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static bool MatchesHost(MmcRuntimeEnvironment environment) =>
        environment.OperatingSystem == HostPlatform && (OperatingSystem.IsWindows() ||
            environment.JavaBitness == 64 && environment.Architecture == (OperatingSystem.IsMacOS() ? "arm64" : "x86_64"));

    /// <summary>Probe one host-selected Java before compiling an import or a component change.</summary>
    public static async Task<MmcRuntimeJavaSnapshot> ProbeComponentAsync(string file, CancellationToken token) {
        if (!Path.GetFileName(file).Equals(JavaFile, PathComparison)) throw new IOException($"请选择实际的 {JavaFile} 文件。");
        Probed selected = await ProbeAsync(BinFolder(file), null, token).ConfigureAwait(false);
        if (selected.Runtime.Bitness != 64 || !string.Equals(Path.GetFullPath(file), selected.Runtime.ExecutablePath, PathComparison))
            throw new IOException("请选择实际的 64 位 Java 安装目录。");
        return selected.Runtime;
    }

    // Check the executable format independently from the JVM's -XshowSettings
    // report. A Rosetta / x86_64 slice alone must never supply arm64 natives.
    private static async Task<Image> UnixImageAsync(FileStream input, byte[] header, CancellationToken token) {
        ushort machine, magic;
        string architecture;
        if (HostPlatform == "linux") {
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x7f454c46 ||
                header[4] != 2 || header[5] != 1 || header[6] != 1 ||
                BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(16)) is not (2 or 3) ||
                BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(18)) != 62)
                Fail("MMC_JAVA_IMAGE", "请选择 Linux x64 的 ELF Java 程序。");
            machine = 62;
            magic = 0x7f45;
            architecture = "x86_64";
        } else {
            const uint Arm64 = 0x0100000c;
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (type is 0xcafebabe or 0xcafebabf) {
                uint count = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                int stride = type == 0xcafebabe ? 20 : 32;
                if (count is 0 or > 64 || 8 + count * stride > input.Length)
                    Fail("MMC_JAVA_IMAGE", "Java 通用程序的架构表损坏。");
                input.Position = 8;
                byte[] record = new byte[stride];
                for (int i = 0; i < count; i++) {
                    await input.ReadExactlyAsync(record, token).ConfigureAwait(false);
                    if (BinaryPrimitives.ReadUInt32BigEndian(record) != Arm64) continue;
                    ulong offset = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(8))
                        : BinaryPrimitives.ReadUInt64BigEndian(record.AsSpan(8));
                    ulong size = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(12))
                        : BinaryPrimitives.ReadUInt64BigEndian(record.AsSpan(16));
                    if (offset < 8UL + count * (ulong)stride || offset > (ulong)input.Length ||
                        size < (ulong)header.Length || size > (ulong)input.Length - offset)
                        Fail("MMC_JAVA_IMAGE", "Java 通用程序的 arm64 区段损坏。");
                    input.Position = (long)offset;
                    await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
                    break;
                }
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0xfeedfacf ||
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != Arm64 ||
                BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12)) != 2)
                Fail("MMC_JAVA_IMAGE", "请选择含 Apple Silicon 架构的 macOS Java 程序。");
            machine = 12;
            magic = 0xfacf;
            architecture = "arm64";
        }
        input.Position = 0;
        string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
        return new(hash, architecture, 64, machine, magic);
    }
}
