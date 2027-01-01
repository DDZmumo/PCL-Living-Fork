// SPDX-License-Identifier: MPL-2.0
// Deliberately local definitions. No desktop targeting pack or UI DLL is required.
namespace Presentation.Controls {
    public class Window { }
}

namespace PCLCS.Applications {
    public sealed class Leak {
        public Func<IReadOnlyList<Presentation.Controls.Window[]>>? Read { get; init; }
        public void Open<T>() where T : Presentation.Controls.Window { }
    }
    public sealed class Proxy {
        public required Action<Action> Schedule { get; init; }
        public TaskScheduler GetScheduler() => TaskScheduler.FromCurrentSynchronizationContext();
        public string FindPlatformSource() => "/_/src/Shared/Platform/Windows/WindowsShell.cs";
        public string FindView() => "pack://application:,,,/PCLLF.Classic;component/Views/Page.xaml";
    }
}
