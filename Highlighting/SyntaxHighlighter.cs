using System.Text;
using System.Windows;
using System.Windows.Media;

namespace MdReader.Highlighting;

public enum TokenKind
{
    Plain,
    Keyword,
    TypeName,
    String,
    Comment,
    Number,
    Function,
    Property,
    Tag,
    Attribute,
    Operator,
    DiffAdd,
    DiffRemove,
    DiffHunk
}

public readonly record struct HighlightToken(string Text, TokenKind Kind);

public static class SyntaxHighlighter
{
    public static readonly Brush PlainBrush = FreezeBrush(0x1F, 0x23, 0x28);
    public static readonly Brush KeywordBrush = FreezeBrush(0xCF, 0x22, 0x2E);
    public static readonly Brush TypeBrush = FreezeBrush(0x95, 0x38, 0x00);
    public static readonly Brush StringBrush = FreezeBrush(0x0A, 0x30, 0x69);
    public static readonly Brush CommentBrush = FreezeBrush(0x6E, 0x77, 0x81);
    public static readonly Brush NumberBrush = FreezeBrush(0x05, 0x50, 0xAE);
    public static readonly Brush FunctionBrush = FreezeBrush(0x82, 0x50, 0xDF);
    public static readonly Brush PropertyBrush = FreezeBrush(0x05, 0x50, 0xAE);
    public static readonly Brush TagBrush = FreezeBrush(0x11, 0x63, 0x29);
    public static readonly Brush AttributeBrush = FreezeBrush(0x05, 0x50, 0xAE);
    public static readonly Brush DiffAddFg = FreezeBrush(0x11, 0x63, 0x29);
    public static readonly Brush DiffAddBg = FreezeBrush(0xDA, 0xFB, 0xE1);
    public static readonly Brush DiffRemoveFg = FreezeBrush(0xCF, 0x22, 0x2E);
    public static readonly Brush DiffRemoveBg = FreezeBrush(0xFF, 0xEB, 0xE9);
    public static readonly Brush DiffHunkFg = FreezeBrush(0x82, 0x50, 0xDF);
    public static readonly Brush DiffHunkBg = FreezeBrush(0xED, 0xE7, 0xFF);

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public static (Brush Foreground, Brush? Background, bool IsItalic) GetStyle(TokenKind kind) => kind switch
    {
        TokenKind.Keyword => (KeywordBrush, null, false),
        TokenKind.TypeName => (TypeBrush, null, false),
        TokenKind.String => (StringBrush, null, false),
        TokenKind.Comment => (CommentBrush, null, true),
        TokenKind.Number => (NumberBrush, null, false),
        TokenKind.Function => (FunctionBrush, null, false),
        TokenKind.Property => (PropertyBrush, null, false),
        TokenKind.Tag => (TagBrush, null, false),
        TokenKind.Attribute => (AttributeBrush, null, false),
        TokenKind.DiffAdd => (DiffAddFg, DiffAddBg, false),
        TokenKind.DiffRemove => (DiffRemoveFg, DiffRemoveBg, false),
        TokenKind.DiffHunk => (DiffHunkFg, DiffHunkBg, false),
        _ => (PlainBrush, null, false)
    };

    public static List<List<HighlightToken>> HighlightLines(string code, string language)
    {
        var expanded = ExpandTabs(code ?? string.Empty);
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();

        List<HighlightToken> flatTokens = lang switch
        {
            "json" or "jsonc" => TokenizeJson(expanded),
            "html" or "htm" or "xml" or "xaml" or "svg" => TokenizeMarkup(expanded),
            "css" or "scss" => TokenizeCss(expanded),
            "yaml" or "yml" => TokenizeYaml(expanded),
            "diff" or "patch" => TokenizeDiff(expanded),
            "python" or "py" => TokenizeCLike(expanded, PythonConfig),
            "bash" or "sh" or "zsh" or "shell" or "powershell" or "ps1" => TokenizeCLike(expanded, ShellConfig),
            "sql" => TokenizeCLike(expanded, SqlConfig),
            "javascript" or "js" or "typescript" or "ts" or "jsx" or "tsx" => TokenizeCLike(expanded, JsConfig),
            "csharp" or "cs" or "c#" => TokenizeCLike(expanded, CSharpConfig),
            "c" or "cpp" or "c++" or "h" or "hpp" or "java" or "go" or "rust" or "rs" => TokenizeCLike(expanded, GeneralCLikeConfig),
            "" => [new HighlightToken(expanded, TokenKind.Plain)],
            _ => TokenizeCLike(expanded, GeneralCLikeConfig)
        };

        return SplitAndCoalesceByLine(flatTokens);
    }

    private static string ExpandTabs(string input)
    {
        if (!input.Contains('\t')) return input;
        return input.Replace("\t", "    ", StringComparison.Ordinal);
    }

    private static List<List<HighlightToken>> SplitAndCoalesceByLine(List<HighlightToken> tokens)
    {
        var lines = new List<List<HighlightToken>> { new() };

        void AddTokenToCurrentLine(string text, TokenKind kind)
        {
            if (text.Length == 0) return;
            var currentLine = lines[^1];
            if (currentLine.Count > 0 && currentLine[^1].Kind == kind)
            {
                currentLine[^1] = new HighlightToken(currentLine[^1].Text + text, kind);
            }
            else
            {
                currentLine.Add(new HighlightToken(text, kind));
            }
        }

        foreach (var token in tokens)
        {
            var text = token.Text;
            int start = 0;
            while (start <= text.Length)
            {
                int nl = text.IndexOf('\n', start);
                if (nl < 0)
                {
                    if (start < text.Length)
                        AddTokenToCurrentLine(text[start..], token.Kind);
                    break;
                }

                if (nl > start)
                    AddTokenToCurrentLine(text[start..nl], token.Kind);

                lines.Add(new List<HighlightToken>());
                start = nl + 1;
                if (start == text.Length) break;
            }
        }

        return lines;
    }

    private sealed record LanguageConfig(
        HashSet<string> Keywords,
        HashSet<string> Types,
        bool HasSlashComments,
        bool HasHashComments,
        bool HasDashDashComments,
        bool HasBlockComments,
        bool HasBacktickStrings,
        bool CaseInsensitiveKeywords);

    private static readonly LanguageConfig CSharpConfig = new(
        Keywords: new(StringComparer.Ordinal)
        {
            "abstract", "as", "async", "await", "base", "break", "case", "catch", "checked",
            "class", "const", "continue", "default", "delegate", "do", "else", "enum", "event",
            "explicit", "extern", "false", "finally", "fixed", "for", "foreach", "goto", "if",
            "implicit", "in", "init", "interface", "internal", "is", "lock", "namespace", "new",
            "null", "object", "operator", "out", "override", "params", "private", "protected",
            "public", "readonly", "record", "ref", "required", "return", "sealed", "sizeof",
            "stackalloc", "static", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "unchecked", "unsafe", "using", "var", "virtual", "void", "volatile", "while", "with", "yield"
        },
        Types: new(StringComparer.Ordinal)
        {
            "bool", "byte", "char", "decimal", "double", "float", "int", "long", "nint", "nuint",
            "sbyte", "short", "string", "uint", "ulong", "ushort", "Task", "ValueTask", "List",
            "Dictionary", "IEnumerable", "Console", "StringBuilder", "FlowDocument", "MarkdownParser"
        },
        HasSlashComments: true,
        HasHashComments: false,
        HasDashDashComments: false,
        HasBlockComments: true,
        HasBacktickStrings: false,
        CaseInsensitiveKeywords: false);

    private static readonly LanguageConfig JsConfig = new(
        Keywords: new(StringComparer.Ordinal)
        {
            "as", "async", "await", "break", "case", "catch", "class", "const", "continue",
            "debugger", "default", "delete", "do", "else", "enum", "export", "extends", "false",
            "finally", "for", "from", "function", "if", "implements", "import", "in", "instanceof",
            "interface", "let", "new", "null", "of", "package", "private", "protected", "public",
            "return", "static", "super", "switch", "this", "throw", "true", "try", "type", "typeof",
            "undefined", "var", "void", "while", "with", "yield"
        },
        Types: new(StringComparer.Ordinal)
        {
            "Array", "Boolean", "Date", "Error", "Map", "Number", "Object", "Promise", "RegExp",
            "Set", "String", "Symbol", "any", "boolean", "never", "number", "string", "unknown", "console"
        },
        HasSlashComments: true,
        HasHashComments: false,
        HasDashDashComments: false,
        HasBlockComments: true,
        HasBacktickStrings: true,
        CaseInsensitiveKeywords: false);

    private static readonly LanguageConfig PythonConfig = new(
        Keywords: new(StringComparer.Ordinal)
        {
            "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
            "elif", "else", "except", "False", "finally", "for", "from", "global", "if", "import",
            "in", "is", "lambda", "None", "nonlocal", "not", "or", "pass", "raise", "return",
            "True", "try", "while", "with", "yield", "match", "case"
        },
        Types: new(StringComparer.Ordinal)
        {
            "bool", "bytes", "dict", "float", "frozenset", "int", "list", "object", "set", "str",
            "tuple", "type", "print", "len", "range", "self", "cls"
        },
        HasSlashComments: false,
        HasHashComments: true,
        HasDashDashComments: false,
        HasBlockComments: false,
        HasBacktickStrings: false,
        CaseInsensitiveKeywords: false);

    private static readonly LanguageConfig ShellConfig = new(
        Keywords: new(StringComparer.OrdinalIgnoreCase)
        {
            "if", "then", "else", "elif", "fi", "for", "while", "do", "done", "case", "esac",
            "function", "return", "in", "export", "local", "echo", "exit", "cd", "git", "dotnet",
            "param", "foreach", "switch", "break", "continue", "try", "catch", "finally", "throw",
            "$true", "$false", "$null"
        },
        Types: new(StringComparer.OrdinalIgnoreCase)
        {
            "Get-ChildItem", "Select-Object", "Where-Object", "Write-Host", "Set-Location"
        },
        HasSlashComments: false,
        HasHashComments: true,
        HasDashDashComments: false,
        HasBlockComments: false,
        HasBacktickStrings: true,
        CaseInsensitiveKeywords: true);

    private static readonly LanguageConfig SqlConfig = new(
        Keywords: new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE",
            "CREATE", "ALTER", "DROP", "TABLE", "INDEX", "VIEW", "JOIN", "INNER", "LEFT", "RIGHT",
            "OUTER", "ON", "AS", "AND", "OR", "NOT", "NULL", "IS", "IN", "EXISTS", "BETWEEN",
            "LIKE", "ORDER", "BY", "GROUP", "HAVING", "LIMIT", "OFFSET", "DISTINCT", "UNION",
            "CASE", "WHEN", "THEN", "ELSE", "END", "PRIMARY", "KEY", "FOREIGN", "REFERENCES",
            "ASC", "DESC", "TRUE", "FALSE", "COUNT", "SUM", "AVG", "MIN", "MAX"
        },
        Types: new(StringComparer.OrdinalIgnoreCase)
        {
            "INT", "INTEGER", "BIGINT", "SMALLINT", "VARCHAR", "NVARCHAR", "TEXT", "CHAR",
            "BOOLEAN", "BIT", "DATE", "DATETIME", "TIMESTAMP", "DECIMAL", "FLOAT", "UUID"
        },
        HasSlashComments: false,
        HasHashComments: false,
        HasDashDashComments: true,
        HasBlockComments: true,
        HasBacktickStrings: true,
        CaseInsensitiveKeywords: true);

    private static readonly LanguageConfig GeneralCLikeConfig = new(
        Keywords: new(StringComparer.Ordinal)
        {
            "auto", "break", "case", "catch", "class", "const", "continue", "default", "defer",
            "do", "else", "enum", "export", "extern", "false", "final", "fn", "for", "func",
            "go", "if", "impl", "import", "in", "interface", "let", "loop", "match", "mod", "mut",
            "namespace", "new", "nil", "null", "package", "private", "protected", "pub", "public",
            "return", "self", "sizeof", "static", "struct", "super", "switch", "template", "this",
            "throw", "trait", "true", "try", "type", "typedef", "use", "using", "var", "virtual",
            "void", "volatile", "while"
        },
        Types: new(StringComparer.Ordinal)
        {
            "bool", "byte", "char", "double", "f32", "f64", "float", "i32", "i64", "int",
            "long", "short", "size_t", "str", "string", "String", "u32", "u64", "usize", "Vec"
        },
        HasSlashComments: true,
        HasHashComments: false,
        HasDashDashComments: false,
        HasBlockComments: true,
        HasBacktickStrings: true,
        CaseInsensitiveKeywords: false);

    private static List<HighlightToken> TokenizeCLike(string code, LanguageConfig cfg)
    {
        var tokens = new List<HighlightToken>();
        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            char c = code[i];

            // Line comment //
            if (cfg.HasSlashComments && c == '/' && i + 1 < len && code[i + 1] == '/')
            {
                int end = ScanToLineEnd(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            // Line comment #
            if (cfg.HasHashComments && c == '#')
            {
                int end = ScanToLineEnd(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            // Line comment --
            if (cfg.HasDashDashComments && c == '-' && i + 1 < len && code[i + 1] == '-')
            {
                int end = ScanToLineEnd(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            // Block comment /* ... */
            if (cfg.HasBlockComments && c == '/' && i + 1 < len && code[i + 1] == '*')
            {
                int close = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = close >= 0 ? close + 2 : len;
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            // Triple-quoted Python strings
            if (cfg.HasHashComments && (c == '"' || c == '\'') &&
                i + 2 < len && code[i + 1] == c && code[i + 2] == c)
            {
                string delim = new(c, 3);
                int close = code.IndexOf(delim, i + 3, StringComparison.Ordinal);
                int end = close >= 0 ? close + 3 : len;
                tokens.Add(new HighlightToken(code[i..end], TokenKind.String));
                i = end;
                continue;
            }

            // Quoted string / char / backtick literal
            if (c == '"' || c == '\'' || (cfg.HasBacktickStrings && c == '`'))
            {
                int end = ScanQuoted(code, i, c, allowMultiline: c == '`');
                tokens.Add(new HighlightToken(code[i..end], TokenKind.String));
                i = end;
                continue;
            }

            // C# preprocessor directive at line start
            if (!cfg.HasHashComments && c == '#' && IsLineStart(code, i))
            {
                int end = ScanToLineEnd(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Keyword));
                i = end;
                continue;
            }

            // Number
            if (char.IsDigit(c) && (i == 0 || !IsIdentChar(code[i - 1])))
            {
                int end = ScanNumber(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Number));
                i = end;
                continue;
            }

            // Identifier / keyword / type / function call
            if (IsIdentStart(c) || (cfg.CaseInsensitiveKeywords && c == '$'))
            {
                int start = i;
                i++;
                while (i < len && (IsIdentChar(code[i]) || (cfg.CaseInsensitiveKeywords && code[i] == '-')))
                    i++;

                var word = code[start..i];
                TokenKind kind = TokenKind.Plain;

                if (cfg.Keywords.Contains(word))
                {
                    kind = TokenKind.Keyword;
                }
                else if (cfg.Types.Contains(word))
                {
                    kind = TokenKind.TypeName;
                }
                else if (i < len && code[i] == '(')
                {
                    kind = TokenKind.Function;
                }
                else if (word.Length > 1 && char.IsUpper(word[0]) && word.Any(char.IsLower))
                {
                    kind = TokenKind.TypeName;
                }

                tokens.Add(new HighlightToken(word, kind));
                continue;
            }

            // Whitespace or punctuation
            int pStart = i;
            i++;
            while (i < len && !IsTokenBoundary(code[i])) i++;
            tokens.Add(new HighlightToken(code[pStart..i], TokenKind.Plain));
        }

        return tokens;
    }

    private static List<HighlightToken> TokenizeJson(string code)
    {
        var tokens = new List<HighlightToken>();
        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            char c = code[i];

            if (c == '/' && i + 1 < len && code[i + 1] == '/')
            {
                int end = ScanToLineEnd(code, i);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            if (c == '/' && i + 1 < len && code[i + 1] == '*')
            {
                int close = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = close >= 0 ? close + 2 : len;
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            if (c == '"')
            {
                int end = ScanQuoted(code, i, '"', allowMultiline: false);
                int lookahead = end;
                while (lookahead < len && code[lookahead] is ' ' or '\t') lookahead++;
                bool isPropertyKey = lookahead < len && code[lookahead] == ':';
                tokens.Add(new HighlightToken(code[i..end], isPropertyKey ? TokenKind.Property : TokenKind.String));
                i = end;
                continue;
            }

            if (char.IsDigit(c) || (c == '-' && i + 1 < len && char.IsDigit(code[i + 1])))
            {
                int start = i;
                if (c == '-') i++;
                int end = ScanNumber(code, i);
                tokens.Add(new HighlightToken(code[start..end], TokenKind.Number));
                i = end;
                continue;
            }

            if (char.IsLetter(c))
            {
                int start = i;
                while (i < len && char.IsLetter(code[i])) i++;
                var word = code[start..i];
                var kind = word is "true" or "false" or "null" ? TokenKind.Keyword : TokenKind.Plain;
                tokens.Add(new HighlightToken(word, kind));
                continue;
            }

            tokens.Add(new HighlightToken(code[i].ToString(), TokenKind.Plain));
            i++;
        }

        return tokens;
    }

    private static List<HighlightToken> TokenizeMarkup(string code)
    {
        var tokens = new List<HighlightToken>();
        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            if (code[i] == '<')
            {
                if (i + 3 < len && code.AsSpan(i, 4).SequenceEqual("<!--"))
                {
                    int close = code.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    int end = close >= 0 ? close + 3 : len;
                    tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                    i = end;
                    continue;
                }

                // Tag open '<' or '</'
                int tagStart = i;
                i++;
                if (i < len && code[i] is '/' or '!' or '?') i++;
                tokens.Add(new HighlightToken(code[tagStart..i], TokenKind.Plain));

                // Tag name
                int nameStart = i;
                while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] is '-' or '_' or ':' or '.')) i++;
                if (i > nameStart)
                    tokens.Add(new HighlightToken(code[nameStart..i], TokenKind.Tag));

                // Attributes until '>'
                while (i < len && code[i] != '>')
                {
                    char ch = code[i];
                    if (ch is '"' or '\'')
                    {
                        int qEnd = ScanQuoted(code, i, ch, allowMultiline: true);
                        tokens.Add(new HighlightToken(code[i..qEnd], TokenKind.String));
                        i = qEnd;
                    }
                    else if (char.IsLetter(ch) || ch == '_')
                    {
                        int attrStart = i;
                        while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] is '-' or '_' or ':' or '.')) i++;
                        tokens.Add(new HighlightToken(code[attrStart..i], TokenKind.Attribute));
                    }
                    else
                    {
                        tokens.Add(new HighlightToken(code[i].ToString(), TokenKind.Plain));
                        i++;
                    }
                }

                if (i < len && code[i] == '>')
                {
                    tokens.Add(new HighlightToken(">", TokenKind.Plain));
                    i++;
                }
                continue;
            }

            int textStart = i;
            while (i < len && code[i] != '<') i++;
            tokens.Add(new HighlightToken(code[textStart..i], TokenKind.Plain));
        }

        return tokens;
    }

    private static List<HighlightToken> TokenizeCss(string code)
    {
        var tokens = new List<HighlightToken>();
        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            char c = code[i];
            if (c == '/' && i + 1 < len && code[i + 1] == '*')
            {
                int close = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int end = close >= 0 ? close + 2 : len;
                tokens.Add(new HighlightToken(code[i..end], TokenKind.Comment));
                i = end;
                continue;
            }

            if (c is '"' or '\'')
            {
                int end = ScanQuoted(code, i, c, allowMultiline: false);
                tokens.Add(new HighlightToken(code[i..end], TokenKind.String));
                i = end;
                continue;
            }

            if (c == '#' && i + 1 < len && IsHexDigit(code[i + 1]))
            {
                int start = i;
                i++;
                while (i < len && IsHexDigit(code[i])) i++;
                tokens.Add(new HighlightToken(code[start..i], TokenKind.Number));
                continue;
            }

            if (char.IsDigit(c))
            {
                int start = i;
                while (i < len && (char.IsDigit(code[i]) || code[i] == '.' || char.IsLetter(code[i]) || code[i] == '%')) i++;
                tokens.Add(new HighlightToken(code[start..i], TokenKind.Number));
                continue;
            }

            if (char.IsLetter(c) || c == '-' || c == '.' || c == '@')
            {
                int start = i;
                i++;
                while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] is '-' or '_')) i++;
                var word = code[start..i];
                int lookahead = i;
                while (lookahead < len && code[lookahead] is ' ' or '\t') lookahead++;
                TokenKind kind = word.StartsWith('@') ? TokenKind.Keyword
                    : (lookahead < len && code[lookahead] == ':' ? TokenKind.Property : TokenKind.Tag);
                tokens.Add(new HighlightToken(word, kind));
                continue;
            }

            tokens.Add(new HighlightToken(code[i].ToString(), TokenKind.Plain));
            i++;
        }

        return tokens;
    }

    private static List<HighlightToken> TokenizeYaml(string code)
    {
        var tokens = new List<HighlightToken>();
        var lines = code.Split('\n');
        for (int idx = 0; idx < lines.Length; idx++)
        {
            var line = lines[idx];
            int i = 0;
            while (i < line.Length && line[i] == ' ') i++;
            if (i > 0) tokens.Add(new HighlightToken(line[..i], TokenKind.Plain));

            if (i < line.Length && line[i] == '#')
            {
                tokens.Add(new HighlightToken(line[i..], TokenKind.Comment));
            }
            else
            {
                if (i < line.Length && line[i] == '-' && (i + 1 == line.Length || line[i + 1] == ' '))
                {
                    tokens.Add(new HighlightToken("-", TokenKind.Keyword));
                    i++;
                    while (i < line.Length && line[i] == ' ')
                    {
                        tokens.Add(new HighlightToken(" ", TokenKind.Plain));
                        i++;
                    }
                }

                int colon = line.IndexOf(':', i);
                if (colon > i && (colon + 1 == line.Length || line[colon + 1] == ' '))
                {
                    tokens.Add(new HighlightToken(line[i..colon], TokenKind.Property));
                    tokens.Add(new HighlightToken(":", TokenKind.Plain));
                    var rest = line[(colon + 1)..];
                    int hashIdx = FindYamlComment(rest);
                    string val = hashIdx >= 0 ? rest[..hashIdx] : rest;
                    string comment = hashIdx >= 0 ? rest[hashIdx..] : string.Empty;

                    if (val.Length > 0)
                    {
                        var trimmedVal = val.Trim();
                        var kind = trimmedVal is "true" or "false" or "null" or "~"
                            ? TokenKind.Keyword
                            : (double.TryParse(trimmedVal, out _) ? TokenKind.Number : TokenKind.String);
                        tokens.Add(new HighlightToken(val, kind));
                    }
                    if (comment.Length > 0)
                        tokens.Add(new HighlightToken(comment, TokenKind.Comment));
                }
                else if (i < line.Length)
                {
                    tokens.Add(new HighlightToken(line[i..], TokenKind.Plain));
                }
            }

            if (idx < lines.Length - 1)
                tokens.Add(new HighlightToken("\n", TokenKind.Plain));
        }

        return tokens;
    }

    private static List<HighlightToken> TokenizeDiff(string code)
    {
        var tokens = new List<HighlightToken>();
        var lines = code.Split('\n');
        for (int idx = 0; idx < lines.Length; idx++)
        {
            var line = lines[idx];
            TokenKind kind = TokenKind.Plain;
            if (line.StartsWith("@@", StringComparison.Ordinal))
                kind = TokenKind.DiffHunk;
            else if (line.StartsWith("+", StringComparison.Ordinal) && !line.StartsWith("+++", StringComparison.Ordinal))
                kind = TokenKind.DiffAdd;
            else if (line.StartsWith("-", StringComparison.Ordinal) && !line.StartsWith("---", StringComparison.Ordinal))
                kind = TokenKind.DiffRemove;
            else if (line.StartsWith("diff ", StringComparison.Ordinal) ||
                     line.StartsWith("index ", StringComparison.Ordinal) ||
                     line.StartsWith("+++", StringComparison.Ordinal) ||
                     line.StartsWith("---", StringComparison.Ordinal))
                kind = TokenKind.Comment;

            tokens.Add(new HighlightToken(line, kind));
            if (idx < lines.Length - 1)
                tokens.Add(new HighlightToken("\n", TokenKind.Plain));
        }
        return tokens;
    }

    private static int FindYamlComment(string s)
    {
        bool inSingle = false, inDouble = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '#' && !inSingle && !inDouble && (i == 0 || s[i - 1] == ' '))
                return i;
        }
        return -1;
    }

    private static int ScanToLineEnd(string code, int start)
    {
        int nl = code.IndexOf('\n', start);
        return nl >= 0 ? nl : code.Length;
    }

    private static int ScanQuoted(string code, int start, char quote, bool allowMultiline)
    {
        int i = start + 1;
        while (i < code.Length)
        {
            char c = code[i];
            if (!allowMultiline && c == '\n') return i;
            if (c == '\\' && i + 1 < code.Length)
            {
                i += 2;
                continue;
            }
            if (c == quote) return i + 1;
            i++;
        }
        return code.Length;
    }

    private static int ScanNumber(string code, int start)
    {
        int i = start;
        if (i + 1 < code.Length && code[i] == '0' && code[i + 1] is 'x' or 'X')
        {
            i += 2;
            while (i < code.Length && (IsHexDigit(code[i]) || code[i] == '_')) i++;
            return i;
        }
        while (i < code.Length && (char.IsDigit(code[i]) || code[i] is '.' or '_' or 'e' or 'E' or 'f' or 'd' or 'L' or 'u'))
            i++;
        return i;
    }

    private static bool IsLineStart(string code, int idx)
    {
        int i = idx - 1;
        while (i >= 0 && code[i] is ' ' or '\t') i--;
        return i < 0 || code[i] == '\n';
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool IsHexDigit(char c) => char.IsDigit(c) || c is >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static bool IsTokenBoundary(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '"' or '\'' or '`' or '/' or '#' or '-' or '$';
}
