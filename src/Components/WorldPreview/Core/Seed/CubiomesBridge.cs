// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
namespace PCLLF.WorldPreview.Core;

internal static partial class CubiomesBridge
{
    const string Library = "cubiomes_pcl";
    static readonly Lazy<IntPtr> Module = new(Load);
    static CubiomesBridge() => NativeLibrary.SetDllImportResolver(typeof(CubiomesBridge).Assembly,
        (name, _, _) => name == Library ? Module.Value : IntPtr.Zero);
    static readonly Lazy<string?> Unavailable = new(() =>
    {
        try
        {
            _ = Module.Value;
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            NotSupportedException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return e is PlatformNotSupportedException or InvalidDataException ? e.Message :
                "未找到匹配的 cubiomes 种子计算库或其运行依赖，请检查当前平台的安装包。";
        }
    });
    internal static string? UnavailableReason => Unavailable.Value;

    static IntPtr LoadExternal(string name, string expected)
    {
        // Never resolve an optional library from the game folder, PATH or CWD.
        string path = Path.Combine(AppContext.BaseDirectory, name);
        using var stream = File.OpenRead(path);
        if (stream.Length > 4 * 1024 * 1024 || Convert.ToHexString(SHA256.HashData(stream)) != expected)
            throw new InvalidDataException("种子计算库校验失败，请重新安装匹配的预览包。");
        return NativeLibrary.Load(path);
    }

    static IntPtr Load()
    {
        var cpu = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsLinux() && cpu == Architecture.X64)
            return LoadExternal("libcubiomes_pcl.so", "A873DE4CE0924155A5181B2E5AF8B666BD96E720948081A6D9384B005298DBBA");
        if (OperatingSystem.IsMacOS() && cpu == Architecture.Arm64)
            return LoadExternal("libcubiomes_pcl.dylib", "4C13D00DEE5684A5F43E83AA1329CBFE19C4A4127D9DC52674E5E3782AEA99AF");
        if (!OperatingSystem.IsWindows() || cpu != Architecture.X64)
            throw new PlatformNotSupportedException("种子预测支持 Windows x64、Linux x64 和 macOS arm64。");
        using var stream = typeof(CubiomesBridge).Assembly.GetManifestResourceStream(Library + ".dll");
        if (stream == null)
            return LoadExternal("cubiomes_pcl.dll", "F3D0B3DE78BE9416E9AEE66DB250FD130D9E7F116A0800EB4EC5DB3D53EE0B28");
        var hash = SHA256.HashData(stream);
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PCL Living Fork", "Native", Convert.ToHexString(hash));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Library + ".dll");
        if (!File.Exists(path))
        {
            string temp = Path.Combine(folder, Guid.NewGuid() + ".tmp");
            try
            {
                stream.Position = 0;
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.CopyTo(file);
                try { File.Move(temp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        using var check = File.OpenRead(path);
        if (!SHA256.HashData(check).SequenceEqual(hash)) throw new InvalidDataException("种子计算库校验失败。");
        return NativeLibrary.Load(path);
    }

    internal sealed class Generator : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Generator() : base(true) { }
        protected override bool ReleaseHandle() { pcl_cb_destroy(handle); return true; }
    }
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)] internal static partial Generator pcl_cb_create(string version, WorldDimension dim, long seed);
    [LibraryImport(Library)] private static partial void pcl_cb_destroy(IntPtr handle);
    [LibraryImport(Library)] internal static partial IntPtr pcl_cb_name(Generator g, int id);
    [LibraryImport(Library)] internal static partial int pcl_cb_sample_biomes(Generator g, int scale, int x, int y, int z, int w, int h, [Out] int[] ids, [Out] int[] pixels);
    [LibraryImport(Library)] internal static partial int pcl_cb_sample_approx_height(Generator g, int x4, int z4, int w, int h, [Out] float[] heights);
    [LibraryImport(Library)] internal static partial void pcl_cb_get_spawn(Generator g, out int x, out int z);
    [LibraryImport(Library)] internal static partial int pcl_cb_is_slime_chunk(long seed, int cx, int cz);
    [LibraryImport(Library)] internal static partial int pcl_cb_find_structures(Generator g, int type, int x0, int z0, int x1, int z1, [Out] int[] pairs, int cap);
}
