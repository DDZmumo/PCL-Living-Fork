// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using PCLCS;

namespace PCLLF.Desktop.Backend;

// Only the host's own reviewed support resources may be added to the JVM.
// The JAR path is an ASCII leaf relative to the game or its private native
// directory. No user argument, version JSON or pack supplies an agent path.
internal sealed record LaunchSupport(bool Wrapper, bool Keybind, bool Lwjgl)
{
    internal const string LwjglName = "LwjglUnsafeAgent.jar";
    internal const string WrapperName = "JavaWrapper.jar";
    private const string LwjglDigest = "6C07D3508DC090A12076876BDC227A19CE195A41C9E2C6535C3F82213B1B2015";
    internal static bool UsesWrapper(AdvancedLaunchOptions settings) => OperatingSystem.IsWindows() &&
        !settings.DisableJavaWrapper && CodePagesEncodingProvider.Instance.GetEncoding(0)?.CodePage != 936;

    internal static bool NeedsKeybind(Instance game, int major, AdvancedLaunchOptions settings) =>
        !settings.DisableKeybindPatch && ModKeybindPatch.Applies(game.LoaderFlags, game.Version, game.LoaderVersion, major);

    internal static LaunchSupport Resolve(DesktopGameProfile profile, int major,
        IEnumerable<LegacyMinecraftLibrary> files, AdvancedLaunchOptions settings)
    {
        return new(major >= 8 && UsesWrapper(settings),
            profile.Minecraft.Reliable && NeedsKeybind(profile.Game, major, settings),
            !settings.DisableLwjglAgent && files.Any(file => file.OriginalName == "org.lwjgl:lwjgl:3.4.1"));
    }

    private static byte[] LwjglPayload()
    {
        using var source = typeof(ModKeybindPatch).Assembly.GetManifestResourceStream(@"Launch\LwjglUnsafeAgent.jar")
            ?? throw new IOException("缺少 LWJGL Unsafe Agent。");
        var bytes = new byte[checked((int)source.Length)];
        source.ReadExactly(bytes);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != LwjglDigest)
            throw new InvalidDataException("LWJGL Unsafe Agent 校验失败。");
        return bytes;
    }

    internal void Prepare(string game, string natives, ICollection<string> args, Action<string, byte[]> publish)
    {
        string relative = Path.GetRelativePath(game, natives).Replace('\\', '/');
        if ((Keybind || Lwjgl || Wrapper) && (relative.Contains('=') || OperatingSystem.IsWindows() && !relative.All(char.IsAscii)))
            throw new IOException("启动补丁目录不适用于所选 Java。");
        if (Wrapper) publish(WrapperName, MmcRuntimeLaunchBuilder.JavaWrapperBytes());
        if (Lwjgl)
        {
            publish(LwjglName, LwjglPayload());
            args.Add("-javaagent:" + relative + "/" + LwjglName);
        }
        if (Keybind)
        {
            publish(ModKeybindPatch.FileName, ModKeybindPatch.SupportBytes().ToArray());
            args.Add(ModKeybindPatch.RelativeArgument(relative + "/" + ModKeybindPatch.FileName, game));
        }
    }
}
