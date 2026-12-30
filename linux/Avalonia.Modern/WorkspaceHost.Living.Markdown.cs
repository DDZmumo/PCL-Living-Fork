// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Markdig;
using Markdig.Extensions.TaskLists;
using Md = Markdig.Syntax;
using Mi = Markdig.Syntax.Inlines;
using Mt = Markdig.Extensions.Tables;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class LivingView
    {
        // Match GlassAgentMarkdown. Only emit local text controls: model output cannot
        // open a link, fetch remote images, run markup or invoke a launcher action.
        private static readonly MarkdownPipeline MarkdownRules = new MarkdownPipelineBuilder()
            .UsePipeTables().UseGridTables().UseTaskLists().UseAutoLinks().UseEmphasisExtras().Build();
        private static readonly FontFamily Mono = new("DejaVu Sans Mono,monospace");

        private static SelectableTextBlock Paragraph(string value, double size = 14) =>
            new() { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = size, LineHeight = size * 1.55 };

        private Control FormattedAnswer(string source)
        {
            if (source.Length > 128 * 1024) return Paragraph(source);
            try
            {
                var document = Markdown.Parse(source, MarkdownRules);
                return document.Count == 0 ? Paragraph(source) : RenderBlocks(document);
            }
            catch (Exception) { return Paragraph(source); }
        }

        private StackPanel RenderBlocks(Md.ContainerBlock blocks)
        {
            var body = Stack();
            body.Spacing = 7;
            foreach (var block in blocks)
            {
                switch (block)
                {
                    case Md.CodeBlock code:
                        var source = code.Lines.ToString();
                        var language = (code as Md.FencedCodeBlock)?.Info;
                        var copyCode = host.AsyncBtn("复制代码", () => host.Copy(source));
                        copyCode.FontSize = 12;
                        copyCode.Height = 26;
                        var codeText = Paragraph(source, 13);
                        codeText.FontFamily = Mono;
                        var panel = Surface(Stack(Pair(Hint(language ?? "代码"), copyCode), codeText));
                        panel.Padding = new Thickness(11, 7, 11, 10);
                        body.Children.Add(panel);
                        break;
                    case Md.ThematicBreakBlock:
                        body.Children.Add(Divider());
                        break;
                    case Md.ListBlock list:
                        int number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                        foreach (var item in list.OfType<Md.ListItemBlock>())
                        {
                            var bullet = Text(list.IsOrdered ? $"{number++}." : "•", 14, true);
                            bullet.VerticalAlignment = VerticalAlignment.Top;
                            bullet.Margin = new Thickness(4, 1, 0, 0);
                            body.Children.Add(Leading(bullet, RenderBlocks(item), 8));
                        }
                        break;
                    case Md.QuoteBlock quote:
                        var stripe = Surface(RenderBlocks(quote), "Picked", 6, false);
                        stripe.Padding = new Thickness(12, 6);
                        body.Children.Add(stripe);
                        break;
                    case Mt.Table table:
                        int columns = Math.Max(1, table.ColumnDefinitions.Count);
                        foreach (var row in table.OfType<Mt.TableRow>())
                        {
                            var cells = new Grid { ColumnDefinitions = new(string.Join(",", Enumerable.Repeat("*", columns))), ColumnSpacing = 7 };
                            int index = 0;
                            foreach (var cell in row.OfType<Mt.TableCell>())
                            {
                                var value = RenderBlocks(cell);
                                Grid.SetColumn(value, Math.Min(columns - 1, index));
                                index += Math.Max(1, cell.ColumnSpan);
                                cells.Children.Add(value);
                            }
                            var band = Surface(cells, row.IsHeader ? "Picked" : "Field", 5, false);
                            band.Padding = new Thickness(7, 4);
                            body.Children.Add(band);
                        }
                        break;
                    case Md.LeafBlock leaf when leaf.Inline != null:
                        var title = leaf as Md.HeadingBlock;
                        double size = title?.Level switch { 1 => 20, 2 => 18, >= 3 => 16, _ => 14 };
                        var line = Paragraph("", size);
                        InlineText(line.Inlines!, leaf.Inline, title != null);
                        body.Children.Add(line);
                        break;
                    case Md.ContainerBlock nested:
                        body.Children.Add(RenderBlocks(nested));
                        break;
                    case Md.LeafBlock plain:
                        body.Children.Add(Paragraph(plain.Lines.ToString()));
                        break;
                }
            }
            return body;
        }

        private static void InlineText(InlineCollection runs, Mi.ContainerInline parts, bool bold, bool italic = false, bool strike = false)
        {
            foreach (var part in parts)
            {
                switch (part)
                {
                    case Mi.EmphasisInline e:
                        bool tilde = e.DelimiterChar == '~';
                        InlineText(runs, e, bold || !tilde && e.DelimiterCount >= 2,
                            italic || !tilde && e.DelimiterCount % 2 == 1, strike || tilde);
                        break;
                    case Mi.LinkInline link:
                        InlineText(runs, link, bold, italic, strike);
                        if (!string.IsNullOrEmpty(link.Url)) runs.Add(new Run(" (" + link.Url + ")"));
                        break;
                    case Mi.ContainerInline nested:
                        InlineText(runs, nested, bold, italic, strike);
                        break;
                    default:
                        string text = part switch {
                            Mi.LiteralInline t => t.Content.ToString(), Mi.CodeInline c => c.Content,
                            Mi.AutolinkInline a => a.Url, Mi.LineBreakInline => "\n",
                            Mi.HtmlEntityInline entity => entity.Transcoded.ToString(),
                            Mi.HtmlInline html => html.Tag, TaskList task => task.Checked ? "☑ " : "☐ ",
                            _ => part.ToString() ?? ""
                        };
                        var run = new Run(text);
                        if (part is Mi.CodeInline) run.FontFamily = Mono;
                        if (bold) run.FontWeight = FontWeight.SemiBold;
                        if (italic) run.FontStyle = FontStyle.Italic;
                        if (strike) run.TextDecorations = TextDecorations.Strikethrough;
                        runs.Add(run);
                        break;
                }
            }
        }
    }
}
