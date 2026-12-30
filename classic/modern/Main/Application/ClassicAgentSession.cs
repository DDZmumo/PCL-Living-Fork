// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Windows;
using System.Windows.Controls;
using PCLLF.Agent.Core.Bridges;

namespace PCL;

/// <summary>One set of shared Agent views per classic window. No second launcher window or login session.</summary>
internal sealed class ClassicAgentSession(AgentConversation conversation) : IDisposable
{
    private readonly AgentConversation _conversation = conversation;
    private GlassHomePage? _home;
    private GlassAgentSettingsPage? _settings;

    public FrameworkElement CreateHome(ScrollViewer original)
    {
        var replacement = ClassicPageStyle.Adopt(new GlassHomePage(_conversation, original));
        _home?.Dispose();
        return _home = replacement;
    }

    public FrameworkElement SettingsView => _settings ??= ClassicPageStyle.Adopt(new GlassAgentSettingsPage(
        () => _home?.RefreshAgentAvailability(), _conversation.ClearAllHistoryAsync, classicStyle: true) { Margin = new Thickness(25) });
    public void OpenSettings() => _settings?.Open();
    public void OpenCrashDiagnosis(string text, ILauncherRepairSession? repair = null) => _home?.OpenCrashDiagnosis(text, repair);
    public bool IsBusy => _conversation.IsBusy;
    internal ScrollViewer? ActiveScroll => _home?.ActiveScroll;

    public void Dispose()
    {
        _home?.Dispose();
        _settings?.Dispose();
    }
}
