<img src="Assets/app.png" width="88" alt="MD Reader Lite Icon" />

# MD Reader Lite (MdReader)

A lightweight native Windows desktop Markdown viewer and editor built with C# and WPF (`.NET 9`, zero external NuGet dependencies).

## Features

- **GitHub-Flavored Markdown (GFM)**: ATX & Setext headings, bold/italic/strikethrough, `<kbd>` badges, pipe tables with column alignment, task lists (`[ ]` / `[x]`), nested lists, blockquotes, and GitHub Alerts (`[!NOTE]`, `[!TIP]`, `[!IMPORTANT]`, `[!WARNING]`, `[!CAUTION]`).
- **Syntax Highlighting**: Fast single-pass highlighting for C#, Python, JavaScript/TypeScript, JSON, HTML/XML/XAML, CSS, YAML, SQL, Bash/PowerShell, and Diff, with a one-click **Copy** button on every code block.
- **Edit & Live Split Mode**: Switch cleanly between **`Read` | `Split` | `Edit`** (`Ctrl+E`) with a debounced live side-by-side preview, formatting toolbar (`Ctrl+B`, `Ctrl+I`, `Ctrl+K`, headings, lists, tasks, quotes, code blocks), smart list/quote `Enter` continuation, `Tab`/`Shift+Tab` indentation, inline editor search (`Ctrl+F`), and `New` / `Save` / `Save As` (`Ctrl+N`, `Ctrl+S`, `Ctrl+Shift+S`) with unsaved-changes protection.
- **Reader Ergonomics**: Collapsible **Outline** sidebar (`Ctrl+Shift+O`), native `Ctrl+F` search, zoom (`Ctrl++` / `Ctrl+-` / `Ctrl+0` / `Ctrl+Wheel`), `#anchor` and relative `.md` link navigation with **Back** history (`Alt+Left`), drag-and-drop file opening, and live auto-reload when the active file changes on disk.

## Build & Run

```powershell
dotnet build -c Release
.\bin\Release\net9.0-windows\MdReader.exe .\sample.md
```

Or launch `MdReader.exe` with no arguments and drag any `.md` file onto the window.

## Headless Verification

```powershell
.\bin\Release\net9.0-windows\MdReader.exe --verify .\sample.md
```
