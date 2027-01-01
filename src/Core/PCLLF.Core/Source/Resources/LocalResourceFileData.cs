using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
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
    public Action<IReadOnlyDictionary<string, string>, CancellationToken>? WriteHashCacheBatch;
    public Func<string, byte[]> ReadBytes = null!;
    public Func<string, Stream>? OpenFingerprintStream;
    public Func<string, string> Sha1 = null!;
}

// Original LF LocalResourceFile.vb, LF f4aa0fae62c3ee8af24c81e61844c8fdd13c8983,
// identical PCL 5ef81e490ae46b1100d61e33d0183094c7a80ca8; LF LICENCE.
// Fixed CE 1a7653127d578efdb2a9388999a3fdc67d9e49d5 ModLocalComp.cs reviewed;
// LF's FileInfo, mutable metadata and event timing remain authoritative.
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
    public string EnabledName => ModFileNames.EnabledPath(File.Name);
    public string EnabledFullName => ModFileNames.EnabledPath(File.FullName);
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
    public bool HasUpdate => UpdateFile is not null && !UpdateLocked && CanOfferUpdates();
    public (bool Locked, bool HasUpdate) ReadUpdateStatus() {
        bool locked = UpdateLocked;
        return (locked, !locked && UpdateFile is not null && CanOfferUpdates());
    }
    private bool CanOfferUpdates() => !services.HideUpdates() && !services.DisableInstanceUpdates();
    // Update preferences follow enable/disable renames. Fingerprints identify the
    // actual file instead, including the case where both variants coexist.
    private readonly object hashGate = new();
    private LocalResourceFileIdentity? hashIdentity;
    private uint? _CurseForgeHash;
    private string? _ModrinthHash;
    private string? lookupHash;

    private static bool ValidSha1(string? hash) {
        if (hash is not { Length: 40 }) return false;
        foreach (char digit in hash) if (!char.IsAsciiHexDigit(digit)) return false;
        return true;
    }

    // An update belongs to the bytes used for online discovery, even if the file
    // on disk has since been replaced. Never recompute this value on the UI thread.
    public string UpdateSourceSha1(TVersion update) {
        string? hash = lookupHash ?? ProjectVersion?.Hash;
        if (hash is null || !ValidSha1(hash) || !ReferenceEquals(update, UpdateFile))
            throw new IOException(LauncherText.Format("更新信息已变化，请重新检查更新：{0}", File.Name));
        return hash;
    }

    // A controlled enable/disable rename preserves display and lookup provenance,
    // but the destination must establish its own file identity and hash caches.
    public void CopyMetadataFrom(LocalResourceFileData<TProject, TVersion> source) {
        lookupHash = source.lookupHash;
        _Project = source._Project;
        ProjectVersion = source.ProjectVersion;
        _UpdateFile = source._UpdateFile;
        OnlineDataLoaded = source.OnlineDataLoaded;
        ChangelogUrls = [.. source.ChangelogUrls];
        DeclaredModIds = source.DeclaredModIds;
        _Display = source._Display;
        _Description = source._Description;
        _Version = source._Version;
    }

    // Both platform workers share a mutable FileInfo. Serialize its metadata refresh
    // and the corresponding memory cache, never the content reads or INI operations.
    private LocalResourceFileIdentity RefreshIdentity() {
        var current = LocalResourceFileIdentity.Read(File);
        if (!current.CanCache || hashIdentity is { } previous && previous != current) {
            _CurseForgeHash = null;
            _ModrinthHash = null;
        }
        hashIdentity = current;
        return current;
    }
    private void VerifyIdentity(LocalResourceFileIdentity expected) {
        if (RefreshIdentity() != expected) throw new IOException(LauncherText.Get("计算指纹时资源已变化。"));
    }
    internal string BeginOnlineLookup(LocalResourceHashBatch? batch = null) {
        string hash = ReadModrinthHash(batch);
        if (lookupHash is not null && lookupHash != hash) ClearOnlineMetadata();
        lookupHash = hash;
        return hash;
    }
    internal void ClearOnlineMetadata(string? currentHash = null) {
        lookupHash = currentHash;
        OnlineDataLoaded = false;
        if (_Display == ProjectVersion?.Display) _Display = null;
        if (_Version == ProjectVersion?.Version) _Version = null;
        ProjectVersion = null;
        ChangelogUrls = new();
        _UpdateFile = null;
        _Project = null;
        NotifyUpdated();
    }
    // A network response belongs to the original lookup. A changed file is for
    // the next scan, not a reason to rehash it and re-key an old response.
    internal void VerifyModrinthHash(string expected) {
        bool rehash;
        string? actual;
        lock (hashGate) {
            rehash = !RefreshIdentity().CanCache;
            actual = _ModrinthHash;
        }
        if (rehash) actual = ModrinthHash;
        if (actual != expected) throw new IOException(LauncherText.Get("查询资源信息时文件已变化。"));
    }
    private void SaveHash(LocalResourceHashBatch? batch, string key, string value) {
        if (batch is not null && services.WriteHashCacheBatch is { } write) batch.Add(write, key, value);
        else services.WriteHashCache(key, value);
    }
    public uint CurseForgeHash => GetCurseForgeHash(null);
    public uint GetCurseForgeHash(Func<bool>? canceled) => ReadCurseForgeHash(canceled, null);
    internal uint ReadCurseForgeHash(Func<bool>? canceled, LocalResourceHashBatch? batch) {
        if (canceled?.Invoke() == true) throw new OperationCanceledException();
        LocalResourceFileIdentity identity;
        lock (hashGate) {
            identity = RefreshIdentity();
            if (_CurseForgeHash is uint known) return known;
        }
        string? cacheKey = identity.CanCache ? identity.CacheKey('C') : null;
        bool hit = uint.TryParse(cacheKey is null ? null : services.ReadHashCache(cacheKey),
            NumberStyles.None, CultureInfo.InvariantCulture, out uint hash);
        if (!hit) hash = ReadFingerprint(identity.Path, canceled);
        if (canceled?.Invoke() == true) throw new OperationCanceledException();
        lock (hashGate) {
            VerifyIdentity(identity);
            if (identity.CanCache) _CurseForgeHash = hash;
        }
        if (!hit && cacheKey is not null) SaveHash(batch, cacheKey, hash.ToString(CultureInfo.InvariantCulture));
        return hash;
    }
    private uint ReadFingerprint(string path, Func<bool>? canceled) {
        // MurmurHash2 needs the filtered length before its first word. Rewind the
        // same handle when possible, keeping only the unfinished word across reads.
        Stream Open() => services.OpenFingerprintStream?.Invoke(path) ??
            new MemoryStream(services.ReadBytes(path), writable: false);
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
            if (expected.HasValue && length != expected.Value) throw new IOException(LauncherText.Get("读取资源时文件长度发生变化。"));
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
            if (length != 0 || filtered != 0) throw new IOException(LauncherText.Get("计算指纹时资源已变化。"));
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
    public string ModrinthHash => ReadModrinthHash(null);
    private string ReadModrinthHash(LocalResourceHashBatch? batch) {
        LocalResourceFileIdentity identity;
        lock (hashGate) {
            identity = RefreshIdentity();
            if (_ModrinthHash is { } known) return known;
        }
        string? cacheKey = identity.CanCache ? identity.CacheKey('M') : null;
        string hash = cacheKey is null ? "" : services.ReadHashCache(cacheKey);
        bool hit = ValidSha1(hash);
        if (!hit) hash = services.Sha1(identity.Path);
        lock (hashGate) {
            VerifyIdentity(identity);
            if (identity.CanCache) _ModrinthHash = hash;
        }
        if (!hit && cacheKey is not null) SaveHash(batch, cacheKey, hash);
        return hash;
    }
    public override string ToString() => File.FullName;
    public override bool Equals(object? obj) => obj is LocalResourceFileData<TProject, TVersion> target && PathUtils.IsSame(File.FullName, target.File.FullName);
    // LF never supplied a path hash; preserve reference hashing, despite path-based Equals.
    public override int GetHashCode() => base.GetHashCode();
}
