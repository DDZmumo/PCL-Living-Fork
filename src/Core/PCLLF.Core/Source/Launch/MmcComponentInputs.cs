// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Security.Cryptography;
using PCLLF.MMCC.Core;

namespace PCLCS;

// Shared input admission extracted from the LF component editor. The host
// supplies the already selected Java only, never a package recommendation.
public sealed record MmcComponentLocalFile(string FileName, string AbsolutePath);
public sealed record MmcComponentFileFact(string FileName, string AbsolutePath, string Sha256, long SizeBytes);
public static class MmcComponentInputs {
    public static bool CanCommit(MmcInstanceDefinitionChangePreviewResult result) =>
        result.Status == MmcInstanceBackendStatus.Succeeded && result.Preview is not null &&
        !result.Diagnostics.Any(value => value.Severity == MmcDiagnosticSeverity.Error) &&
        !result.Preview.Diagnostics.Any(value => value.Severity == MmcDiagnosticSeverity.Error);

    public sealed record Frozen(MmcInstanceDefinitionChangeRequest Request, ImmutableArray<MmcComponentFileFact> Inputs,
        MmcComponentFileFact? JavaImage);
    public static Frozen Freeze(MmcInstanceInspection source, MmcSavedInstanceSources saved, MmcRuntimeEnvironment environment,
        MmcInstanceComponentEdit edit, ImmutableArray<MmcComponentLocalFile> localFiles, MmcComponentFileFact? patchFile,
        string? javaPath, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!source.IsConsistent || source.Paths == null || source.Definition == null || source.PrimarySha256 == null)
            throw new IOException("实例管理状态已变化，请重新打开版本页面。");
        if (edit is null || !saved.Package.Components.Any(value => value.Uid == edit.Uid))
            throw new IOException("只能修改原包已声明的组件；新增组件请使用整合包来源更新。");
        if (edit.Reset && (edit.Enabled is not null || edit.ExactVersion is not null || edit.PatchContentUtf8 is not null))
            throw new IOException("恢复作者设置不能同时指定其他修改。");
        var facts = ImmutableArray.CreateBuilder<MmcComponentFileFact>();
        if (patchFile is { } patch) {
            VerifyInputs([patch], token);
            if (edit.PatchContentUtf8 is null || Hash(new UTF8Encoding(false, true).GetBytes(edit.PatchContentUtf8)) != patch.Sha256)
                throw new IOException("所选补丁文件与本次编辑内容不一致，请重新选择文件或使用文本编辑。");
            facts.Add(patch);
        }
        var locals = localFiles.IsDefault ? [] : localFiles;
        if (locals.Length > 128 || locals.Any(value => value is null) || locals.Select(value => value.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != locals.Length)
            throw new IOException("本地运行库的数量或目标文件名无效。");
        var inputs = ImmutableArray.CreateBuilder<MmcInstanceLocalLibraryInput>();
        foreach (var local in locals) {
            if (string.IsNullOrWhiteSpace(local.FileName) || local.FileName.Contains('/') || local.FileName.Contains('\\')) throw new IOException("本地运行库必须指定单个目标文件名。");
            source.Paths.ResolveRelative(MmcPathRole.LocalLibraries, local.FileName);
            var fact = Observe(local.FileName, local.AbsolutePath, 4L * 1024 * 1024 * 1024, token);
            string live = Path.Combine(source.Paths.InstanceRoot, "libraries") + Path.DirectorySeparatorChar;
            if (fact.AbsolutePath.StartsWith(live, StringComparison.OrdinalIgnoreCase) && !source.Definition.ArtifactLocks.Any(value =>
                value.TargetRelativePath.Equals("libraries/" + Path.GetRelativePath(live, fact.AbsolutePath).Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) && value.AdoptedSha256 == fact.Sha256 && value.SizeBytes == fact.SizeBytes))
                throw new IOException("所选实例运行库不是已采用的原始字节，请选择实例目录以外的明确来源文件。");
            facts.Add(fact); inputs.Add(new(local.FileName, fact.AbsolutePath, fact.Sha256));
        }
        MmcComponentFileFact? javaImage = null;
        if (!string.IsNullOrWhiteSpace(javaPath)) (environment, javaImage) = ProbeJava(javaPath, token);
        return new(new(source.Paths.InstanceRoot, source.Definition.InstanceId, source.Definition.Generation, source.PrimarySha256,
            environment, [edit]) { LocalInputs = inputs.ToImmutable() }, facts.ToImmutable(), javaImage);
    }
    public static MmcComponentFileFact Observe(string name, string path, long maximum, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path)) throw new IOException("请明确选择本地文件的完整路径。");
        path = Path.GetFullPath(path); AssertFilePath(path);
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = input.Length; if (size > maximum) throw new IOException("所选文件超过允许的大小。");
        string sha = Convert.ToHexStringLower(SHA256.HashDataAsync(input, token).GetAwaiter().GetResult());
        token.ThrowIfCancellationRequested();
        if (input.Length != size) throw new IOException("所选文件在读取期间发生变化。");
        return new(name, path, sha, size);
    }
    public static void VerifyInputs(ImmutableArray<MmcComponentFileFact> inputs, CancellationToken token) {
        foreach (var fact in inputs) {
            var current = Observe(fact.FileName, fact.AbsolutePath, 4L * 1024 * 1024 * 1024, token);
            if (current != fact) throw new IOException("所选补丁、Java 或本地运行库在预览后发生变化：" + fact.FileName);
        }
    }
    public static (string Text, MmcComponentFileFact Fact) ReadPatchFile(string path, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path)) throw new IOException("请明确选择补丁文件的完整路径。");
        path = Path.GetFullPath(path); AssertFilePath(path);
        using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 16 * 1024 * 1024) throw new IOException("所选补丁超过允许的大小。");
        using MemoryStream content = new(); byte[] buffer = new byte[8192]; int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0) {
            token.ThrowIfCancellationRequested();
            if (content.Length + count > 16 * 1024 * 1024) throw new IOException("所选补丁超过允许的大小。");
            content.Write(buffer, 0, count);
        }
        byte[] bytes = content.ToArray();
        return (new UTF8Encoding(false, true).GetString(bytes), new(Path.GetFileName(path), path, Hash(bytes), bytes.LongLength));
    }
    private static void AssertFilePath(string path) {
        if (path.StartsWith("\\\\?\\", StringComparison.Ordinal) || path.StartsWith("\\\\.\\", StringComparison.Ordinal)) throw new IOException("所选文件不能使用设备命名空间路径。");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current)) {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0 || current != path && (attributes & FileAttributes.Directory) == 0)
                throw new IOException("所选文件的路径包含链接或无效的父目录。");
        }
    }
    public static ImmutableDictionary<string, string> PatchTexts(MmcInstanceInspection source, MmcSavedInstanceSources saved, CancellationToken token) {
        var result = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var component in saved.Resolved.Resolution.Profile!.Components) {
            token.ThrowIfCancellationRequested();
            var personal = source.Definition!.ComponentOverrides.FirstOrDefault(value => value.Uid == component.Uid)?.PatchReference;
            string? relative = personal?.Sha256 == component.Patch.ContentSha256 ? personal.ObjectRelativePath :
                source.Definition.SourceBundle.MetadataRecords.FirstOrDefault(value => value.Kind == MmcSourceRecordKind.Component && value.ContentSha256 == component.Patch.ContentSha256)?.ObjectRelativePath;
            if (relative is null) throw new IOException("当前组件缺少已固定的原始补丁：" + component.Uid);
            var read = ReadPatchFile(source.Paths!.ResolveRelative(MmcPathRole.Instance, relative), token);
            if (read.Fact.Sha256 != component.Patch.ContentSha256) throw new IOException("组件原始补丁发生变化：" + component.Uid);
            result.Add(component.Uid, read.Text);
        }
        return result.ToImmutable();
    }
    private static (MmcRuntimeEnvironment Environment, MmcComponentFileFact Image) ProbeJava(string path, CancellationToken token) {
        var image = Observe(MmcJavaRuntimeSelector.JavaFile, path, 64 * 1024 * 1024, token);
        try {
            var java = MmcJavaRuntimeSelector.ProbeComponentAsync(image.AbsolutePath, token).GetAwaiter().GetResult();
            VerifyInputs([image], token);
            if (!string.Equals(image.Sha256, java.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Java 检查期间程序已更改。");
            return (new(MmcJavaRuntimeSelector.HostPlatform, java.Architecture, java.Major, java.Bitness), image);
        } catch (MmcJavaRuntimeException error) {
            throw new IOException(error.Message, error);
        }
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
