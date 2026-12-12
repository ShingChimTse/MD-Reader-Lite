using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MdReader.Highlighting;
using MdReader.Parsing;

namespace MdReader.Rendering;

public sealed record OutlineItem(int Level, string Title, Block TargetBlock);

public sealed class RenderStats
{
    public int HeadingCount { get; set; }
    public int TableCount { get; set; }
    public int CodeBlockCount { get; set; }
    public int HighlightedRunCount { get; set; }
    public int TaskItemCount { get; set; }
    public int AlertBlockCount { get; set; }
}

public sealed class RenderedDocument
{
    public required FlowDocument Document { get; init; }
    public required Dictionary<string, Block> AnchorMap { get; init; }
    public required List<OutlineItem> OutlineItems { get; init; }
    public required RenderStats Stats { get; init; }
}

public sealed class FlowDocumentRenderer
{
    private static readonly FontFamily BodyFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private static readonly Brush TextBrush = Freeze(0x1F, 0x23, 0x28);
    private static readonly Brush MutedTextBrush = Freeze(0x57, 0x60, 0x6A);
    private static readonly Brush BorderBrush = Freeze(0xD0, 0xD7, 0xDE);
    private static readonly Brush LinkBrush = Freeze(0x09, 0x69, 0xDA);
    private static readonly Brush InlineCodeBg = Freeze(0xEF, 0xF1, 0xF3);
    private static readonly Brush CodeHeaderBg = Freeze(0xEA, 0xEE, 0xF2);
    private static readonly Brush CodeBodyBg = Freeze(0xF6, 0xF8, 0xFA);
    private static readonly Brush TableHeaderBg = Freeze(0xF6, 0xF8, 0xFA);
    private static readonly Brush TableAltRowBg = Freeze(0xFA, 0xFB, 0xFD);
    private static readonly Brush CheckedBg = Freeze(0x09, 0x69, 0xDA);
    private static readonly Brush UncheckedBorder = Freeze(0x8C, 0x95, 0x9F);
    private static readonly Brush HrBrush = Freeze(0xD8, 0xDE, 0xE4);

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public RenderedDocument Render(
        MarkdownDocument ast,
        string? baseDirectory,
        Action<string> onNavigateLink)
    {
        var doc = new FlowDocument
        {
            FontFamily = BodyFont,
            FontSize = 15,
            LineHeight = 24,
            Foreground = TextBrush,
            Background = Brushes.White,
            PagePadding = new Thickness(44, 32, 44, 48),
            MaxPageWidth = 920,
            TextAlignment = TextAlignment.Left,
            IsOptimalParagraphEnabled = false,
            IsHyphenationEnabled = false
        };

        var anchorMap = new Dictionary<string, Block>(StringComparer.OrdinalIgnoreCase);
        var outlineItems = new List<OutlineItem>();
        var stats = new RenderStats();

        foreach (var blockNode in ast.Blocks)
        {
            var rendered = RenderBlock(blockNode, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats, listDepth: 0);
            if (rendered != null)
            {
                doc.Blocks.Add(rendered);
            }
        }

        return new RenderedDocument
        {
            Document = doc,
            AnchorMap = anchorMap,
            OutlineItems = outlineItems,
            Stats = stats
        };
    }

    private Block? RenderBlock(
        BlockNode node,
        string? baseDirectory,
        Action<string> onNavigateLink,
        Dictionary<string, Block> anchorMap,
        List<OutlineItem> outlineItems,
        RenderStats stats,
        int listDepth)
    {
        switch (node)
        {
            case HeadingBlock h:
                return RenderHeading(h, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats);

            case ParagraphBlock p:
                return RenderParagraph(p, baseDirectory, onNavigateLink, new Thickness(0, 0, 0, 12));

            case CodeBlock c:
                return RenderCodeBlock(c, stats);

            case BlockQuoteBlock q:
                return RenderBlockQuote(q, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats);

            case ListBlock l:
                return RenderList(l, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats, listDepth);

            case TableBlock t:
                return RenderTable(t, baseDirectory, onNavigateLink, stats);

            case ThematicBreakBlock:
                return RenderThematicBreak();

            default:
                return null;
        }
    }

    private Paragraph RenderHeading(
        HeadingBlock h,
        string? baseDirectory,
        Action<string> onNavigateLink,
        Dictionary<string, Block> anchorMap,
        List<OutlineItem> outlineItems,
        RenderStats stats)
    {
        (double size, double lineHeight, Thickness margin, bool hasUnderline, Brush fg) = h.Level switch
        {
            1 => (30.0, 38.0, new Thickness(0, 8, 0, 16), true, TextBrush),
            2 => (23.0, 30.0, new Thickness(0, 22, 0, 14), true, TextBrush),
            3 => (19.0, 26.0, new Thickness(0, 18, 0, 10), false, TextBrush),
            4 => (16.0, 24.0, new Thickness(0, 14, 0, 8), false, TextBrush),
            5 => (14.5, 22.0, new Thickness(0, 12, 0, 6), false, TextBrush),
            _ => (13.5, 20.0, new Thickness(0, 10, 0, 6), false, MutedTextBrush)
        };

        var para = new Paragraph
        {
            FontSize = size,
            LineHeight = lineHeight,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            Margin = margin,
            KeepWithNext = true
        };

        if (hasUnderline)
        {
            para.BorderBrush = HrBrush;
            para.BorderThickness = new Thickness(0, 0, 0, 1);
            para.Padding = new Thickness(0, 0, 0, 6);
        }

        AppendInlines(para.Inlines, h.Inlines, baseDirectory, onNavigateLink, isBoldContext: true);

        stats.HeadingCount++;
        if (!string.IsNullOrEmpty(h.AnchorId) && !anchorMap.ContainsKey(h.AnchorId))
        {
            anchorMap[h.AnchorId] = para;
        }
        outlineItems.Add(new OutlineItem(h.Level, h.RawText, para));
        return para;
    }

    private Paragraph RenderParagraph(
        ParagraphBlock p,
        string? baseDirectory,
        Action<string> onNavigateLink,
        Thickness margin)
    {
        var para = new Paragraph
        {
            Margin = margin
        };
        AppendInlines(para.Inlines, p.Inlines, baseDirectory, onNavigateLink, isBoldContext: false);
        return para;
    }

    private Section RenderCodeBlock(CodeBlock codeBlock, RenderStats stats)
    {
        stats.CodeBlockCount++;
        var section = new Section
        {
            Margin = new Thickness(0, 4, 0, 14)
        };

        // Header bar (language label + Copy button)
        var langLabel = string.IsNullOrWhiteSpace(codeBlock.Language)
            ? "text"
            : codeBlock.Language.Trim().ToLowerInvariant();

        var headerDock = new DockPanel { LastChildFill = false };

        var langText = new TextBlock
        {
            Text = langLabel,
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = MutedTextBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(langText, Dock.Left);
        headerDock.Children.Add(langText);

        var copyBtn = new Button
        {
            Content = "Copy",
            FontFamily = BodyFont,
            FontSize = 11.5,
            Padding = new Thickness(8, 2, 8, 2),
            Background = Brushes.White,
            Foreground = MutedTextBrush,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };

        var rawCode = codeBlock.Code;
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(rawCode.Replace("\n", Environment.NewLine, StringComparison.Ordinal));
                copyBtn.Content = "Copied!";
                copyBtn.Foreground = SyntaxHighlighter.TagBrush;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    copyBtn.Content = "Copy";
                    copyBtn.Foreground = MutedTextBrush;
                };
                timer.Start();
            }
            catch
            {
                // Ignore transient clipboard lock errors
            }
        };
        DockPanel.SetDock(copyBtn, Dock.Right);
        headerDock.Children.Add(copyBtn);

        var headerBorder = new Border
        {
            Background = CodeHeaderBg,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1, 1, 1, 0),
            CornerRadius = new CornerRadius(6, 6, 0, 0),
            Padding = new Thickness(12, 5, 10, 5),
            Child = headerDock
        };

        section.Blocks.Add(new BlockUIContainer(headerBorder)
        {
            Margin = new Thickness(0)
        });

        // Code body paragraph (native selectable text + Ctrl+F searchable)
        var codePara = new Paragraph
        {
            FontFamily = MonoFont,
            FontSize = 13,
            LineHeight = 19.5,
            Background = CodeBodyBg,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0)
        };
        XmlAttributeProperties.SetXmlSpace(codePara, "preserve");

        var lines = SyntaxHighlighter.HighlightLines(codeBlock.Code, codeBlock.Language);
        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            var lineTokens = lines[lineIdx];
            bool atLineStart = true;

            foreach (var token in lineTokens)
            {
                if (string.IsNullOrEmpty(token.Text)) continue;

                var text = atLineStart ? PreserveLeadingSpaces(token.Text) : token.Text;
                atLineStart = false;

                var (fg, bg, isItalic) = SyntaxHighlighter.GetStyle(token.Kind);
                var run = new Run(text)
                {
                    Foreground = fg
                };
                if (bg != null) run.Background = bg;
                if (isItalic) run.FontStyle = FontStyles.Italic;

                codePara.Inlines.Add(run);
                stats.HighlightedRunCount++;
            }

            if (lineIdx < lines.Count - 1)
            {
                codePara.Inlines.Add(new LineBreak());
            }
        }

        section.Blocks.Add(codePara);
        return section;
    }

    private static string PreserveLeadingSpaces(string text)
    {
        int i = 0;
        while (i < text.Length && text[i] == ' ') i++;
        if (i == 0) return text;
        return new string('\u00A0', i) + text[i..];
    }

    private Section RenderBlockQuote(
        BlockQuoteBlock q,
        string? baseDirectory,
        Action<string> onNavigateLink,
        Dictionary<string, Block> anchorMap,
        List<OutlineItem> outlineItems,
        RenderStats stats)
    {
        if (!string.IsNullOrEmpty(q.AlertType))
        {
            stats.AlertBlockCount++;
            var (accent, tint, label) = q.AlertType switch
            {
                "NOTE" => (Freeze(0x09, 0x69, 0xDA), Freeze(0xF0, 0xF6, 0xFF), "Note"),
                "TIP" => (Freeze(0x1A, 0x7F, 0x37), Freeze(0xEF, 0xFA, 0xF2), "Tip"),
                "IMPORTANT" => (Freeze(0x82, 0x50, 0xDF), Freeze(0xF6, 0xF0, 0xFF), "Important"),
                "WARNING" => (Freeze(0x9A, 0x67, 0x00), Freeze(0xFF, 0xF8, 0xE6), "Warning"),
                "CAUTION" => (Freeze(0xCF, 0x22, 0x2E), Freeze(0xFF, 0xF1, 0xF0), "Caution"),
                _ => (BorderBrush, CodeBodyBg, q.AlertType)
            };

            var alertSection = new Section
            {
                BorderBrush = accent,
                BorderThickness = new Thickness(4, 0, 0, 0),
                Background = tint,
                Padding = new Thickness(14, 10, 14, 2),
                Margin = new Thickness(0, 6, 0, 14)
            };

            var titlePara = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 6),
                FontWeight = FontWeights.SemiBold,
                Foreground = accent
            };
            titlePara.Inlines.Add(new Run(label));
            alertSection.Blocks.Add(titlePara);

            foreach (var child in q.Children)
            {
                var b = RenderBlock(child, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats, listDepth: 0);
                if (b != null) alertSection.Blocks.Add(b);
            }

            return alertSection;
        }

        var quoteSection = new Section
        {
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(14, 2, 0, 2),
            Foreground = MutedTextBrush,
            Margin = new Thickness(0, 4, 0, 12)
        };

        foreach (var child in q.Children)
        {
            var b = RenderBlock(child, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats, listDepth: 0);
            if (b != null) quoteSection.Blocks.Add(b);
        }

        return quoteSection;
    }

    private List RenderList(
        ListBlock l,
        string? baseDirectory,
        Action<string> onNavigateLink,
        Dictionary<string, Block> anchorMap,
        List<OutlineItem> outlineItems,
        RenderStats stats,
        int listDepth)
    {
        bool isTaskList = l.Items.Count > 0 && l.Items.All(item => item.IsChecked.HasValue);

        var wpfList = new List
        {
            Margin = listDepth == 0 ? new Thickness(0, 0, 0, 12) : new Thickness(0, 4, 0, 4),
            Padding = new Thickness(isTaskList ? 8 : 22, 0, 0, 0),
            StartIndex = Math.Max(1, l.StartNumber),
            MarkerStyle = isTaskList
                ? TextMarkerStyle.None
                : l.IsOrdered
                    ? TextMarkerStyle.Decimal
                    : (listDepth % 3) switch
                    {
                        0 => TextMarkerStyle.Disc,
                        1 => TextMarkerStyle.Circle,
                        _ => TextMarkerStyle.Square
                    }
        };

        foreach (var item in l.Items)
        {
            var listItem = new ListItem();
            bool checkboxInserted = false;

            for (int cIdx = 0; cIdx < item.Children.Count; cIdx++)
            {
                var child = item.Children[cIdx];
                var childMargin = child is ParagraphBlock
                    ? new Thickness(0, 0, 0, cIdx < item.Children.Count - 1 ? 6 : 4)
                    : default;

                Block? rendered = child is ParagraphBlock p
                    ? RenderParagraph(p, baseDirectory, onNavigateLink, childMargin)
                    : RenderBlock(child, baseDirectory, onNavigateLink, anchorMap, outlineItems, stats, listDepth + 1);

                if (rendered == null) continue;

                if (item.IsChecked.HasValue && !checkboxInserted && rendered is Paragraph firstPara)
                {
                    stats.TaskItemCount++;
                    var badge = CreateCheckboxBadge(item.IsChecked.Value);
                    var spaceRun = new Run(" ");
                    if (firstPara.Inlines.FirstInline != null)
                    {
                        firstPara.Inlines.InsertBefore(firstPara.Inlines.FirstInline, spaceRun);
                        firstPara.Inlines.InsertBefore(spaceRun, new InlineUIContainer(badge)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        });
                    }
                    else
                    {
                        firstPara.Inlines.Add(new InlineUIContainer(badge)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        });
                    }
                    checkboxInserted = true;
                }

                listItem.Blocks.Add(rendered);
            }

            if (item.IsChecked.HasValue && !checkboxInserted)
            {
                stats.TaskItemCount++;
                var fallbackPara = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                fallbackPara.Inlines.Add(new InlineUIContainer(CreateCheckboxBadge(item.IsChecked.Value))
                {
                    BaselineAlignment = BaselineAlignment.Center
                });
                listItem.Blocks.Add(fallbackPara);
            }

            wpfList.ListItems.Add(listItem);
        }

        return wpfList;
    }

    private static Border CreateCheckboxBadge(bool isChecked)
    {
        var border = new Border
        {
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(3.5),
            Margin = new Thickness(0, 0, 4, 0),
            Background = isChecked ? CheckedBg : Brushes.White,
            BorderBrush = isChecked ? CheckedBg : UncheckedBorder,
            BorderThickness = new Thickness(1.25),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (isChecked)
        {
            var checkPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 3,7.5 L 6.2,10.5 L 12,4"),
                Stroke = Brushes.White,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            border.Child = checkPath;
        }

        return border;
    }

    private Table RenderTable(
        TableBlock t,
        string? baseDirectory,
        Action<string> onNavigateLink,
        RenderStats stats)
    {
        stats.TableCount++;
        var wpfTable = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 4, 0, 16),
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1, 1, 0, 0)
        };

        int colCount = t.Alignments.Count;
        var colMaxLengths = new int[colCount];

        for (int c = 0; c < colCount; c++)
        {
            if (c < t.HeaderCells.Count)
                colMaxLengths[c] = Math.Max(colMaxLengths[c], MarkdownParser.ExtractPlainText(t.HeaderCells[c]).Length);
        }
        foreach (var row in t.Rows)
        {
            for (int c = 0; c < colCount && c < row.Count; c++)
            {
                colMaxLengths[c] = Math.Max(colMaxLengths[c], MarkdownParser.ExtractPlainText(row[c]).Length);
            }
        }

        for (int c = 0; c < colCount; c++)
        {
            int weight = Math.Clamp(colMaxLengths[c], 6, 50);
            wpfTable.Columns.Add(new TableColumn
            {
                Width = new GridLength(weight, GridUnitType.Star)
            });
        }

        var rowGroup = new TableRowGroup();

        // Header row
        var headerRow = new TableRow { Background = TableHeaderBg };
        for (int c = 0; c < colCount; c++)
        {
            var cellInlines = c < t.HeaderCells.Count ? t.HeaderCells[c] : [];
            var para = new Paragraph
            {
                Margin = new Thickness(0),
                FontWeight = FontWeights.SemiBold,
                TextAlignment = ToTextAlignment(t.Alignments[c])
            };
            AppendInlines(para.Inlines, cellInlines, baseDirectory, onNavigateLink, isBoldContext: true);

            headerRow.Cells.Add(new TableCell(para)
            {
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Padding = new Thickness(12, 8, 12, 8)
            });
        }
        rowGroup.Rows.Add(headerRow);

        // Body rows
        for (int r = 0; r < t.Rows.Count; r++)
        {
            var rowData = t.Rows[r];
            var bodyRow = new TableRow
            {
                Background = (r % 2 == 1) ? TableAltRowBg : Brushes.White
            };

            for (int c = 0; c < colCount; c++)
            {
                var cellInlines = c < rowData.Count ? rowData[c] : [];
                var para = new Paragraph
                {
                    Margin = new Thickness(0),
                    TextAlignment = ToTextAlignment(t.Alignments[c])
                };
                AppendInlines(para.Inlines, cellInlines, baseDirectory, onNavigateLink, isBoldContext: false);

                bodyRow.Cells.Add(new TableCell(para)
                {
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(12, 7, 12, 7)
                });
            }

            rowGroup.Rows.Add(bodyRow);
        }

        wpfTable.RowGroups.Add(rowGroup);
        return wpfTable;
    }

    private static TextAlignment ToTextAlignment(TableAlignment alignment) => alignment switch
    {
        TableAlignment.Center => TextAlignment.Center,
        TableAlignment.Right => TextAlignment.Right,
        _ => TextAlignment.Left
    };

    private static BlockUIContainer RenderThematicBreak()
    {
        var line = new Border
        {
            Height = 2,
            Background = HrBrush,
            Margin = new Thickness(0, 8, 0, 14)
        };
        return new BlockUIContainer(line) { Margin = new Thickness(0) };
    }

    private void AppendInlines(
        InlineCollection target,
        List<InlineNode> nodes,
        string? baseDirectory,
        Action<string> onNavigateLink,
        bool isBoldContext)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case TextInline t:
                    target.Add(new Run(t.Text));
                    break;

                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;

                case CodeInline c:
                    target.Add(new Run($"\u00A0{c.Code}\u00A0")
                    {
                        FontFamily = MonoFont,
                        FontSize = 13.5,
                        Background = InlineCodeBg,
                        Foreground = TextBrush,
                        FontWeight = isBoldContext ? FontWeights.SemiBold : FontWeights.Normal
                    });
                    break;

                case StrongInline s:
                    var bold = new Bold();
                    AppendInlines(bold.Inlines, s.Children, baseDirectory, onNavigateLink, isBoldContext: true);
                    target.Add(bold);
                    break;

                case EmphasisInline e:
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, e.Children, baseDirectory, onNavigateLink, isBoldContext);
                    target.Add(italic);
                    break;

                case StrikethroughInline st:
                    var strikeSpan = new Span
                    {
                        TextDecorations = TextDecorations.Strikethrough,
                        Foreground = MutedTextBrush
                    };
                    AppendInlines(strikeSpan.Inlines, st.Children, baseDirectory, onNavigateLink, isBoldContext);
                    target.Add(strikeSpan);
                    break;

                case KeyboardInline k:
                    var kbdBorder = new Border
                    {
                        Background = CodeBodyBg,
                        BorderBrush = BorderBrush,
                        BorderThickness = new Thickness(1, 1, 1, 2),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        Margin = new Thickness(1, 0, 1, 0),
                        Child = new TextBlock
                        {
                            Text = k.KeyText,
                            FontFamily = MonoFont,
                            FontSize = 11.5,
                            Foreground = TextBrush
                        }
                    };
                    target.Add(new InlineUIContainer(kbdBorder)
                    {
                        BaselineAlignment = BaselineAlignment.Center
                    });
                    break;

                case LinkInline link:
                    var hyperlink = new Hyperlink
                    {
                        Foreground = LinkBrush,
                        TextDecorations = null,
                        Cursor = Cursors.Hand,
                        ToolTip = string.IsNullOrEmpty(link.Title) ? link.Url : $"{link.Title}\n{link.Url}"
                    };
                    hyperlink.MouseEnter += (_, _) => hyperlink.TextDecorations = TextDecorations.Underline;
                    hyperlink.MouseLeave += (_, _) => hyperlink.TextDecorations = null;
                    var url = link.Url;
                    hyperlink.Click += (_, _) => onNavigateLink(url);
                    AppendInlines(hyperlink.Inlines, link.Children, baseDirectory, onNavigateLink, isBoldContext);
                    target.Add(hyperlink);
                    break;

                case ImageInline img:
                    target.Add(RenderImageInline(img, baseDirectory));
                    break;
            }
        }
    }

    private static Inline RenderImageInline(ImageInline img, string? baseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory) &&
            !img.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !img.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !img.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var relPath = img.Url.Replace('/', System.IO.Path.DirectorySeparatorChar);
                var fullPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDirectory, relPath));
                if (File.Exists(fullPath))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();

                    var imageCtrl = new Image
                    {
                        Source = bitmap,
                        MaxWidth = 800,
                        Stretch = Stretch.Uniform,
                        StretchDirection = StretchDirection.DownOnly,
                        Margin = new Thickness(0, 4, 0, 4),
                        ToolTip = string.IsNullOrEmpty(img.Title) ? img.AltText : img.Title
                    };
                    return new InlineUIContainer(imageCtrl);
                }
            }
            catch
            {
                // Fall back to clean badge below
            }
        }

        var label = string.IsNullOrWhiteSpace(img.AltText) ? img.Url : img.AltText;
        var badge = new Border
        {
            Background = CodeBodyBg,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            ToolTip = img.Url,
            Child = new TextBlock
            {
                Text = $"[Image: {label}]",
                FontSize = 12,
                Foreground = MutedTextBrush
            }
        };
        return new InlineUIContainer(badge)
        {
            BaselineAlignment = BaselineAlignment.Center
        };
    }
}
