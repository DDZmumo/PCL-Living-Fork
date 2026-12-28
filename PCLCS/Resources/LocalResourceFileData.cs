using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public sealed class LocalResourceFileServices<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    public Func<JObject, TProject> ReadProject = null!;
    public Func<JObject, TVersion> ReadVersion = null!;
    public Func<bool> HideUpdates = null!, DisableInstanceUpdates = null!;
    public Func<string, string> ReadHashCache = null!;
    public Action<string, string> WriteHashCache = null!;
    public Func<string, byte[]> ReadBytes = null!;
    public Func<string, Stream>? OpenFingerprintStream;
    public Func<string, string> Sha1 = null!;
}

// Original LF LocalResourceFile.vb, LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983,
// identical PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8; LF LICENCE.
// Fixed CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModLocalComp.cs reviewed;
// LF's FileInfo/cache key, mutable metadata and event timing remain authoritative.
public class LocalResourceFileData<TProject, TVersion>
    where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData {
    private readonly LocalResourceFileServices<TProject, TVersion> services;
    public readonly FileInfo File;
    [Newtonsoft.Json.JsonIgnore] public string StorageKey => PathUtils.RemoveExtendedPrefix(File.FullName);
    [Newtonsoft.Json.JsonIgnore] public IReadOnlyCollection<string> DeclaredModIds = Array.Empty<string>();
    public LocalResourceFileData(FileInfo file, LocalResourceFileServices<TProject, TVersion> services) { File = file; this.services = services; }
    public bool IsEnabled {
        get {
            var extension = Path.GetExtension(File.Name.AsSpan());
            return extension.Equals(".jar", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".litemod", StringComparison.OrdinalIgnoreCase);
        }
    }
    public string EnabledName => File.Name.Replace(".disabled", "").Replace(".old", "");
    public string EnabledFullName => $"{File.DirectoryName}\\{EnabledName}";
    protected virtual void NotifyUpdated() { }
    private string? _Display, _Description;
    public string Display {
        get {
            if (_Display is null) _Display = ProjectVersion?.Display;
            if (_Display is null) _Display = PathUtils.GetFileNameWithoutExtension(EnabledName);
            return _Display;
        }
        set {
            if (_Display is null && value is not null && !value.Contains("modname") && value.Lower() != "name" && value.Length > 1 && Conversion.Val(value).ToString() != value)
                _Display = value;
        }
    }
    public string? Description {
        get => _Description;
        set {
            if (_Description is null && value is not null && value.Length > 2) {
                _Description = value.Trim('\n');
                if (_Description.Lower().LastIndexOfAny("qwertyuiopasdfghjklzxcvbnm0123456789".ToCharArray()) == _Description.Length - 1) _Description += ".";
            }
        }
    }
    public string? _Version;
    public string? Version {
        get { if (_Version is null) _Version = ProjectVersion?.Version; return _Version; }
        set {
            if (_Version is not null && _Version.RegexCheck("[0-9.\\-]+")) return;
            if (value is not null && value.ContainsIgnoreCase("version")) value = "version";
            _Version = value;
        }
    }
    private TProject? _Project;
    public TProject? Project { get => _Project; set { _Project = value; NotifyUpdated(); } }
    public TVersion? ProjectVersion;
    private TVersion? _UpdateFile;
    public TVersion? UpdateFile { get => _UpdateFile; set { _UpdateFile = value; NotifyUpdated(); } }
    public List<string> ChangelogUrls = new();
    public bool OnlineDataLoaded;
    public JObject ToJson() {
        JObject json = new();
        if (Project is not null) json.Add("Project", Project.ToJson());
        json.Add("ChangelogUrls", new JArray(ChangelogUrls));
        json.Add("OnlineDataLoaded", OnlineDataLoaded);
        if (ProjectVersion is not null) json.Add("Version", ProjectVersion.ToCacheJson());
        if (UpdateFile is not null) json.Add("UpdateFile", UpdateFile.ToCacheJson());
        return json;
    }
    public void FromJson(JObject json) {
        OnlineDataLoaded = (bool)json["OnlineDataLoaded"]!;
        if (json.ContainsKey("Project")) Project = services.ReadProject((JObject)json["Project"]!);
        if (json.ContainsKey("ChangelogUrls")) ChangelogUrls = json["ChangelogUrls"]!.ToObject<List<string>>()!;
        if (json.ContainsKey("Version")) ProjectVersion = services.ReadVersion((JObject)json["Version"]!);
        if (json.ContainsKey("UpdateFile")) UpdateFile = services.ReadVersion((JObject)json["UpdateFile"]!);
    }
    public bool UpdateLocked => ResourceUpdateLocks.IsLocked(StorageKey);
    public bool HasUpdate => UpdateFile is not null && !UpdateLocked && !services.HideUpdates() && !services.DisableInstanceUpdates();
    private uint? _CurseForgeHash;
    public uint CurseForgeHash => GetCurseForgeHash(null);
    public uint GetCurseForgeHash(Func<bool>? canceled) {
        if (canceled?.Invoke() == true) throw new OperationCanceledException();
        if (_CurseForgeHash is uint known) return known;
        string cacheKey = $"{EnabledFullName}-{File.LastWriteTime.ToLongTimeString()}-{File.Length}-C".GetStableHashCode().ToString();
        if (uint.TryParse(services.ReadHashCache(cacheKey), out uint cached)) {
            _CurseForgeHash = cached;
            return cached;
        }
        uint hash = ReadFingerprint(canceled);
        if (canceled?.Invoke() == true) throw new OperationCanceledException();
        _CurseForgeHash = hash;
        services.WriteHashCache(cacheKey, hash.ToString());
        return hash;
    }
    private uint ReadFingerprint(Func<bool>? canceled) {
        // MurmurHash2 needs the filtered length before its first word. Rewind the
        // same handle when possible, keeping only the unfinished word across reads.
        Stream Open() => services.OpenFingerprintStream?.Invoke(File.FullName) ??
            new MemoryStream(services.ReadBytes(File.FullName), writable: false);
        using Stream source = Open();
        long start = source.CanSeek ? source.Position : 0;
        long? expected = source.CanSeek ? source.Length - start : null;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try {
            long length = 0, filtered = 0;
            int Read(Stream input) {
                if (canceled?.Invoke() == true) throw new OperationCanceledException();
                return input.Read(buffer, 0, buffer.Length);
            }
            int count;
            while ((count = Read(source)) > 0) {
                length += count;
                for (int i = 0; i < count; i++)
                    if (buffer[i] is not (9 or 10 or 13 or 32)) filtered++;
            }
            if (expected.HasValue && length != expected.Value) throw new IOException("读取资源时文件长度发生变化。");
            uint hash = 1U ^ checked((uint)filtered), word = 0;
            int shift = 0;
            if (source.CanSeek) source.Position = start;
            using Stream? reopened = source.CanSeek ? null : Open();
            Stream input = reopened ?? source;
            while ((count = Read(input)) > 0) {
                length -= count;
                for (int i = 0; i < count; i++) {
                    byte value = buffer[i];
                    if (value is 9 or 10 or 13 or 32) continue;
                    filtered--;
                    word |= (uint)value << shift;
                    shift += 8;
                    if (shift != 32) continue;
                    hash = Mix(hash, word);
                    word = 0;
                    shift = 0;
                }
            }
            if (length != 0 || filtered != 0) throw new IOException("计算指纹时资源已变化。");
            if (shift != 0) hash = unchecked((hash ^ word) * 0x5BD1E995U);
            return Finish(hash);
        } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }
    private static uint Mix(uint hash, uint word) {
        unchecked {
            word *= 0x5BD1E995U; word ^= word >> 24; word *= 0x5BD1E995U;
            return (hash * 0x5BD1E995U) ^ word;
        }
    }
    private static uint Finish(uint hash) {
        unchecked { hash ^= hash >> 13; hash *= 0x5BD1E995U; return hash ^ (hash >> 15); }
    }
    // Exact original MurmurHash2 after whitespace removal.
    public static uint Fingerprint(IList<byte> data) {
        int length = data.Count;
        uint h = 1U ^ (uint)length;
        int i = 0;
        unchecked {
            for (; i <= length - 4; i += 4) {
                uint k = data[i] | (uint)data[i + 1] << 8 | (uint)data[i + 2] << 16 | (uint)data[i + 3] << 24;
                h = Mix(h, k);
            }
            switch (length - i) {
                case 3: h ^= data[i] | (uint)data[i + 1] << 8; h ^= (uint)data[i + 2] << 16; h *= 0x5BD1E995U; break;
                case 2: h ^= data[i] | (uint)data[i + 1] << 8; h *= 0x5BD1E995U; break;
                case 1: h ^= data[i]; h *= 0x5BD1E995U; break;
            }
            return Finish(h);
        }
    }
    private string? _ModrinthHash;
    public string ModrinthHash {
        get {
            if (_ModrinthHash is null) {
                string cacheKey = $"{EnabledFullName}-{File.LastWriteTime.ToLongTimeString()}-{File.Length}-M".GetStableHashCode().ToString();
                string cached = services.ReadHashCache(cacheKey);
                if (cached != "") { _ModrinthHash = cached; return _ModrinthHash; }
                _ModrinthHash = services.Sha1(File.FullName);
                services.WriteHashCache(cacheKey, _ModrinthHash);
            }
            return _ModrinthHash;
        }
    }
    public override string ToString() => File.FullName;
    public override bool Equals(object? obj) => obj is LocalResourceFileData<TProject, TVersion> target && PathUtils.IsSame(File.FullName, target.File.FullName);
    // LF never supplied a path hash; preserve reference hashing, despite path-based Equals.
    public override int GetHashCode() => base.GetHashCode();
}
