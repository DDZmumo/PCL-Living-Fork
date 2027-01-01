// SPDX-License-Identifier: MPL-2.0
// Layout and spring poses follow GlassHomePage and GlassAgentChatView.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.WorkspaceLayout;
using static PCLLF.Modern.WorkspacePage;

namespace PCLLF.Modern;

internal sealed partial class LivingPage : WorkspacePage
{
    internal LivingPage(WorkspacePages pages) : base(pages) { }

    private LivingView? livingView;
    private AgentProviderConfig? model;
    private string[] knownModels = [];

    internal bool Busy => livingView?.Busy == true;
    internal bool Dismiss() => livingView?.Dismiss() == true;
    internal void StopLiving() => livingView?.DeactivateView();

    internal AgentProviderConfig? Provider => model;
    internal IEnumerable<string> KnownModels => knownModels;

    internal void OpenSettings(int tab)
    {
        agentTab = tab;
        Go(Route.Agent);
    }

    internal bool SelectModel(AgentProviderConfig config, string id, int limit)
    {
        if (model != config || id == config.ModelId) return false;
        string previous = Data.Model;
        Data.Model = id;
        if (!vm.TrySave()) { Data.Model = previous; return false; }
        model = new AgentProviderConfig { ModelId = id, Kind = config.Kind,
            ApiKey = config.ApiKey, BaseUrl = config.BaseUrl, MaxContextWindowTokens = limit };
        return true;
    }

    public Control CreateLivingPanel() => (livingView ??= new LivingView(this)).Root;
    internal void RefreshLivingBackdrop() => livingView?.RefreshBackdrop();
    internal void PresentLiving(bool visible)
    {
        if (visible) livingView?.Present();
        else livingView?.DeactivateView();
    }

    internal static Avalonia.Controls.Shapes.Path AgentIcon(string path, double size, double weight = 1.5)
    {
        var icon = Glyph(path);
        icon.Margin = default;
        if (icon.StrokeThickness > 0) icon.StrokeThickness = weight;
        FitGlyph(icon, size);
        return icon;
    }

    internal static Image Persona(string name, double height)
    {
        var image = new Image { Source = LivingPersona.Art(name), Height = height, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }
}
