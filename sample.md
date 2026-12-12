# MdReader Formatting Showcase

Welcome to **MdReader** — a lightweight native WPF viewer for *GitHub-Flavored Markdown*.
Jump to [Code Highlighting](#syntax-highlighting), [GFM Tables](#gfm-tables), or [GitHub Alerts](#github-alerts).

---

## Inline Formatting & Links

- **Bold text** (`**bold**`), *italic text* (`*italic*`), ***bold & italic***, and ~~strikethrough~~
- Intraword underscores stay literal: `snake_case_identifier` and foo_bar_baz
- Inline code spans: `var x = list[0];` and multi-backtick `` `escaped` ticks ``
- Keyboard shortcuts: Press <kbd>Ctrl</kbd> + <kbd>O</kbd> to open or <kbd>Ctrl</kbd> + <kbd>F</kbd> to search
- Reference links: see [GFM Spec][gfm] or relative link to [README](README.md)

[gfm]: https://github.github.com/gfm/ "GitHub Flavored Markdown Specification"

## Lists & Task Lists

1. First ordered item
   - Nested bullet point
   - Second nested bullet with `inline code`
2. Second ordered item

### Release Checklist

- [x] Zero external NuGet dependencies
- [x] Single-pass syntax highlighter
- [ ] Optional custom theme presets

## GFM Tables

| Language | Sample Expression | Alignment | Support |
| :--- | :--- | :---: | ---: |
| C# | `a \| b` bitwise OR | Left / Center | 100% |
| Python | `x ** 2` exponent | Center | 100% |
| JSON | `"enabled": true` | Right | 100% |

## GitHub Alerts

> [!NOTE]
> Anchor links like `#gfm-tables` scroll smoothly inside the current document.

> [!TIP]
> Edit any opened `.md` file externally — MdReader reloads automatically while keeping your scroll position.

> [!WARNING]
> Standard blockquote nesting also works cleanly alongside alert callouts.

## Syntax Highlighting

### C#

```csharp
using System;
using System.Collections.Generic;

namespace Demo;

public sealed class Greeter
{
    public static void Main(string[] args)
    {
        var items = new List<string> { "alpha", "beta" };
        // Print each entry
        foreach (var item in items)
        {
            Console.WriteLine($"Item: {item}");
        }
    }
}
```

### Python

```python
def fibonacci(n: int) -> list[int]:
    """Return the first n Fibonacci numbers."""
    seq = [0, 1]
    for _ in range(2, n):
        seq.append(seq[-1] + seq[-2])
    return seq[:n]
```

### JavaScript / TypeScript

```javascript
async function fetchConfig(url) {
  const response = await fetch(url);
  if (!response.ok) {
    throw new Error(`HTTP ${response.status}`);
  }
  return await response.json();
}
```

### JSON

```json
{
  "name": "MdReader",
  "version": 1.0,
  "native": true,
  "features": ["GFM", "SyntaxHighlighting", "LiveReload"]
}
```

### SQL

```sql
SELECT id, title, updated_at
FROM documents
WHERE is_archived = FALSE
ORDER BY updated_at DESC
LIMIT 25;
```

### Diff

```diff
@@ -1,4 +1,4 @@
-const mode = "plain";
+const mode = "formatted";
 console.log(mode);
```

## Blockquotes

> Markdown is a lightweight markup language with plain-text-formatting syntax, created in 2004 by John Gruber with Aaron Swartz.
>
>> Markdown is often used to format readme files, for writing messages in online discussion forums, and to create rich text using a plain text editor.

