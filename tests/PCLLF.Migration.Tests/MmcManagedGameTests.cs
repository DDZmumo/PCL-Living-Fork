// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

internal static partial class MmcSessionTests {
    private static void SharedManagedGames() {
        var owner = new LauncherSession();
        var registry = owner.ManagedGames;
        using var first = new Fixture();
        using var second = new Fixture();
        using var a = Start(first, out var left);
        using var b = Start(second, out var right);

        Equal(true, registry.HasActive);
        Equal(2, owner.Games.Count);
        Equal(true, registry.KeepAliveWhileSessionsFinish());
        Equal(true, registry.KeepAliveWhileSessionsFinish());
        Throws<InvalidOperationException>(() => registry.Complete(a));
        Finish(first, a, left);
        Equal(false, registry.Complete(a));
        Equal(true, left.Settled.IsCompleted);
        Equal(false, owner.Instances.IsLocked(first.Root));
        Equal(true, registry.HasActive);
        Equal(true, owner.Instances.IsLocked(second.Root));
        Equal(1, owner.Games.Count);
        Finish(second, b, right);

        int close = 0;
        Parallel.For(0, 12, _ => {
            if (registry.Complete(b)) Interlocked.Increment(ref close);
        });
        Equal(1, close);
        Equal(true, right.Settled.IsCompleted);
        Equal(false, owner.Instances.IsAnyLocked);
        Equal(false, registry.HasActive);
        Equal(false, registry.KeepAliveWhileSessionsFinish());
        Equal(false, registry.Complete(a));

        MmcRunningSession Start(Fixture fixture, out LaunchLifetime lifetime) {
            using var admission = fixture.Lease();
            lifetime = owner.TryBeginLaunch(new(fixture.Root, Path.Combine(fixture.Root, "minecraft")))!;
            var session = MmcSessions.Launch(admission, fixture.Request(), () => { },
                (_, image) => new FixturePin(image, fixture.PinFile));
            registry.Register(session, lifetime);
            registry.Register(session, lifetime);
            Equal(true, ReferenceEquals(session, registry.Find(session.Receipt.SessionId)));
            fixture.WaitChild();
            lifetime.Ready();
            lifetime.EndLaunch();
            return session;
        }
        void Finish(Fixture fixture, MmcRunningSession game, LaunchLifetime lifetime) {
            fixture.Stop();
            Equal(true, game.Process.WaitForExit(10000));
            using (var admission = fixture.Lease()) game.RecordVerifiedExit(admission);
            // The watcher has completed, but PostExit still owns the game folder.
            lifetime.Exited(game.Process.ExitCode);
            Equal(false, lifetime.Settled.IsCompleted);
            Throws<InvalidOperationException>(() => registry.Complete(game));
            Equal(true, owner.Instances.IsLocked(fixture.Root));
            Equal(true, File.Exists(fixture.PinFile));
            using (var admission = fixture.Lease()) game.FinalizeVerifiedExit(admission);
            Throws<InvalidOperationException>(() => registry.Complete(game));
            game.ReleaseCompletedResources();
            Equal(false, File.Exists(fixture.PinFile));
        }
    }
}
