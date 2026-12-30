// SPDX-License-Identifier: MPL-2.0
using System.Windows;
using PCLCS.Applications;

namespace PCLLF.Wpf.Shared;

/// <summary>Shared boundary for commands originating in either WPF frontend.
/// Reading snapshots and running the underlying Core services need no dispatcher.</summary>
public static class WpfApplicationCommands {
    public static ILaunchApplicationService<T> Launch<T>(ILaunchApplicationService<T> service) where T : class =>
        new LaunchAdapter<T>(service);

    public static IAccountApplicationService<T> Accounts<T>(IAccountApplicationService<T> service) where T : class =>
        new AccountAdapter<T>(service);

    public static IInstanceSelectionApplicationService<T> Instances<T>(IInstanceSelectionApplicationService<T> service) where T : class =>
        new SelectionAdapter<T>(service);

    // The host binds both modules before constructing the single Application.
    // Look up its dispatcher when executing a command, never on first type use.
    private static void VerifyAccess() {
        if (Application.Current?.Dispatcher.CheckAccess() != true)
            throw new InvalidOperationException("应用命令必须在 UI 线程调用。");
    }

    private sealed class LaunchAdapter<T>(ILaunchApplicationService<T> service) : ILaunchApplicationService<T> where T : class {
        public LaunchApplicationSnapshot ReadSnapshot() => service.ReadSnapshot();
        public bool Start(T? options = null) { VerifyAccess(); return service.Start(options); }
        public void RequestCancellation() { VerifyAccess(); service.RequestCancellation(); }
    }

    private sealed class AccountAdapter<T>(IAccountApplicationService<T> service) : IAccountApplicationService<T> where T : class {
        public AccountApplicationSnapshot ReadSnapshot() => service.ReadSnapshot();
        public string Validate(T input) { VerifyAccess(); return service.Validate(input); }
        public bool SignIn(T input) { VerifyAccess(); return service.SignIn(input); }
        public void RequestCancellation() { VerifyAccess(); service.RequestCancellation(); }
        public void SignOut(AccountProvider provider) { VerifyAccess(); service.SignOut(provider); }
    }

    private sealed class SelectionAdapter<T>(IInstanceSelectionApplicationService<T> service) : IInstanceSelectionApplicationService<T> where T : class {
        public InstanceSelectionSnapshot<T> ReadSnapshot() => service.ReadSnapshot();
        public bool Select(T? instance) { VerifyAccess(); return service.Select(instance); }
        public bool SelectFolder(string folder) { VerifyAccess(); return service.SelectFolder(folder); }

        // Catalog workers can publish while a window is closing. Each subscription
        // has its own lifetime so queued work cannot revive a retired page.
        private readonly List<Subscription> subscriptions = [];
        public event Action? Changed {
            add {
                if (value == null) return;
                var item = new Subscription(value);
                lock (subscriptions) subscriptions.Add(item);
                service.Changed += item.Publish;
                // A concurrent removal can finish before the source attaches.
                if (item.Listener == null) service.Changed -= item.Publish;
            }
            remove {
                if (value == null) return;
                Subscription item;
                lock (subscriptions) {
                    int index = subscriptions.FindLastIndex(entry => entry.Listener == value);
                    if (index < 0) return;
                    item = subscriptions[index];
                    subscriptions.RemoveAt(index);
                    item.Listener = null;
                }
                service.Changed -= item.Publish;
            }
        }

        private sealed class Subscription(Action listener) {
            internal volatile Action? Listener = listener;
            internal void Publish() {
                if (Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher) return;
                if (dispatcher.CheckAccess()) Deliver();
                else dispatcher.InvokeAsync(Deliver);
            }
            private void Deliver() {
                try { Listener?.Invoke(); }
                catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Selection observer: {0}", error.GetType().Name); }
            }
        }
    }
}
