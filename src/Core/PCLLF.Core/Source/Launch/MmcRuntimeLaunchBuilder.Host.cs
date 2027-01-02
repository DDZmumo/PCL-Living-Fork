using System.Collections.Immutable;
using System.Security.Cryptography;
using PCLLF.MMCC.Core;

namespace PCLCS;

// Extracted from src/WPF/Modern/Main/Modules/Minecraft/MmcLaunch.cs.
// Original LF host integration; governed by the repository LICENCE.
public static partial class MmcRuntimeLaunchBuilder {
    private const string WrapperSha256 = "88eb3ee58854e916437831697ef6a2fd493da9bc4ffb018f620cd88f090952aa";

    public static ImmutableArray<MmcInstanceLaunchSupportInput> SupportInputs(MmcRuntimeWrapperMode mode) {
        if (mode == MmcRuntimeWrapperMode.DirectMain) return [];
        if (mode != MmcRuntimeWrapperMode.JavaWrapper) throw new ArgumentOutOfRangeException(nameof(mode));
        byte[] bridge = MmcRuntimeBridgeTransport.CreateJarBytes();
        return [new("JavaWrapper.jar", JavaWrapperBytes(), WrapperSha256),
            new("MmcExactBridge.jar", bridge, Convert.ToHexStringLower(SHA256.HashData(bridge)))];
    }

    public static byte[] JavaWrapperBytes() {
        using var input = typeof(MmcRuntimeLaunchBuilder).Assembly.GetManifestResourceStream("Launch\\JavaWrapper.jar")
            ?? throw new IOException("MMC JavaWrapper 资源缺失。");
        if (input.Length > 4 * 1024 * 1024) throw new IOException("MMC JavaWrapper 资源超过预算。");
        using MemoryStream output = new(); input.CopyTo(output); byte[] bytes = output.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != WrapperSha256) throw new IOException("MMC JavaWrapper 资源摘要不符。");
        return bytes;
    }

    public static MmcRuntimeLaunchRequest CreateRequest(MmcPreparedInstanceLaunch prepared, MmcRuntimeJavaSnapshot java,
        MmcRuntimeSettingsSnapshot settings, MmcRuntimeAccountSnapshot account, IReadOnlyList<MmcInstanceLaunchSupport> support,
        MmcMutableRuntimeAuthority runtimeAuthority, MmcRuntimeAuthenticationSnapshot? authentication = null) {
        MmcRuntimeSupportArtifact? Support(string name) {
            var value = support.SingleOrDefault(value => value.FileName == name);
            return value is null ? null : new(value.ActualPath, value.Sha256, value.SizeBytes);
        }
        return new(prepared.Definition, prepared.BoundPlan, prepared.Paths,
            prepared.Targets.Select(value => new MmcRuntimeArtifactTarget(value.ArtifactKey, value.TargetRelativePath, value.ActualPath)).ToImmutableArray(),
            java, settings, account,
            new(prepared.Directories.ViewKey, prepared.Directories.NativeDirectory, prepared.Directories.AssetsRoot, prepared.Directories.GameAssetsRoot),
            Support("JavaWrapper.jar"), Support("MmcExactBridge.jar")) {
            RuntimeAuthority = runtimeAuthority, Authentication = authentication
        };
    }

    public static MmcLaunchAuthorityResult CheckAuthority(MmcRuntimeLaunchPlan runtime, MmcResolvedProfile profile,
        MmcClasspathInspection classes) {
        var request = runtime.Request;
        string wrapperHash = request.Wrapper?.Sha256 ?? Convert.ToHexStringLower(SHA256.HashData("PCLLF:direct-main:v1"u8));
        var authority = MmcLaunchAuthorityEvaluator.Evaluate(request.Definition, request.BoundPlan, profile,
            new(request.Java.IdentitySha256, wrapperHash, runtime.NonSensitiveArgumentFingerprint) {
                AdditionalJvmArguments = runtime.NonSensitiveAdditionalJvmArguments,
                AdditionalRequiredClasses = runtime.RequiredClassNames
            }, classes.CoreObservations);
        if (authority.Diagnostics.Any(value => value.Severity == MmcDiagnosticSeverity.Error))
            throw new IOException("MMC 启动链校验失败：" + string.Join("；", authority.Diagnostics.Select(value => value.Message)));
        return authority;
    }
}
