using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MdReader.Parsing;

public sealed class MarkdownParser
{
    private static readonly Regex LinkDefRegex = new(
        @"^[ ]{0,3}\[([^\]]+)\]:[ \t]*(?:<([^>\r\n]+)>|(\S+))(?:[ \t]+(?:""([^""]*)""|'([^']*)'|\(([^)]*)\)))?[ \t]*$",
        RegexOptions.Compiled);

    private static readonly Regex AtxHeadingRegex = new(
        @"^[ ]{0,3}(#{1,6})(?:[ \t]+(.*?))?[ \t]*#*$",
        RegexOptions.Compiled);

    private static readonly Regex FenceStartRegex = new(
        @"^[ ]{0,3}(`{3,}|~{3,})(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex OrderedListMarkerRegex = new(
        @"^[ ]{0,3}(\d{1,9})([.)])[ \t]+(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex UnorderedListMarkerRegex = new(
        @"^[ ]{0,3}([-*+])[ \t]+(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex TaskPrefixRegex = new(
        @"^\[([ xX])\](?:[ \t]+(.*))?$",
        RegexOptions.Compiled);

    private static readonly Regex AlertMarkerRegex = new(
        @"^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\][ \t]*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SetextUnderlineRegex = new(
        @"^[ ]{0,3}(=+|-+)[ \t]*$",
        RegexOptions.Compiled);

    private readonly Dictionary<string, LinkDefinition> _linkDefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _slugCounts = new(StringComparer.OrdinalIgnoreCase);

    public MarkdownDocument Parse(string markdown)
    {
        _linkDefs.Clear();
        _slugCounts.Clear();

        var normalized = (markdown ?? string.Empty)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n');

        var lines = normalized.Split('\n');
        var bodyLines = ExtractLinkDefinitions(lines);
        var blocks = ParseBlocks(bodyLines);
        return new MarkdownDocument(blocks);
    }

    private string[] ExtractLinkDefinitions(string[] lines)
    {
        var kept = new List<string>(lines.Length);
        char fenceChar = '\0';
        int fenceLen = 0;

        foreach (var line in lines)
        {
            if (fenceChar != '\0')
            {
                if (IsFenceClose(line, fenceChar, fenceLen))
                {
                    fenceChar = '\0';
                    fenceLen = 0;
                }
                kept.Add(line);
                continue;
            }

            var fenceMatch = FenceStartRegex.Match(line);
            if (fenceMatch.Success)
            {
                var fence = fenceMatch.Groups[1].Value;
                var info = fenceMatch.Groups[2].Value;
                if (!(fence[0] == '`' && info.Contains('`')))
                {
                    fenceChar = fence[0];
                    fenceLen = fence.Length;
                    kept.Add(line);
                    continue;
                }
            }

            var defMatch = LinkDefRegex.Match(line);
            if (defMatch.Success)
            {
                var id = NormalizeLinkLabel(defMatch.Groups[1].Value);
                var url = defMatch.Groups[2].Success ? defMatch.Groups[2].Value : defMatch.Groups[3].Value;
                string? title = null;
                if (defMatch.Groups[4].Success) title = defMatch.Groups[4].Value;
                else if (defMatch.Groups[5].Success) title = defMatch.Groups[5].Value;
                else if (defMatch.Groups[6].Success) title = defMatch.Groups[6].Value;

                if (!string.IsNullOrEmpty(id) && !_linkDefs.ContainsKey(id))
                {
                    _linkDefs[id] = new LinkDefinition(UnescapeText(url), title != null ? UnescapeText(title) : null);
                }
                continue;
            }

            kept.Add(line);
        }

        return kept.ToArray();
    }

    private List<BlockNode> ParseBlocks(string[] lines)
    {
        var blocks = new List<BlockNode>();
        int i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];

            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            // 1. Fenced code block
            if (TryMatchFenceOpen(line, out var fenceChar, out var fenceLen, out var lang))
            {
                i++;
                var codeLines = new List<string>();
                while (i < lines.Length && !IsFenceClose(lines[i], fenceChar, fenceLen))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length && IsFenceClose(lines[i], fenceChar, fenceLen))
                {
                    i++;
                }
                blocks.Add(new CodeBlock(lang, string.Join("\n", codeLines)));
                continue;
            }

            // 2. Thematic break (check before list markers like "- - -" or "* * *")
            if (IsThematicBreak(line))
            {
                blocks.Add(new ThematicBreakBlock());
                i++;
                continue;
            }

            // 3. ATX Heading
            var atxMatch = AtxHeadingRegex.Match(line);
            if (atxMatch.Success && IsValidAtxHeading(line, atxMatch))
            {
                int level = atxMatch.Groups[1].Value.Length;
                var raw = StripTrailingHashes(atxMatch.Groups[2].Value.Trim());
                var inlines = ParseInlines(raw);
                var plain = ExtractPlainText(inlines);
                var anchor = GenerateUniqueSlug(plain);
                blocks.Add(new HeadingBlock(level, plain, inlines, anchor));
                i++;
                continue;
            }

            // 4. Indented code block (4 spaces or 1 tab)
            if (IsIndentedCodeLine(line))
            {
                var codeLines = new List<string>();
                while (i < lines.Length)
                {
                    if (string.IsNullOrWhiteSpace(lines[i]))
                    {
                        int lookahead = i;
                        while (lookahead < lines.Length && string.IsNullOrWhiteSpace(lines[lookahead]))
                            lookahead++;

                        if (lookahead < lines.Length && IsIndentedCodeLine(lines[lookahead]))
                        {
                            while (i < lookahead)
                            {
                                codeLines.Add(string.Empty);
                                i++;
                            }
                            continue;
                        }
                        break;
                    }

                    if (IsIndentedCodeLine(lines[i]))
                    {
                        codeLines.Add(StripCodeIndent(lines[i]));
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }
                blocks.Add(new CodeBlock(string.Empty, string.Join("\n", codeLines)));
                continue;
            }

            // 5. Blockquote (including GitHub Alerts)
            if (IsBlockQuoteLine(line))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length)
                {
                    if (IsBlockQuoteLine(lines[i]))
                    {
                        quoteLines.Add(StripBlockQuoteMarker(lines[i]));
                        i++;
                    }
                    else if (!string.IsNullOrWhiteSpace(lines[i]) &&
                             quoteLines.Count > 0 &&
                             !string.IsNullOrWhiteSpace(quoteLines[^1]) &&
                             !StartsNewBlock(lines[i]))
                    {
                        quoteLines.Add(lines[i]);
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                string? alertType = null;
                if (quoteLines.Count > 0)
                {
                    var alertMatch = AlertMarkerRegex.Match(quoteLines[0].Trim());
                    if (alertMatch.Success)
                    {
                        alertType = alertMatch.Groups[1].Value.ToUpperInvariant();
                        quoteLines.RemoveAt(0);
                    }
                }

                var children = ParseBlocks(quoteLines.ToArray());
                blocks.Add(new BlockQuoteBlock(alertType, children));
                continue;
            }

            // 6. GFM Pipe Table
            if (i + 1 < lines.Length &&
                lines[i].Contains('|') &&
                TryParseTableAlignmentRow(lines[i + 1], out var alignments))
            {
                var headerRaw = SplitTableRow(lines[i]);
                if (headerRaw.Count == alignments.Count || (headerRaw.Count > 0 && alignments.Count > 0))
                {
                    int colCount = alignments.Count;
                    var headerCells = NormalizeRowCells(headerRaw, colCount)
                        .Select(ParseInlines)
                        .ToList();

                    i += 2;
                    var rows = new List<List<List<InlineNode>>>();
                    while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|'))
                    {
                        if (StartsNonTableBlock(lines[i]))
                            break;

                        var rowRaw = SplitTableRow(lines[i]);
                        rows.Add(NormalizeRowCells(rowRaw, colCount).Select(ParseInlines).ToList());
                        i++;
                    }

                    blocks.Add(new TableBlock(alignments, headerCells, rows));
                    continue;
                }
            }

            // 7. Lists (ordered / unordered + task lists)
            if (TryMatchListMarker(line, out bool isOrdered, out int startNum, out _, out _))
            {
                var listBlock = ParseList(lines, ref i, isOrdered, startNum);
                blocks.Add(listBlock);
                continue;
            }

            // 8. Paragraph (or Setext Heading if followed by === / ---)
            var paraLines = new List<string>();
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]))
            {
                if (paraLines.Count > 0)
                {
                    var setextMatch = SetextUnderlineRegex.Match(lines[i]);
                    if (setextMatch.Success && paraLines.Count == 1)
                    {
                        int level = setextMatch.Groups[1].Value[0] == '=' ? 1 : 2;
                        var headingText = paraLines[0].Trim();
                        var inlines = ParseInlines(headingText);
                        var plain = ExtractPlainText(inlines);
                        var anchor = GenerateUniqueSlug(plain);
                        blocks.Add(new HeadingBlock(level, plain, inlines, anchor));
                        i++;
                        paraLines.Clear();
                        break;
                    }

                    if (StartsNewBlock(lines[i]) ||
                        (i + 1 < lines.Length && lines[i].Contains('|') && TryParseTableAlignmentRow(lines[i + 1], out _)))
                    {
                        break;
                    }
                }

                paraLines.Add(lines[i]);
                i++;
            }

            if (paraLines.Count > 0)
            {
                var joined = JoinParagraphLines(paraLines);
                blocks.Add(new ParagraphBlock(ParseInlines(joined)));
            }
        }

        return blocks;
    }

    private ListBlock ParseList(string[] lines, ref int i, bool isOrdered, int startNum)
    {
        var items = new List<ListItemBlock>();
        int baseIndent = CountLeadingSpaces(lines[i]);

        while (i < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                int lookahead = i;
                while (lookahead < lines.Length && string.IsNullOrWhiteSpace(lines[lookahead]))
                    lookahead++;

                if (lookahead < lines.Length &&
                    TryMatchListMarker(lines[lookahead], out bool nextOrdered, out _, out _, out _) &&
                    nextOrdered == isOrdered &&
                    CountLeadingSpaces(lines[lookahead]) <= baseIndent + 1)
                {
                    i = lookahead;
                    continue;
                }
                break;
            }

            if (!TryMatchListMarker(lines[i], out bool itemOrdered, out _, out int contentIndent, out string firstContent) ||
                itemOrdered != isOrdered ||
                CountLeadingSpaces(lines[i]) > baseIndent + 1)
            {
                break;
            }

            bool? isChecked = null;
            var taskMatch = TaskPrefixRegex.Match(firstContent);
            if (taskMatch.Success)
            {
                isChecked = taskMatch.Groups[1].Value is "x" or "X";
                firstContent = taskMatch.Groups[2].Success ? taskMatch.Groups[2].Value : string.Empty;
            }

            var itemLines = new List<string> { firstContent };
            i++;

            while (i < lines.Length)
            {
                var cur = lines[i];

                if (string.IsNullOrWhiteSpace(cur))
                {
                    int lookahead = i;
                    while (lookahead < lines.Length && string.IsNullOrWhiteSpace(lines[lookahead]))
                        lookahead++;

                    if (lookahead < lines.Length && CountLeadingSpaces(lines[lookahead]) >= contentIndent)
                    {
                        itemLines.Add(string.Empty);
                        i++;
                        continue;
                    }
                    break;
                }

                int indent = CountLeadingSpaces(cur);
                if (indent >= contentIndent)
                {
                    itemLines.Add(StripIndent(cur, contentIndent));
                    i++;
                    continue;
                }

                if (TryMatchListMarker(cur, out _, out _, out _, out _) ||
                    StartsNewBlock(cur))
                {
                    break;
                }

                // Lazy continuation line within a paragraph
                if (itemLines.Count > 0 && !string.IsNullOrWhiteSpace(itemLines[^1]))
                {
                    itemLines.Add(cur.TrimStart());
                    i++;
                    continue;
                }

                break;
            }

            var itemBlocks = ParseBlocks(itemLines.ToArray());
            items.Add(new ListItemBlock(isChecked, itemBlocks));
        }

        return new ListBlock(isOrdered, startNum, items);
    }

    private static string JoinParagraphLines(List<string> lines)
    {
        var sb = new StringBuilder();
        for (int idx = 0; idx < lines.Count; idx++)
        {
            var line = lines[idx];
            if (idx < lines.Count - 1)
            {
                if (line.EndsWith("  ", StringComparison.Ordinal))
                {
                    sb.Append(line.TrimEnd());
                    sb.Append('\n');
                }
                else if (line.EndsWith("\\", StringComparison.Ordinal) && !line.EndsWith("\\\\", StringComparison.Ordinal))
                {
                    sb.Append(line[..^1].TrimEnd());
                    sb.Append('\n');
                }
                else
                {
                    sb.Append(line.Trim());
                    sb.Append(' ');
                }
            }
            else
            {
                sb.Append(line.Trim());
            }
        }
        return sb.ToString();
    }

    public List<InlineNode> ParseInlines(string text)
    {
        var result = new List<InlineNode>();
        if (string.IsNullOrEmpty(text))
            return result;

        var buffer = new StringBuilder();
        int i = 0;

        void FlushBuffer()
        {
            if (buffer.Length > 0)
            {
                result.Add(new TextInline(buffer.ToString()));
                buffer.Clear();
            }
        }

        while (i < text.Length)
        {
            char c = text[i];

            // Hard line break inserted by JoinParagraphLines
            if (c == '\n')
            {
                FlushBuffer();
                result.Add(new LineBreakInline());
                i++;
                continue;
            }

            // Backslash escape
            if (c == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                buffer.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // Inline HTML <br> / <kbd> / <https://...> autolink
            if (c == '<')
            {
                if (TryParseHtmlBreak(text, i, out int brEnd))
                {
                    FlushBuffer();
                    result.Add(new LineBreakInline());
                    i = brEnd;
                    continue;
                }

                if (TryParseKbd(text, i, out string keyText, out int kbdEnd))
                {
                    FlushBuffer();
                    result.Add(new KeyboardInline(DecodeEntities(keyText)));
                    i = kbdEnd;
                    continue;
                }

                if (TryParseAngleAutolink(text, i, out string autoUrl, out string autoDisplay, out int autoEnd))
                {
                    FlushBuffer();
                    result.Add(new LinkInline([new TextInline(autoDisplay)], autoUrl, null));
                    i = autoEnd;
                    continue;
                }
            }

            // Inline code span (single or multi-backtick)
            if (c == '`')
            {
                int tickCount = CountRun(text, i, '`');
                int closeIdx = FindClosingBackticks(text, i + tickCount, tickCount);
                if (closeIdx >= 0)
                {
                    FlushBuffer();
                    var rawCode = text.Substring(i + tickCount, closeIdx - (i + tickCount));
                    rawCode = NormalizeCodeSpan(rawCode);
                    result.Add(new CodeInline(rawCode));
                    i = closeIdx + tickCount;
                    continue;
                }
                buffer.Append('`', tickCount);
                i += tickCount;
                continue;
            }

            // Image ![alt](url "title")
            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[')
            {
                if (TryParseLinkOrImage(text, i + 1, out string altRaw, out string url, out string? title, out int endIdx))
                {
                    FlushBuffer();
                    var altPlain = ExtractPlainText(ParseInlines(altRaw));
                    result.Add(new ImageInline(altPlain, url, title));
                    i = endIdx;
                    continue;
                }
            }

            // Link [text](url "title") or [text][ref] or [ref][] or [ref]
            if (c == '[')
            {
                if (TryParseLinkOrImage(text, i, out string labelRaw, out string url, out string? title, out int endIdx))
                {
                    FlushBuffer();
                    result.Add(new LinkInline(ParseInlines(labelRaw), url, title));
                    i = endIdx;
                    continue;
                }
            }

            // Strikethrough ~~text~~
            if (c == '~' && i + 1 < text.Length && text[i + 1] == '~')
            {
                int closeIdx = FindClosingDelimiter(text, i + 2, "~~");
                if (closeIdx > i + 2)
                {
                    FlushBuffer();
                    var inner = text.Substring(i + 2, closeIdx - (i + 2));
                    result.Add(new StrikethroughInline(ParseInlines(inner)));
                    i = closeIdx + 2;
                    continue;
                }
            }

            // Bold / Italic (* or _)
            if (c == '*' || c == '_')
            {
                if (TryParseEmphasis(text, i, c, out InlineNode? emphNode, out int emphEnd))
                {
                    FlushBuffer();
                    result.Add(emphNode!);
                    i = emphEnd;
                    continue;
                }
            }

            // GFM bare URL autolink (https://... or http://...)
            if ((c == 'h' || c == 'H') && TryParseBareUrl(text, i, out string bareUrl, out int bareEnd))
            {
                FlushBuffer();
                result.Add(new LinkInline([new TextInline(bareUrl)], bareUrl, null));
                i = bareEnd;
                continue;
            }

            // HTML entity decoding (&amp; &lt; etc.)
            if (c == '&' && TryDecodeEntityAt(text, i, out string decoded, out int entityEnd))
            {
                buffer.Append(decoded);
                i = entityEnd;
                continue;
            }

            buffer.Append(c);
            i++;
        }

        FlushBuffer();
        return result;
    }

    private bool TryParseEmphasis(string text, int start, char marker, out InlineNode? node, out int endIdx)
    {
        node = null;
        endIdx = start;

        int runLen = CountRun(text, start, marker);
        bool prevAlnum = start > 0 && char.IsLetterOrDigit(text[start - 1]);
        bool nextSpace = start + runLen >= text.Length || char.IsWhiteSpace(text[start + runLen]);

        // Intraword underscore rule: foo_bar_baz is literal
        if (marker == '_' && prevAlnum)
            return false;

        if (nextSpace)
            return false;

        if (runLen >= 3)
        {
            string triple = new(marker, 3);
            int closeTriple = FindClosingEmph(text, start + 3, triple, marker);
            if (closeTriple > start + 3)
            {
                var inner = text.Substring(start + 3, closeTriple - (start + 3));
                node = new StrongInline([new EmphasisInline(ParseInlines(inner))]);
                endIdx = closeTriple + 3;
                return true;
            }
        }

        if (runLen >= 2)
        {
            string dbl = new(marker, 2);
            int closeDbl = FindClosingEmph(text, start + 2, dbl, marker);
            if (closeDbl > start + 2)
            {
                var inner = text.Substring(start + 2, closeDbl - (start + 2));
                node = new StrongInline(ParseInlines(inner));
                endIdx = closeDbl + 2;
                return true;
            }
        }

        string single = marker.ToString();
        int closeSingle = FindClosingEmph(text, start + 1, single, marker);
        if (closeSingle > start + 1)
        {
            var inner = text.Substring(start + 1, closeSingle - (start + 1));
            node = new EmphasisInline(ParseInlines(inner));
            endIdx = closeSingle + 1;
            return true;
        }

        return false;
    }

    private static int FindClosingEmph(string text, int searchFrom, string delimiter, char marker)
    {
        int i = searchFrom;
        int len = delimiter.Length;
        while (i <= text.Length - len)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }
            if (text[i] == '`')
            {
                int tickCount = CountRun(text, i, '`');
                int closeTick = FindClosingBackticks(text, i + tickCount, tickCount);
                if (closeTick >= 0)
                {
                    i = closeTick + tickCount;
                    continue;
                }
            }

            if (text.AsSpan(i, len).SequenceEqual(delimiter.AsSpan()))
            {
                bool prevSpace = i > 0 && char.IsWhiteSpace(text[i - 1]);
                bool nextAlnum = i + len < text.Length && char.IsLetterOrDigit(text[i + len]);
                bool prevSame = i > 0 && text[i - 1] == marker;
                bool nextSame = i + len < text.Length && text[i + len] == marker;

                // For single * or _, don't match part of ** unless nested cleanly
                if (len == 1 && (prevSame || nextSame))
                {
                    if (nextSame)
                    {
                        // Skip over a **...** inner span
                        int run = CountRun(text, i, marker);
                        i += run;
                        continue;
                    }
                }

                if (!prevSpace && !(marker == '_' && nextAlnum))
                {
                    return i;
                }
            }

            i++;
        }
        return -1;
    }

    private static int FindClosingDelimiter(string text, int searchFrom, string delimiter)
    {
        int i = searchFrom;
        while (i <= text.Length - delimiter.Length)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }
            if (text[i] == '`')
            {
                int ticks = CountRun(text, i, '`');
                int close = FindClosingBackticks(text, i + ticks, ticks);
                if (close >= 0)
                {
                    i = close + ticks;
                    continue;
                }
            }
            if (text.AsSpan(i, delimiter.Length).SequenceEqual(delimiter.AsSpan()))
            {
                return i;
            }
            i++;
        }
        return -1;
    }

    private bool TryParseLinkOrImage(
        string text,
        int openBracketIdx,
        out string label,
        out string url,
        out string? title,
        out int endIdx)
    {
        label = string.Empty;
        url = string.Empty;
        title = null;
        endIdx = openBracketIdx;

        int closeBracketIdx = FindMatchingBracket(text, openBracketIdx);
        if (closeBracketIdx < 0)
            return false;

        label = text.Substring(openBracketIdx + 1, closeBracketIdx - openBracketIdx - 1);

        // Case 1: Inline link [label](url "title")
        if (closeBracketIdx + 1 < text.Length && text[closeBracketIdx + 1] == '(')
        {
            if (TryParseLinkDestinationAndTitle(text, closeBracketIdx + 1, out url, out title, out endIdx))
                return true;
        }

        // Case 2: Reference link [label][ref] or [label][]
        if (closeBracketIdx + 1 < text.Length && text[closeBracketIdx + 1] == '[')
        {
            int closeRefIdx = FindMatchingBracket(text, closeBracketIdx + 1);
            if (closeRefIdx >= 0)
            {
                var refIdRaw = text.Substring(closeBracketIdx + 2, closeRefIdx - (closeBracketIdx + 2));
                var key = NormalizeLinkLabel(string.IsNullOrWhiteSpace(refIdRaw) ? label : refIdRaw);
                if (_linkDefs.TryGetValue(key, out var def))
                {
                    url = def.Url;
                    title = def.Title;
                    endIdx = closeRefIdx + 1;
                    return true;
                }
            }
        }

        // Case 3: Shortcut reference link [label]
        var shortcutKey = NormalizeLinkLabel(label);
        if (_linkDefs.TryGetValue(shortcutKey, out var shortcutDef))
        {
            url = shortcutDef.Url;
            title = shortcutDef.Title;
            endIdx = closeBracketIdx + 1;
            return true;
        }

        return false;
    }

    private static int FindMatchingBracket(string text, int openIdx)
    {
        int depth = 0;
        int i = openIdx;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }
            if (c == '`')
            {
                int ticks = CountRun(text, i, '`');
                int closeTick = FindClosingBackticks(text, i + ticks, ticks);
                if (closeTick >= 0)
                {
                    i = closeTick + ticks;
                    continue;
                }
            }
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0) return i;
            }
            i++;
        }
        return -1;
    }

    private static bool TryParseLinkDestinationAndTitle(
        string text,
        int openParenIdx,
        out string url,
        out string? title,
        out int endIdx)
    {
        url = string.Empty;
        title = null;
        endIdx = openParenIdx;

        int i = openParenIdx + 1;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i >= text.Length) return false;

        // Angle-bracketed destination <...>
        if (text[i] == '<')
        {
            int gt = text.IndexOf('>', i + 1);
            if (gt < 0) return false;
            url = text.Substring(i + 1, gt - i - 1);
            i = gt + 1;
        }
        else
        {
            int parenDepth = 0;
            int urlStart = i;
            while (i < text.Length)
            {
                char ch = text[i];
                if (ch == '\\' && i + 1 < text.Length)
                {
                    i += 2;
                    continue;
                }
                if (char.IsWhiteSpace(ch))
                    break;
                if (ch == '(')
                {
                    parenDepth++;
                }
                else if (ch == ')')
                {
                    if (parenDepth == 0) break;
                    parenDepth--;
                }
                i++;
            }
            url = text.Substring(urlStart, i - urlStart);
        }

        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;

        // Optional title "...", '...', or (...)
        if (i < text.Length && (text[i] == '"' || text[i] == '\'' || text[i] == '('))
        {
            char closeQuote = text[i] == '(' ? ')' : text[i];
            int tStart = i + 1;
            i++;
            while (i < text.Length && text[i] != closeQuote)
            {
                if (text[i] == '\\' && i + 1 < text.Length) i += 2;
                else i++;
            }
            if (i >= text.Length) return false;
            title = UnescapeText(text.Substring(tStart, i - tStart));
            i++;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        }

        if (i >= text.Length || text[i] != ')')
            return false;

        url = UnescapeText(url);
        endIdx = i + 1;
        return true;
    }

    private static bool TryParseHtmlBreak(string text, int start, out int endIdx)
    {
        endIdx = start;
        var span = text.AsSpan(start);
        if (span.StartsWith("<br>", StringComparison.OrdinalIgnoreCase))
        {
            endIdx = start + 4;
            return true;
        }
        if (span.StartsWith("<br/>", StringComparison.OrdinalIgnoreCase))
        {
            endIdx = start + 5;
            return true;
        }
        if (span.StartsWith("<br />", StringComparison.OrdinalIgnoreCase))
        {
            endIdx = start + 6;
            return true;
        }
        return false;
    }

    private static bool TryParseKbd(string text, int start, out string keyText, out int endIdx)
    {
        keyText = string.Empty;
        endIdx = start;
        if (!text.AsSpan(start).StartsWith("<kbd>", StringComparison.OrdinalIgnoreCase))
            return false;

        int close = text.IndexOf("</kbd>", start + 5, StringComparison.OrdinalIgnoreCase);
        if (close < 0)
            return false;

        keyText = text.Substring(start + 5, close - (start + 5));
        endIdx = close + 6;
        return true;
    }

    private static bool TryParseAngleAutolink(string text, int start, out string url, out string display, out int endIdx)
    {
        url = string.Empty;
        display = string.Empty;
        endIdx = start;

        int gt = text.IndexOf('>', start + 1);
        if (gt < 0) return false;

        var inner = text.Substring(start + 1, gt - start - 1);
        if (inner.Contains(' ') || inner.Contains('<')) return false;

        if (inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = inner;
            display = inner;
            endIdx = gt + 1;
            return true;
        }

        int atIdx = inner.IndexOf('@');
        if (atIdx > 0 && atIdx < inner.Length - 1 && inner.IndexOf('.', atIdx) > atIdx + 1)
        {
            url = "mailto:" + inner;
            display = inner;
            endIdx = gt + 1;
            return true;
        }

        return false;
    }

    private static bool TryParseBareUrl(string text, int start, out string url, out int endIdx)
    {
        url = string.Empty;
        endIdx = start;

        if (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '/' or '=' or '"'))
            return false;

        var span = text.AsSpan(start);
        if (!span.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !span.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return false;

        int i = start;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not '<' and not '>')
            i++;

        var raw = text.Substring(start, i - start);
        while (raw.Length > 0 && raw[^1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"')
        {
            raw = raw[..^1];
        }

        // Balance trailing ')'
        while (raw.EndsWith(')'))
        {
            int opens = raw.Count(ch => ch == '(');
            int closes = raw.Count(ch => ch == ')');
            if (closes > opens)
                raw = raw[..^1];
            else
                break;
        }

        if (raw.Length <= "https://".Length)
            return false;

        url = raw;
        endIdx = start + raw.Length;
        return true;
    }

    private static bool TryDecodeEntityAt(string text, int start, out string decoded, out int endIdx)
    {
        decoded = string.Empty;
        endIdx = start;

        int semi = text.IndexOf(';', start + 1);
        if (semi < 0 || semi - start > 12)
            return false;

        var entity = text.Substring(start, semi - start + 1);
        var result = WebUtility.HtmlDecode(entity);
        if (result == entity)
            return false;

        decoded = result;
        endIdx = semi + 1;
        return true;
    }

    private static string DecodeEntities(string value) => WebUtility.HtmlDecode(value);

    private static int FindClosingBackticks(string text, int start, int tickCount)
    {
        int i = start;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                int count = CountRun(text, i, '`');
                if (count == tickCount)
                    return i;
                i += count;
                continue;
            }
            i++;
        }
        return -1;
    }

    private static string NormalizeCodeSpan(string raw)
    {
        var s = raw.Replace('\n', ' ');
        if (s.Length >= 2 && s[0] == ' ' && s[^1] == ' ' && s.Any(c => c != ' '))
        {
            return s[1..^1];
        }
        return s;
    }

    private static int CountRun(string text, int start, char ch)
    {
        int i = start;
        while (i < text.Length && text[i] == ch) i++;
        return i - start;
    }

    private static bool TryMatchFenceOpen(string line, out char fenceChar, out int fenceLen, out string lang)
    {
        fenceChar = '\0';
        fenceLen = 0;
        lang = string.Empty;

        var m = FenceStartRegex.Match(line);
        if (!m.Success) return false;

        var fence = m.Groups[1].Value;
        var info = m.Groups[2].Value.Trim();
        if (fence[0] == '`' && info.Contains('`')) return false;

        fenceChar = fence[0];
        fenceLen = fence.Length;
        int spaceIdx = info.IndexOfAny([' ', '\t']);
        lang = spaceIdx >= 0 ? info[..spaceIdx] : info;
        return true;
    }

    private static bool IsFenceClose(string line, char fenceChar, int minLen)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < minLen) return false;
        int leading = CountLeadingSpaces(line);
        if (leading > 3) return false;
        foreach (char c in trimmed)
        {
            if (c != fenceChar) return false;
        }
        return true;
    }

    private static bool IsThematicBreak(string line)
    {
        int leading = CountLeadingSpaces(line);
        if (leading > 3) return false;

        char marker = '\0';
        int count = 0;
        foreach (char c in line)
        {
            if (c is ' ' or '\t') continue;
            if (c is '-' or '*' or '_')
            {
                if (marker == '\0') marker = c;
                else if (marker != c) return false;
                count++;
            }
            else
            {
                return false;
            }
        }
        return count >= 3;
    }

    private static bool IsValidAtxHeading(string line, Match match)
    {
        // Either empty heading or space/tab after '#'
        var hashes = match.Groups[1].Value;
        int idx = line.IndexOf(hashes, StringComparison.Ordinal) + hashes.Length;
        return idx >= line.Length || line[idx] is ' ' or '\t';
    }

    private static string StripTrailingHashes(string content)
    {
        if (string.IsNullOrEmpty(content)) return content;
        int end = content.Length;
        while (end > 0 && content[end - 1] == '#') end--;
        if (end == 0) return string.Empty;
        if (end < content.Length && content[end - 1] is ' ' or '\t')
            return content[..end].TrimEnd();
        return content;
    }

    private static bool IsIndentedCodeLine(string line)
    {
        if (line.Length == 0) return false;
        if (line[0] == '\t') return true;
        return CountLeadingSpaces(line) >= 4;
    }

    private static string StripCodeIndent(string line)
    {
        if (line.Length > 0 && line[0] == '\t') return line[1..];
        int remove = Math.Min(4, CountLeadingSpaces(line));
        return line[remove..];
    }

    private static bool IsBlockQuoteLine(string line)
    {
        int i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        return i < line.Length && line[i] == '>';
    }

    private static string StripBlockQuoteMarker(string line)
    {
        int i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        if (i < line.Length && line[i] == '>')
        {
            i++;
            if (i < line.Length && line[i] == ' ') i++;
        }
        return line[i..];
    }

    private static bool TryMatchListMarker(
        string line,
        out bool isOrdered,
        out int startNum,
        out int contentIndent,
        out string content)
    {
        isOrdered = false;
        startNum = 1;
        contentIndent = 0;
        content = string.Empty;

        if (IsThematicBreak(line)) return false;

        var uo = UnorderedListMarkerRegex.Match(line);
        if (uo.Success)
        {
            isOrdered = false;
            content = uo.Groups[2].Value;
            contentIndent = line.Length - content.Length;
            return true;
        }

        var ord = OrderedListMarkerRegex.Match(line);
        if (ord.Success && int.TryParse(ord.Groups[1].Value, out int num))
        {
            isOrdered = true;
            startNum = num;
            content = ord.Groups[3].Value;
            contentIndent = line.Length - content.Length;
            return true;
        }

        return false;
    }

    private static bool StartsNewBlock(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return true;
        if (IsThematicBreak(line)) return true;
        if (TryMatchFenceOpen(line, out _, out _, out _)) return true;
        var atx = AtxHeadingRegex.Match(line);
        if (atx.Success && IsValidAtxHeading(line, atx)) return true;
        if (IsBlockQuoteLine(line)) return true;
        if (TryMatchListMarker(line, out _, out _, out _, out _)) return true;
        return false;
    }

    private static bool StartsNonTableBlock(string line)
    {
        if (IsThematicBreak(line)) return true;
        if (TryMatchFenceOpen(line, out _, out _, out _)) return true;
        var atx = AtxHeadingRegex.Match(line);
        if (atx.Success && IsValidAtxHeading(line, atx)) return true;
        if (IsBlockQuoteLine(line)) return true;
        return false;
    }

    private static bool TryParseTableAlignmentRow(string line, out List<TableAlignment> alignments)
    {
        alignments = [];
        if (!line.Contains('|')) return false;

        var cells = SplitTableRow(line);
        if (cells.Count == 0) return false;

        foreach (var rawCell in cells)
        {
            var cell = rawCell.Trim();
            if (cell.Length == 0) return false;

            bool leftColon = cell.StartsWith(':');
            bool rightColon = cell.EndsWith(':');
            var dashes = cell.Trim(':');
            if (dashes.Length == 0 || dashes.Any(ch => ch != '-'))
                return false;

            alignments.Add((leftColon, rightColon) switch
            {
                (true, true) => TableAlignment.Center,
                (true, false) => TableAlignment.Left,
                (false, true) => TableAlignment.Right,
                _ => TableAlignment.None
            });
        }

        return alignments.Count > 0;
    }

    /// <summary>
    /// Splits a GFM table row by unescaped '|' outside backtick code spans.
    /// </summary>
    public static List<string> SplitTableRow(string line)
    {
        var cells = new List<string>();
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            trimmed = trimmed[..^1];

        var current = new StringBuilder();
        int i = 0;
        int codeTicks = 0;

        while (i < trimmed.Length)
        {
            char c = trimmed[i];

            if (c == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i += 2;
                continue;
            }

            if (c == '`')
            {
                int run = CountRun(trimmed, i, '`');
                if (codeTicks == 0) codeTicks = run;
                else if (codeTicks == run) codeTicks = 0;
                current.Append('`', run);
                i += run;
                continue;
            }

            if (c == '|' && codeTicks == 0)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                i++;
                continue;
            }

            current.Append(c);
            i++;
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static List<string> NormalizeRowCells(List<string> raw, int colCount)
    {
        var cells = new List<string>(colCount);
        for (int i = 0; i < colCount; i++)
        {
            cells.Add(i < raw.Count ? raw[i] : string.Empty);
        }
        return cells;
    }

    public static string ExtractPlainText(IEnumerable<InlineNode> inlines)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                    sb.Append(t.Text);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case CodeInline c:
                    sb.Append(c.Code);
                    break;
                case KeyboardInline k:
                    sb.Append(k.KeyText);
                    break;
                case StrongInline s:
                    sb.Append(ExtractPlainText(s.Children));
                    break;
                case EmphasisInline e:
                    sb.Append(ExtractPlainText(e.Children));
                    break;
                case StrikethroughInline st:
                    sb.Append(ExtractPlainText(st.Children));
                    break;
                case LinkInline l:
                    sb.Append(ExtractPlainText(l.Children));
                    break;
                case ImageInline img:
                    sb.Append(img.AltText);
                    break;
            }
        }
        return sb.ToString();
    }

    private string GenerateUniqueSlug(string plainHeading)
    {
        var sb = new StringBuilder();
        foreach (char ch in plainHeading.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (ch is ' ' or '-' or '_') sb.Append('-');
        }

        var slug = sb.ToString();
        if (string.IsNullOrEmpty(slug)) slug = "section";

        if (_slugCounts.TryGetValue(slug, out int count))
        {
            count++;
            _slugCounts[slug] = count;
            return $"{slug}-{count}";
        }

        _slugCounts[slug] = 0;
        return slug;
    }

    private static string NormalizeLinkLabel(string label)
    {
        return Regex.Replace(label.Trim(), @"\s+", " ").ToLowerInvariant();
    }

    private static string UnescapeText(string text)
    {
        if (!text.Contains('\\')) return text;
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && IsAsciiPunctuation(text[i + 1]))
            {
                sb.Append(text[++i]);
            }
            else
            {
                sb.Append(text[i]);
            }
        }
        return sb.ToString();
    }

    private static bool IsAsciiPunctuation(char c) =>
        c is '!' or '"' or '#' or '$' or '%' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or '-' or '.' or '/'
          or ':' or ';' or '<' or '=' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '_' or '`' or '{' or '|' or '}' or '~';

    private static int CountLeadingSpaces(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        return i;
    }

    private static string StripIndent(string line, int count)
    {
        int i = 0;
        while (i < line.Length && i < count && line[i] == ' ') i++;
        return line[i..];
    }
}
