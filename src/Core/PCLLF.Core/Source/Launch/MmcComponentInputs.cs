// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Diagnostics;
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
        if (!Path.GetFileName(path).Equals("java.exe", StringComparison.OrdinalIgnoreCase)) throw new IOException("请选择实际的 java.exe 文件。");
        var image = Observe("java.exe", path, 64 * 1024 * 1024, token);
        string architecture;
        using (var file = File.OpenRead(image.AbsolutePath)) using (var reader = new BinaryReader(file)) {
            if (file.Length < 64 || reader.ReadUInt16() != 0x5a4d) throw new IOException("所选 Java 不是有效的 Windows 程序。");
            file.Position = 0x3c; int offset = reader.ReadInt32();
            if (offset < 64 || offset > file.Length - 26) throw new IOException("所选 Java 的程序头损坏。");
            file.Position = offset; if (reader.ReadUInt32() != 0x4550) throw new IOException("所选 Java 的程序头无效。");
            architecture = reader.ReadUInt16() switch { 0x8664 => "x86_64", 0xaa64 => "arm64", _ => throw new IOException("请选择受支持的 64 位 Java。") };
        }
        string? output = null; var java = new Java(Path.GetDirectoryName(image.AbsolutePath)
            ?? throw new IOException("请选择实际的 java.exe 文件。"));
        bool usable = java.CheckAsync(token, async (file, cancellation) => output = await CleanJavaProbe(file, cancellation).ConfigureAwait(false)).GetAwaiter().GetResult();
        if (!usable || java.Version is null || output is null) throw new IOException("所选 Java 未通过实际运行检查。");
        string? Property(string name) => output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(value => value.Trim())
            .FirstOrDefault(value => value.StartsWith(name + " = ", StringComparison.Ordinal))?[(name.Length + 3)..].Trim();
        string? arch = Property("os.arch");
        if (Property("sun.arch.data.model") != "64" || (arch switch { "amd64" or "x86_64" => "x86_64", "aarch64" or "arm64" => "arm64", _ => arch }) != architecture)
            throw new IOException("Java 实际报告的架构或位数与其程序不一致。");
        VerifyInputs([image], token); return (new("windows", architecture, java.Version.Major, 64), image);
    }
    private static async Task<string> CleanJavaProbe(string file, CancellationToken token) {
        ProcessStartInfo start = new(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(file) };
        foreach (string argument in new[] { "-Dsun.stdout.encoding=UTF-8", "-Dsun.stderr.encoding=UTF-8", "-XshowSettings:properties", "-version" }) start.ArgumentList.Add(argument);
        foreach (string key in new[] { "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "_JAVA_OPTIONS", "CLASSPATH" }) start.Environment.Remove(key);
        using var process = Process.Start(start) ?? throw new IOException("Java 检查进程未能启动。");
        var stdout = ReadOutput(process.StandardOutput, token); var stderr = ReadOutput(process.StandardError, token);
        try {
            await Task.WhenAll(process.WaitForExitAsync(token), stdout, stderr).WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("Java 检查进程未成功退出。");
            return stdout.Result + "\n" + stderr.Result;
        } catch {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
            try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
            throw;
        }
    }
    private static async Task<string> ReadOutput(StreamReader reader, CancellationToken token) {
        StringBuilder result = new(); char[] buffer = new char[4096]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0) {
            if (result.Length + count > 1024 * 1024) throw new IOException("Java 检查输出超过允许的大小。");
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
