// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using PCLCS;
using PCLLF.Classic;

namespace PCLLF.Classic
{
    public sealed record ClassicSavePreview(string Name, string PathVersion, string PathIndie,
        Func<string?> ClientJar, InstanceResourceEntryData Entry, Action Close);

    public static partial class ClassicFrontend
    {
        internal static Func<ClassicSavePreview?, FrameworkElement>? WorldFactory { get; private set; }
        public static void ConfigureWorld(Func<ClassicSavePreview?, FrameworkElement> create) => WorldFactory = create;
        public static string? GameRoot => PCL.ModMinecraft.McFolderSelected;

        public static bool ExploreWorld(Func<FrameworkElement> create) =>
            PCL.ModMain.FrmMain?.OpenWorldExplorer(create) == true;
    }
}

namespace PCL
{
    public partial class FormMain
    {
        private ClassicLogsPage? _logs;
        private ClassicLinksPage? _links;
        private ClassicWorldPage? _worldPage;

        internal MyPageRight OtherSection(PageSubType route) => route switch
        {
            PageSubType.OtherLogs => _logs ??= new ClassicLogsPage(this),
            PageSubType.OtherLinks => _links ??= new ClassicLinksPage(),
            PageSubType.OtherAgent => AgentSettingsPage(),
            PageSubType.OtherWorldExplorer => _worldPage ??= new ClassicWorldPage(),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };

        internal void RefreshLogs()
        {
            if (_logs?.IsLoaded == true) _logs.Reload();
            else PageChange(PageType.Other, PageSubType.OtherLogs);
        }

        internal bool OpenWorldExplorer(Func<FrameworkElement> create)
        {
            var page = _worldPage ??= new ClassicWorldPage();
            page.Next = create;
            if (PageCurrent.Page == PageType.Other && PageCurrentSub == PageSubType.OtherWorldExplorer && page.IsLoaded)
                page.Open();
            else PageChange(PageType.Other, PageSubType.OtherWorldExplorer);
            if (PageCurrent.Page == PageType.Other && PageCurrentSub == PageSubType.OtherWorldExplorer) return true;
            page.Next = null;
            return false;
        }
    }

    internal sealed class ClassicWorldPage : MyPageRight
    {
        internal Func<FrameworkElement>? Next;
        internal ClassicWorldPage()
        {
            PageEntering += Open;
            Unloaded += (_, _) => Release();
        }

        internal void Open()
        {
            if (Child != null && Next == null) return;
            var create = Next;
            Next = null;
            Release();
            var view = create?.Invoke() ?? ClassicFrontend.WorldFactory!(null);
            view.Margin = new Thickness(25, 25, 25, 25);
            AnimationSections = view as System.Windows.Controls.Panel;
            Child = view;
        }

        private void Release()
        {
            (Child as IDisposable)?.Dispose();
            AnimationSections = null;
            Child = null;
        }
    }

    public partial class PageInstanceResources
    {
        private void PreviewSave(InstanceResourceEntry entry)
        {
            if (Controller.Busy || entry is not { IsDirectory: true } || Controller.Owner is not { } instance ||
                ClassicFrontend.WorldFactory is not { } create || ModMain.FrmMain is not { } owner) return;
            ClassicOverlay? overlay = null;
            var preview = create(new(instance.Name, instance.PathVersion, instance.PathIndie,
                () => LauncherSchematicApplication.FindClientJar(instance), entry, () => overlay?.Close()));
            preview.Margin = new Thickness(0);
            overlay = ClassicOverlay.Show(owner, null, preview, fill: true);
            // A live shell switch can remove the overlay without its close animation.
            if (preview is IDisposable disposable) preview.Unloaded += (_, _) => disposable.Dispose();
        }
    }
}
