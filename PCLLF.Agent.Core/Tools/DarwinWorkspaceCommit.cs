// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

internal static partial class DarwinWorkspace
{
    internal enum CommitState { Committed, Missing, Changed, Busy }
    internal sealed class RecoveryException(string path) : IOException(
        "The destination changed during publication. A displaced file was retained for review at " + path);

    [DllImport(LibSystem, EntryPoint = "fcopyfile", SetLastError = true)]
    private static extern int CopyAttributes(SafeFileHandle source, SafeFileHandle target, nint state, uint flags);
    [DllImport(LibSystem, EntryPoint = "fchmod", SetLastError = true)]
    private static extern int SetMode(SafeFileHandle fd, ushort mode);
    [DllImport(LibSystem, EntryPoint = "fchown", SetLastError = true)]
    private static extern int SetOwner(SafeFileHandle fd, uint owner, uint group);

    // One target per operation, retained while the user evaluates the preview.
    // No filesystem changes are made until the approval and restore-point
    // checks have completed. For a new nested folder pin its nearest ancestor.
    internal sealed class Target : IDisposable
    {
        private readonly AgentWorkspaceGuard _guard;
        private readonly string _path, _rootPath, _name;
        private readonly SafeFileHandle _root;
        private readonly Stack<string> _missing = new();
        private readonly Stack<(SafeFileHandle Parent, string Name, Stat Identity)> _created = new();
        private SafeFileHandle _directory;
        private string _parent;
        private Stat _snapshot;
        private string? _digest;
        private bool _published;

        internal Target(AgentWorkspaceGuard guard, WorkspacePathResolution resolved)
        {
            _guard = guard;
            _path = resolved.ResolvedPhysicalPath;
            _rootPath = resolved.MatchedRoot?.Path ?? throw Changed();
            _name = Path.GetFileName(_path);
            if (_path == _rootPath || _name.Length == 0) throw Changed();
            _parent = Path.GetDirectoryName(_path) ?? throw Changed();
            _root = DirectoryHandle(_rootPath);
            try
            {
                while (true)
                {
                    try { _directory = DirectoryHandle(_parent); break; }
                    catch (FileNotFoundException) when (_parent != _rootPath)
                    {
                        _missing.Push(Path.GetFileName(_parent));
                        _parent = Path.GetDirectoryName(_parent) ?? throw Changed();
                    }
                }
            }
            catch { _root.Dispose(); throw; }
        }

        internal void Verify()
        {
            VerifyDirectory(_root, _rootPath);
            VerifyDirectory(_directory, _parent);
            var current = _guard.Resolve(_path);
            if (!current.IsInsideWorkspace || current.IsProtectedSelfBinary ||
                current.ResolvedPhysicalPath != _path || current.MatchedRoot?.Path != _rootPath ||
                (_missing.TryPeek(out var first) && InspectAt(_directory, first, out _)))
                throw Changed();
        }

        internal Action<string> Observe(SafeFileHandle handle)
        {
            Verify();
            var before = Inspect(handle);
            if (!before.IsFile || !AtPath(handle, _path)) throw Changed();
            return digest =>
            {
                Verify();
                if (!before.Unchanged(Inspect(handle)) || !NamedFile(_directory, _name, handle, out _) ||
                    (_digest == digest && !_snapshot.Same(before))) throw Changed();
                _snapshot = before;
                _digest = digest;
            };
        }

        private void CreateParents(CancellationToken token)
        {
            while (_missing.TryPeek(out var name))
            {
                Verify();
                token.ThrowIfCancellationRequested();
                if (MkdirAt(_directory, name, OwnerDirectory) != 0) throw Changed();
                var child = OpenPrivateDirectory(_directory, name);
                _created.Push((_directory, name, Inspect(child)));
                _directory = child;
                _parent = Path.Combine(_parent, _missing.Pop());
            }
        }

        internal async Task<CommitState> CommitAsync(string? expected, string? content, Encoding encoding,
            Action<string>? before, Action<string>? after, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (expected == null) CreateParents(token);
            Verify();
            using var staging = new Stage(_directory, _parent);
            string? written = content == null ? null :
                await staging.WriteAsync(content, encoding, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            before?.Invoke(_path);
            token.ThrowIfCancellationRequested();
            Verify();
            staging.Verify();

            SafeFileHandle? original = null;
            try
            {
                if (expected != null)
                {
                    if (!InspectAt(_directory, _name, out var entry)) return CommitState.Missing;
                    if (!entry.IsFile) throw Changed();
                    if (!_snapshot.Unchanged(entry)) return CommitState.Changed;
                    try
                    {
                        original = Handle(OpenAt(_directory, _name, NoFollow | NonBlocking | CloseOnExec | ExclusiveLock));
                    }
                    catch (BusyException) { return CommitState.Busy; }
                    catch (FileNotFoundException) { return CommitState.Missing; }
                    if (!entry.Unchanged(Inspect(original)) || !AtPath(original, _path)) return CommitState.Changed;
                    if (await DigestAsync(original, token).ConfigureAwait(false) != expected) return CommitState.Changed;
                    if (written != null) staging.PreserveAttributes(original);
                }
                Stat payload = written == null ? default : await staging.VerifyPayloadAsync(written, token).ConfigureAwait(false);
                Verify();
                staging.Verify();
                token.ThrowIfCancellationRequested();
                if (original != null && (!InspectAt(_directory, _name, out var current) || !_snapshot.Unchanged(current)))
                    return CommitState.Changed;
                if (written != null && (!InspectAt(staging.Folder, Stage.Slot, out var pending) || !payload.Unchanged(pending)))
                    throw Changed();

                // EXCL creates without clobbering. SWAP keeps both sides of a
                // replacement. A delete first isolates the entry in the same
                // private directory. No operation unlinks the public filename.
                int result = written == null
                    ? RenameAt(_directory, _name, staging.Folder, Stage.Slot, Exclusive)
                    : RenameAt(staging.Folder, Stage.Slot, _directory, _name, original == null ? Exclusive : Swap);
                if (result != 0)
                {
                    return Marshal.GetLastPInvokeError() switch
                    {
                        AlreadyExists => CommitState.Changed,
                        NotFound => CommitState.Missing,
                        _ => throw Changed()
                    };
                }

                try
                {
                    after?.Invoke(_path);
                    Verify();
                    staging.Verify();
                    Stat displaced = default, published = default;
                    if (original != null)
                    {
                        if (!NamedFile(staging.Folder, Stage.Slot, original, out displaced) ||
                            await DigestAsync(original, token).ConfigureAwait(false) != expected ||
                            !displaced.Unchanged(Inspect(original))) throw Changed();
                    }
                    if (written != null)
                    {
                        if (!NamedFile(_directory, _name, staging.Payload!, out published) ||
                            await DigestAsync(staging.Payload!, token).ConfigureAwait(false) != written)
                            throw Changed();
                    }
                    Verify();
                    staging.Verify();
                    token.ThrowIfCancellationRequested();
                    // The other file may have changed while its counterpart
                    // was hashed. Check the exact versions we just inspected.
                    if (written == null ? InspectAt(_directory, _name, out _) :
                        !InspectAt(_directory, _name, out var final) || !published.Unchanged(final)) throw Changed();
                    if (original != null && (!InspectAt(staging.Folder, Stage.Slot, out var saved) || !displaced.Unchanged(saved) ||
                        UnlinkAt(staging.Folder, Stage.Slot, 0) != 0)) throw Changed();
                    _published = true;
                    return CommitState.Committed;
                }
                finally
                {
                    // Do not honor cancellation by forgetting an isolated file.
                    // Restore only when the public slot is still empty or owns
                    // our exact publication. Preserve any further external save.
                    if (!_published)
                        await RollbackAsync(staging, original, written).ConfigureAwait(false);
                }
            }
            finally { original?.Dispose(); }
        }

        private async Task RollbackAsync(Stage stage, SafeFileHandle? original, string? written)
        {
            try
            {
                if (original != null && !NamedFile(stage.Folder, Stage.Slot, original, out _)) throw Changed();
                if (written == null)
                {
                    if (RenameAt(stage.Folder, Stage.Slot, _directory, _name, Exclusive) != 0) throw Changed();
                }
                else
                {
                    if (!NamedFile(_directory, _name, stage.Payload!, out var published) ||
                        await DigestAsync(stage.Payload!, CancellationToken.None).ConfigureAwait(false) != written ||
                        !InspectAt(_directory, _name, out var entry) || !published.Unchanged(entry) ||
                        RenameAt(_directory, _name, stage.Folder, Stage.Slot, original == null ? Exclusive : Swap) != 0 ||
                        !NamedFile(stage.Folder, Stage.Slot, stage.Payload!, out _)) throw Changed();
                }
            }
            catch (IOException) when (original != null) { throw new RecoveryException(stage.RecoveryPath); }
        }

        public void Dispose()
        {
            _directory.Dispose();
            while (_created.TryPop(out var item))
            {
                try
                {
                    // On cancellation remove only empty folders made by this
                    // attempt. Never touch a replacement or its contents.
                    if (!_published && InspectAt(item.Parent, item.Name, out var current) &&
                        item.Identity.Same(current)) UnlinkAt(item.Parent, item.Name, AtRemoveDir);
                }
                catch (IOException) { /* Leave unverified entries alone. */ }
                finally { item.Parent.Dispose(); }
            }
            _root.Dispose();
        }
    }

    private static SafeFileHandle OpenPrivateDirectory(SafeFileHandle parent, string name)
    {
        var fd = Handle(OpenAt(parent, name, NoFollow | DirectoryOnly | CloseOnExec));
        try
        {
            Stat value = Inspect(fd);
            if (!value.IsDirectory || value.Owner != EffectiveUser() || (value.Mode & 0x1ff) != OwnerDirectory ||
                !InspectAt(parent, name, out var current) || !value.Same(current)) throw Changed();
            return fd;
        }
        catch { fd.Dispose(); throw; }
    }

    private static bool NamedFile(SafeFileHandle dir, string name, SafeFileHandle fd, out Stat item) =>
        InspectAt(dir, name, out item) && item.IsFile && item.Unchanged(Inspect(fd));

    private static async Task<string> DigestAsync(SafeFileHandle fd, CancellationToken token)
    {
        var before = Inspect(fd);
        if (!before.IsFile) throw Changed();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long position = 0;
        while (position < before.Size)
        {
            int count = await RandomAccess.ReadAsync(fd, buffer, position, token).ConfigureAwait(false);
            if (count == 0) throw Changed();
            hash.AppendData(buffer, 0, count);
            position += count;
        }
        if (position != before.Size || !before.Unchanged(Inspect(fd))) throw Changed();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed class Stage : IDisposable
    {
        private readonly SafeFileHandle _parent;
        private readonly string _name = ".pcllf-agent-" + Guid.NewGuid().ToString("N");
        private readonly string _path;
        internal const string Slot = "entry";
        internal SafeFileHandle Folder { get; }
        internal SafeFileHandle? Payload { get; private set; }
        internal string RecoveryPath => Path.Combine(FinalPath(Folder) ?? _path, Slot);

        internal Stage(SafeFileHandle parent, string path)
        {
            _parent = parent;
            _path = Path.Combine(path, _name);
            if (MkdirAt(parent, _name, OwnerDirectory) != 0) throw Changed();
            Folder = OpenPrivateDirectory(parent, _name);
        }

        internal void Verify()
        {
            Stat folder = Inspect(Folder);
            if (!AtPath(Folder, _path) || !InspectAt(_parent, _name, out var current) || !folder.Same(current) ||
                folder.Owner != EffectiveUser() || (folder.Mode & 0x1ff) != OwnerDirectory) throw Changed();
        }

        internal async Task<string> WriteAsync(string content, Encoding encoding, CancellationToken token)
        {
            Verify();
            const int flags = CreateExclusive | NoFollow | NonBlocking | CloseOnExec | ExclusiveLock;
            Payload = Handle(Intel ? CreateAtIntel(Folder, Slot, flags, OwnerFile) :
                CreateAtArm(Folder, Slot, flags, 0, 0, 0, 0, 0, OwnerFile));
            var identity = Inspect(Payload);
            if (!identity.IsFile || identity.Owner != EffectiveUser() || (identity.Mode & 0x1ff) != OwnerFile)
                throw Changed();
            byte[] preamble = encoding.GetPreamble();
            byte[] bytes = encoding.GetBytes(content);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (preamble.Length > 0)
            {
                await RandomAccess.WriteAsync(Payload, preamble, 0, token).ConfigureAwait(false);
                hash.AppendData(preamble);
            }
            await RandomAccess.WriteAsync(Payload, bytes, preamble.Length, token).ConfigureAwait(false);
            hash.AppendData(bytes);
            RandomAccess.FlushToDisk(Payload);
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        internal void PreserveAttributes(SafeFileHandle source)
        {
            Stat prior = Inspect(source);
            // Do not turn an executable into a newly generated executable, or
            // strip ACLs/quarantine from a file merely because its text changed.
            const uint copyAclAndExtendedAttributes = 1 | 4;
            if (!NamedFile(Folder, Slot, Payload!, out var temporary) ||
                prior.Owner != EffectiveUser() || (prior.Mode & 0x49) != 0 || (prior.Mode & 0x80) == 0 ||
                (temporary.Group != prior.Group && SetOwner(Payload!, uint.MaxValue, prior.Group) != 0) ||
                CopyAttributes(source, Payload!, 0, copyAclAndExtendedAttributes) != 0 ||
                SetMode(Payload!, (ushort)(prior.Mode & 0x1ff)) != 0) throw Changed();
        }

        internal async Task<Stat> VerifyPayloadAsync(string digest, CancellationToken token)
        {
            if (!NamedFile(Folder, Slot, Payload!, out var item) ||
                await DigestAsync(Payload!, token).ConfigureAwait(false) != digest) throw Changed();
            return item;
        }

        public void Dispose()
        {
            try
            {
                // Never recursively delete a staging folder or unlink a
                // foreign file that a concurrent writer left under our name.
                if (Payload != null && NamedFile(Folder, Slot, Payload, out _)) UnlinkAt(Folder, Slot, 0);
                if (InspectAt(_parent, _name, out var entry) && entry.Same(Inspect(Folder)))
                    UnlinkAt(_parent, _name, AtRemoveDir);
            }
            finally
            {
                Payload?.Dispose();
                Folder.Dispose();
            }
        }
    }
}
