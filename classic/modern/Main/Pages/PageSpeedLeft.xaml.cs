using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using MeloongCore;
using PCLCS.Applications;

namespace PCL
{
    public partial class PageSpeedLeft
    {
        private const int WatcherInterval = 300;
        private readonly DispatcherTimer taskWatcher = new() { Interval = TimeSpan.FromMilliseconds(WatcherInterval) };
        private readonly Dictionary<Guid, TaskCard> cards = new();
        private static TaskManagerApplicationService Service => LauncherApplicationServices.TaskManager;
        internal double OverallProgress { get; private set; } = 1;
        internal bool HasActiveTasks { get; private set; }

        public PageSpeedLeft()
        {
            __LfAttachOwnHandles();
            InitializeComponent();
            taskWatcher.Tick += (_, _) => Watcher();
            Unloaded += (_, _) => taskWatcher.Stop();
            UpdateMetricLayout(ModBase.ModeDebug);
        }

        private void UpdateMetricLayout(bool debug)
        {
            PanThread.Visibility = debug ? Visibility.Visible : Visibility.Collapsed;
            PanMetrics.RowDefinitions[5].Height = debug ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateMetricLayout(ModBase.ModeDebug);
            Service.ResetRates();
            Watcher();
            TryReturnToHome();
            if (IsLoaded) taskWatcher.Start();
        }

        private void Watcher()
        {
            if (ModMain.FrmMain?.PageCurrent?.Page != FormMain.PageType.TaskManager) return;
            try
            {
                var items = Service.ReadItems();
                var metrics = Service.SampleTransfers(items);
                OverallProgress = metrics.Progress;
                HasActiveTasks = metrics.HasActiveTasks;
                LabProgress.Text = OverallProgress > .999999 ? "100 %" :
                    (Math.Floor(OverallProgress * 10000) / 100).ToString("F2") + " %";
                LabSpeed.Text = StringUtils.FormatByteSize(metrics.DownloadRate) + "/s";
                LabReadSpeed.Text = StringUtils.FormatByteSize(metrics.ReadRate) + "/s";
                LabWriteSpeed.Text = StringUtils.FormatByteSize(metrics.WriteRate) + "/s";
                LabFile.Text = metrics.RemainingFiles + (metrics.DownloadCountEstimated ? "*" : "");
                var (active, limit) = TaskManagerApplicationService.ReadDownloadThreads();
                LabThread.Text = active + " / " + (limit == 0 ? ModNet.NetTaskThreadLimit : limit);
                if (ModMain.FrmSpeedRight?.PanMain is { } panel) ReconcileCards(panel, items);
            }
            catch (Exception error)
            {
                Logger.Error(error, "任务管理监视出错");
            }
        }

        // Never retain the producer. Both shells can use the same local loader
        // number and MMC can change its displayed name during archive discovery.
        private sealed class TaskCard
        {
            internal readonly MyCard View = new() { Margin = new Thickness(0, 0, 0, 15) };
            internal readonly Grid Rows = new() { Margin = new Thickness(14, 40, 15, 10) };
            internal readonly MyIconButton Button = new()
            {
                Name = "BtnCancel",
                Logo = "F1 M2,0 L0,2 8,10 0,18 2,20 10,12 18,20 20,18 12,10 20,2 18,0 10,8 2,0Z",
                Height = 20, Margin = new Thickness(0, 10, 10, 0), LogoScale = 1.1,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
            };

            internal TaskCard(Guid id, Action<Guid> command)
            {
                Rows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
                Rows.ColumnDefinitions.Add(new ColumnDefinition());
                View.Children.Add(Rows);
                View.Children.Add(Button);
                ToolTipService.SetShowOnDisabled(Button, true);
                Button.Click += (_, _) => { if (Button.IsEnabled) command(id); };
            }

            internal void Update(TaskManagerItem item)
            {
                string state = item.Cancelling ? LauncherText.Get("取消中") : item.Finishing ? LauncherText.Get("收尾中") : null;
                View.Title = state == null ? item.Task.Name : item.Task.Name + " · " + state;
                Button.IsEnabled = item.CanClose;
                Button.ToolTip = item.ActionHint;
                AutomationProperties.SetName(Button, item.ActionHint + "：" + item.Task.Name);
                RefreshStages(Rows, item);
            }
        }

        internal void ReconcileCards(Panel panel, IReadOnlyList<TaskManagerItem> items)
        {
            var present = items.Select(item => item.OperationId).ToHashSet();
            foreach (var id in cards.Keys.Where(id => !present.Contains(id)).ToArray())
            {
                var old = cards[id];
                cards.Remove(id);
                old.Button.IsEnabled = false;
                ModAnimation.AniDispose(old.View, true, _ => TryReturnToHome());
            }
            for (int index = 0; index < items.Count; index++)
            {
                var item = items[index];
                if (!cards.TryGetValue(item.OperationId, out var card))
                {
                    card = new TaskCard(item.OperationId, CloseOrCancel);
                    cards.Add(item.OperationId, card);
                    panel.Children.Insert(index, card.View);
                }
                card.Update(item);
            }
        }

        private void CloseOrCancel(Guid operationId)
        {
            Service.CloseOrCancel(operationId);
            Watcher();
        }

        private void TryReturnToHome()
        {
            if (ReferenceEquals(this, ModMain.FrmSpeedLeft) &&
                ModMain.FrmMain is { } window && window.PageCurrent?.Page == FormMain.PageType.TaskManager &&
                ModMain.FrmSpeedRight?.PanMain.Children.Count == 0 && !ModLoader.HasTaskCards)
                window.PageBack();
        }
    }
}
