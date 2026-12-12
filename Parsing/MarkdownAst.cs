namespace MdReader.Parsing;

public enum TableAlignment
{
    None,
    Left,
    Center,
    Right
}

public abstract record BlockNode;

public sealed record HeadingBlock(
    int Level,
    string RawText,
    List<InlineNode> Inlines,
    string AnchorId) : BlockNode;

public sealed record ParagraphBlock(List<InlineNode> Inlines) : BlockNode;

public sealed record CodeBlock(string Language, string Code) : BlockNode;

public sealed record BlockQuoteBlock(string? AlertType, List<BlockNode> Children) : BlockNode;

public sealed record ListBlock(
    bool IsOrdered,
    int StartNumber,
    List<ListItemBlock> Items) : BlockNode;

public sealed record ListItemBlock(bool? IsChecked, List<BlockNode> Children) : BlockNode;

public sealed record TableBlock(
    List<TableAlignment> Alignments,
    List<List<InlineNode>> HeaderCells,
    List<List<List<InlineNode>>> Rows) : BlockNode;

public sealed record ThematicBreakBlock : BlockNode;

public abstract record InlineNode;

public sealed record TextInline(string Text) : InlineNode;

public sealed record LineBreakInline : InlineNode;

public sealed record CodeInline(string Code) : InlineNode;

public sealed record StrongInline(List<InlineNode> Children) : InlineNode;

public sealed record EmphasisInline(List<InlineNode> Children) : InlineNode;

public sealed record StrikethroughInline(List<InlineNode> Children) : InlineNode;

public sealed record KeyboardInline(string KeyText) : InlineNode;

public sealed record LinkInline(
    List<InlineNode> Children,
    string Url,
    string? Title) : InlineNode;

public sealed record ImageInline(
    string AltText,
    string Url,
    string? Title) : InlineNode;

public sealed record LinkDefinition(string Url, string? Title);

public sealed record MarkdownDocument(List<BlockNode> Blocks);
