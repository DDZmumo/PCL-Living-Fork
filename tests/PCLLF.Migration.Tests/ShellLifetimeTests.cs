// SPDX-License-Identifier: MPL-2.0
using PCLCS.Applications;

internal static class ShellLifetimeTests {
    internal static IEnumerable<(string Name, Action Run)> Cases() {
        yield return ("shell rollback, concurrent admission, old scope replay and one last notification", () => {
            var session = new LauncherSession();
            var delivered = new List<ShellKind>();
            session.ActiveShellChanged += _ => throw new IOException("retired view");
            session.ActiveShellChanged += kind => {
                if (!session.IsSwitching && kind == session.ActiveShell) delivered.Add(kind);
            };
            var pending = new System.Collections.Concurrent.ConcurrentBag<LauncherSession.ShellSwitch>();
            Parallel.For(0, 50, _ => {
                if (session.TrySwitch(ShellKind.Classic) is { } attempt) pending.Add(attempt);
            });
            var first = pending.Single();
            first.Commit();
            if (session.ActiveShell != ShellKind.Classic || !session.IsSwitching || delivered.Count != 0)
                throw new Exception("A nested switch committed twice.");
            first.Dispose();
            if (!delivered.SequenceEqual([ShellKind.Classic])) throw new Exception("A failed subscriber blocked the next one.");
            delivered.Clear();
            session.InitializeShell(ShellKind.Modern);
            using var canceled = session.TrySwitch(ShellKind.Classic)!;
            if (session.TrySwitch(ShellKind.Classic) != null || session.ActiveShell != ShellKind.Modern)
                throw new Exception("Overlapping handoff");
            canceled.Dispose();
            if (!delivered.SequenceEqual([ShellKind.Modern])) throw new Exception("Failed rollback notification");
            for (int i = 0; i < 40; i++) {
                var next = i % 2 == 0 ? ShellKind.Classic : ShellKind.Modern;
                using var change = session.TrySwitch(next)!;
                canceled.Dispose();
                change.Commit();
                if (session.TrySwitch(change.Source) != null || !session.IsSwitching) throw new Exception("Premature release");
            }
            if (delivered.Count != 41 || session.ActiveShell != ShellKind.Modern) throw new Exception("Missing handoff");
        });
    }
}
