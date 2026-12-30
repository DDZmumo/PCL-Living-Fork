// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
namespace PCLCS.Applications;

public sealed partial class SkinLibraryService {
    /// <summary>Pin the current identity before opening a file or cape picker. The login callback
    /// returns the generation of its own successful refresh, never that of the latest account.</summary>
    public MicrosoftEdit BeginMicrosoftEdit(SkinLibraryAccounts source, Func<long, CancellationToken, Task<long>> renewLogin) {
        lock (accounts.SyncRoot) {
            if (accounts.IsBusy || source.ReadActive() is not { Provider: AccountProvider.Microsoft } target ||
                !MatchesMicrosoft(source, target, source.ReadMicrosoft()))
                throw new InvalidOperationException("请等 Microsoft 账号登录完成后再更改外观。");
            if (target.LoginGeneration is long observed && observed != accounts.Generation) throw new OperationCanceledException();
            return new MicrosoftEdit(this, source, target, accounts.Generation, renewLogin);
        }
    }

    public sealed class MicrosoftEdit {
        private readonly SkinLibraryService owner;
        private readonly SkinLibraryAccounts source;
        private readonly SkinLibraryTarget target;
        private readonly Func<long, CancellationToken, Task<long>> renewLogin;
        private long generation;

        internal MicrosoftEdit(SkinLibraryService owner, SkinLibraryAccounts source, SkinLibraryTarget target,
            long generation, Func<long, CancellationToken, Task<long>> renewLogin) {
            this.owner = owner;
            this.source = source;
            this.target = target;
            this.generation = generation;
            this.renewLogin = renewLogin;
        }

        public bool IsCurrent => generation == owner.accounts.Generation;

        public IReadOnlyList<MicrosoftCape>? ReadCachedCapes() {
            lock (owner.accounts.SyncRoot) {
                var fields = source.ReadMicrosoft();
                if (!IsCurrent || !MatchesMicrosoft(source, target, fields)) throw new OperationCanceledException();
                var profile = ReadProfile(Cache(fields, "ProfileJson"), target.ProfileId);
                return profile?["capes"] is JArray ? Capes(profile) : null;
            }
        }

        public Task<IReadOnlyList<MicrosoftCape>> RefreshAsync(CancellationToken cancellation = default) =>
            RunAsync(Operation.Refresh, null, null, cancellation);

        public Task<IReadOnlyList<MicrosoftCape>> SetCapeAsync(string? id, CancellationToken cancellation = default) =>
            RunAsync(Operation.SetCape, id, null, cancellation);

        // Direct upload from a file picker must not add an unrequested entry to the local library.
        public Task UploadAsync(SkinLibraryTexture texture, CancellationToken cancellation = default) {
            cancellation.ThrowIfCancellationRequested();
            if (!IsCurrent) throw new OperationCanceledException();
            if (!Enum.IsDefined(texture.Model)) throw new ArgumentOutOfRangeException(nameof(texture));
            if (texture.Png.Length > SkinLibraryStore.MaximumTextureBytes) throw new IOException("当前皮肤文件过大。");
            var selected = new SkinLibraryTexture((byte[])texture.Png.Clone(), texture.Model);
            owner.Store.CheckTexture(selected.Png, SkinTextureKind.Skin);
            return RunAsync(Operation.UploadSkin, null, selected, cancellation);
        }

        private async Task<IReadOnlyList<MicrosoftCape>> RunAsync(Operation operation, string? id,
            SkinLibraryTexture? texture, CancellationToken cancellation) {
            try {
                return await owner.ExecuteAsync(source, target, operation, id, cancellation, generation, texture).ConfigureAwait(false);
            } catch (LoginRequiredException) {
                // A login is an independent request. Never wait for it while holding the appearance
                // semaphore. Retry this exact selection once, still requiring the original UUID.
                cancellation.ThrowIfCancellationRequested();
                if (!IsCurrent) throw new OperationCanceledException();
                generation = await renewLogin(generation, cancellation).ConfigureAwait(false);
                return await owner.ExecuteAsync(source, target, operation, id, cancellation, generation, texture).ConfigureAwait(false);
            }
        }
    }
}
