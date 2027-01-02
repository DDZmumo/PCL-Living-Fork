// SPDX-License-Identifier: MPL-2.0
using System.Xml.Linq;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace PCLLF.Modern;

public sealed class BrandMark : Shape
{
    // Read only the geometry data from the same embedded vector used by GlassLauncherView.
    private static readonly Lazy<Geometry> Mark = new(() =>
    {
        using var file = typeof(BrandMark).Assembly.GetManifestResourceStream("PCLLF.Logo")!;
        var drawing = XDocument.Load(file);
        var figures = drawing.Descendants().Single(node => node.Name.LocalName == "PathGeometry");
        return Geometry.Parse("F0 " + figures.Attribute("Figures")!.Value);
    });

    public BrandMark()
    {
        Stretch = Stretch.Uniform;
        this.Bind(FillProperty, new DynamicResourceExtension("Ink"));
    }

    protected override Geometry CreateDefiningGeometry() => Mark.Value;
}
