using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MdReader.Parsing;
using MdReader.Rendering;

namespace MdReader;

public enum ViewMode
{
    Read,
    Split,
    Edit
}

public partial class MainWindow : Window
{
    private const string WelcomeMarkdown = """
        # Welcome to MdReader

        A lightweight native **GitHub-Flavored Markdown** desktop viewer built with WPF.

        > [!TIP]
        > Drag and drop any `.md` or `.markdown` file onto this window, click **Open** (`Ctrl+O`), click **Split** (`Ctrl+E`) to edit with live preview, or click **Sample** for the formatting showcase.

        ## Features

        - **Clean GitHub Typography** — ClearType rendering with native text selection and `Ctrl+C` copying
        - **GitHub-Flavored Markdown** — Headings, nested lists, task lists, pipe tables, blockquotes, and GitHub alerts
        - **Syntax Highlighting** — Fast single-pass highlighting for C#, Python, JS/TS, JSON, HTML/XML, CSS, YAML, SQL, Shell, and Diff
        - **Edit & Live Split Mode** — Toggle between **Read**, **Split**, and **Edit** (`Ctrl+E`) with formatting toolbar, smart list continuation, and `Ctrl+S` saving
        - **Live Auto-Reload** — Watches the opened file and updates automatically when saved externally while preserving your scroll position
        - **Quick Navigation** — Click `#anchor` headings, follow relative `.md` links with **Back** history, or open the **Outline** sidebar

        ## Keyboard Shortcuts

        | Action | Shortcut | Notes |
        | :--- | :--- | :--- |
        | New file | <kbd>Ctrl</kbd> + <kbd>N</kbd> | Create a new Markdown document in Split mode |
        | Open file | <kbd>Ctrl</kbd> + <kbd>O</kbd> | Browse for `.md`, `.markdown`, or `.txt` |
        | Save / Save As | <kbd>Ctrl</kbd> + <kbd>S</kbd> / <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>S</kbd> | Save edits cleanly as UTF-8 |
        | Toggle Edit / Split | <kbd>Ctrl</kbd> + <kbd>E</kbd> | Switch between Read and Split edit/preview |
        | Reload file | <kbd>F5</kbd> / <kbd>Ctrl</kbd> + <kbd>R</kbd> | Manual refresh |
        | Previous file | <kbd>Alt</kbd> + <kbd>Left</kbd> | Navigate back after following local `.md` links |
        | Find in page | <kbd>Ctrl</kbd> + <kbd>F</kbd> | Incremental search in preview or editor |
        | Toggle outline | <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>O</kbd> | Heading jump sidebar |
        | Zoom in / out / reset | <kbd>Ctrl</kbd> + <kbd>+</kbd> / <kbd>-</kbd> / <kbd>0</kbd> | Or hold <kbd>Ctrl</kbd> + mouse wheel |
        """;

    private static readonly Regex WordSplitRegex = new(@"\S+", RegexOptions.Compiled);
    private static readonly Regex OrderedListLineRegex = new(@"^([ \t]*)(\d+)([.)])([ \t]+)(.*)$", RegexOptions.Compiled);
    private static readonly Regex TaskListLineRegex = new(@"^([ \t]*)([-*+][ \t]+\[[ xX]\][ \t]+)(.*)$", RegexOptions.Compiled);
    private static readonly Regex BulletListLineRegex = new(@"^([ \t]*)([-*+][ \t]+)(.*)$", RegexOptions.Compiled);
    private static readonly Regex QuoteLineRegex = new(@"^([ \t]*>[ \t]?)(.*)$", RegexOptions.Compiled);

    private static readonly Brush ActiveModeBg = FreezeBrush(0xDD, 0xF4, 0xFF);
    private static readonly Brush ActiveModeFg = FreezeBrush(0x09, 0x69, 0xDA);
    private static readonly Brush InactiveModeFg = FreezeBrush(0x57, 0x60, 0x6A);

    private readonly MarkdownParser _parser = new();
    private readonly FlowDocumentRenderer _renderer = new();
    private readonly Stack<string> _history = new();
    private readonly DispatcherTimer _reloadDebounceTimer;
    private readonly DispatcherTimer _previewDebounceTimer;

    private FileSystemWatcher? _watcher;
    private RenderedDocument? _currentRendered;
    private string? _currentFilePath;
    private ViewMode _viewMode = ViewMode.Read;
    private bool _outlineVisible;
    private bool _isDirty;
    private bool _isWelcomeDocument;
    private bool _suppressEditorTextChanged;
    private DateTime _suppressWatcherUntilUtc = DateTime.MinValue;

    internal ViewMode CurrentViewMode => _viewMode;
    internal bool IsDirty => _isDirty;
    internal string EditorText => EditorTextBox.Text;
    internal int OutlineCount => OutlineListPanel.Children.Count;

    public MainWindow(string? initialFilePath = null)
    {
        InitializeComponent();

        EditorTextBox.IsInactiveSelectionHighlightEnabled = true;

        _reloadDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _reloadDebounceTimer.Tick += (_, _) =>
        {
            _reloadDebounceTimer.Stop();
            if (DateTime.UtcNow < _suppressWatcherUntilUtc)
                return;

            if (!string.IsNullOrEmpty(_currentFilePath) && File.Exists(_currentFilePath))
            {
                if (_isDirty)
                {
                    FilePathLabel.Text = $"{_currentFilePath} (changed externally — press Reload to discard local edits)";
                }
                else
                {
                    LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
                }
            }
        };

        _previewDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _previewDebounceTimer.Tick += (_, _) =>
        {
            _previewDebounceTimer.Stop();
            if (_viewMode == ViewMode.Split)
            {
                RenderMarkdownText(EditorTextBox.Text, _currentFilePath, preserveScroll: true);
            }
        };

        DependencyPropertyDescriptor
            .FromProperty(FlowDocumentScrollViewer.ZoomProperty, typeof(FlowDocumentScrollViewer))
            .AddValueChanged(Viewer, (_, _) => UpdateZoomLabel());

        if (!string.IsNullOrEmpty(initialFilePath) && File.Exists(initialFilePath))
        {
            LoadMarkdownFromFile(initialFilePath, pushHistory: false, preserveScroll: false);
        }
        else
        {
            _isWelcomeDocument = true;
            SetEditorTextSilently(WelcomeMarkdown);
            RenderMarkdownText(WelcomeMarkdown, filePath: null, preserveScroll: false);
        }

        SetViewMode(ViewMode.Read);
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ConfirmSaveIfDirty())
        {
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _reloadDebounceTimer.Stop();
        _previewDebounceTimer.Stop();
        DisposeWatcher();
        base.OnClosed(e);
    }

    public void SetViewMode(ViewMode mode)
    {
        bool leavingEditOnly = _viewMode == ViewMode.Edit && mode != ViewMode.Edit;
        _viewMode = mode;

        switch (mode)
        {
            case ViewMode.Read:
                EditorColumn.Width = new GridLength(0);
                SplitterColumn.Width = new GridLength(0);
                ViewerColumn.Width = new GridLength(1, GridUnitType.Star);
                EditorPane.Visibility = Visibility.Collapsed;
                EditorSplitter.Visibility = Visibility.Collapsed;
                Viewer.Visibility = Visibility.Visible;
                CursorLabel.Visibility = Visibility.Collapsed;
                break;

            case ViewMode.Split:
                EditorColumn.Width = new GridLength(1, GridUnitType.Star);
                SplitterColumn.Width = GridLength.Auto;
                ViewerColumn.Width = new GridLength(1, GridUnitType.Star);
                EditorPane.Visibility = Visibility.Visible;
                EditorSplitter.Visibility = Visibility.Visible;
                Viewer.Visibility = Visibility.Visible;
                CursorLabel.Visibility = Visibility.Visible;
                break;

            case ViewMode.Edit:
                EditorColumn.Width = new GridLength(1, GridUnitType.Star);
                SplitterColumn.Width = new GridLength(0);
                ViewerColumn.Width = new GridLength(0);
                EditorPane.Visibility = Visibility.Visible;
                EditorSplitter.Visibility = Visibility.Collapsed;
                Viewer.Visibility = Visibility.Collapsed;
                CursorLabel.Visibility = Visibility.Visible;
                break;
        }

        ApplyModeButtonStyle(ReadButton, mode == ViewMode.Read);
        ApplyModeButtonStyle(SplitButton, mode == ViewMode.Split);
        ApplyModeButtonStyle(EditButton, mode == ViewMode.Edit);

        if (leavingEditOnly || (mode == ViewMode.Split && _previewDebounceTimer.IsEnabled))
        {
            _previewDebounceTimer.Stop();
            RenderMarkdownText(EditorTextBox.Text, _currentFilePath, preserveScroll: true);
        }

        UpdateSaveButtonState();

        if (mode != ViewMode.Read)
        {
            UpdateCursorStatus();
            EditorTextBox.Focus();
        }
    }

    private static void ApplyModeButtonStyle(Button button, bool isActive)
    {
        button.Background = isActive ? ActiveModeBg : Brushes.Transparent;
        button.Foreground = isActive ? ActiveModeFg : InactiveModeFg;
        button.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void LoadMarkdownFromFile(string path, bool pushHistory, bool preserveScroll)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                MessageBox.Show(this, $"File not found:\n{fullPath}", "MdReader", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (pushHistory && !string.IsNullOrEmpty(_currentFilePath) &&
                !string.Equals(_currentFilePath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                _history.Push(_currentFilePath);
            }

            string content = ReadFileShared(fullPath);
            _currentFilePath = fullPath;
            _isWelcomeDocument = false;
            _isDirty = false;
            _previewDebounceTimer.Stop();

            SetEditorTextSilently(content);
            RenderMarkdownText(content, fullPath, preserveScroll);
            SetupFileWatcher(fullPath);
            BackButton.IsEnabled = _history.Count > 0;
            ReloadButton.IsEnabled = true;
            UpdateSaveButtonState();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not read file:\n{ex.Message}", "MdReader", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SetEditorTextSilently(string content)
    {
        _suppressEditorTextChanged = true;
        try
        {
            EditorTextBox.Text = content;
            EditorTextBox.CaretIndex = 0;
            UpdateCursorStatus();
        }
        finally
        {
            _suppressEditorTextChanged = false;
        }
    }

    private static string ReadFileShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private void RenderMarkdownText(string markdown, string? filePath, bool preserveScroll)
    {
        double savedOffset = 0;
        if (preserveScroll)
        {
            savedOffset = FindVisualChild<ScrollViewer>(Viewer)?.VerticalOffset ?? 0;
        }

        var ast = _parser.Parse(markdown);
        var baseDir = !string.IsNullOrEmpty(filePath) ? Path.GetDirectoryName(filePath) : AppContext.BaseDirectory;
        var rendered = _renderer.Render(ast, baseDir, HandleLinkNavigation);

        _currentRendered = rendered;
        Viewer.Document = rendered.Document;

        UpdateOutlineSidebar(rendered.OutlineItems);
        UpdateChrome(markdown, filePath);

        if (preserveScroll && savedOffset > 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                FindVisualChild<ScrollViewer>(Viewer)?.ScrollToVerticalOffset(savedOffset);
            });
        }
    }

    private void UpdateChrome(string markdown, string? filePath)
    {
        string dirtyMarker = _isDirty ? " *" : string.Empty;

        if (!string.IsNullOrEmpty(filePath))
        {
            var fileName = Path.GetFileName(filePath);
            Title = $"{fileName}{dirtyMarker} — MdReader";
            FileNameLabel.Text = $"{fileName}{dirtyMarker}";
            FilePathLabel.Text = filePath;
        }
        else if (_isWelcomeDocument)
        {
            Title = "MdReader";
            FileNameLabel.Text = "Welcome";
            FilePathLabel.Text = "Welcome — Drag & drop a .md file or click Open";
        }
        else
        {
            Title = $"Untitled{dirtyMarker} — MdReader";
            FileNameLabel.Text = $"Untitled{dirtyMarker}";
            FilePathLabel.Text = _isDirty
                ? "Unsaved document — Press Ctrl+S to save"
                : "New document";
        }

        int lineCount = string.IsNullOrEmpty(markdown) ? 0 : markdown.Split('\n').Length;
        int wordCount = WordSplitRegex.Matches(markdown).Count;
        int readMins = Math.Max(1, (int)Math.Ceiling(wordCount / 200.0));
        StatsLabel.Text = wordCount == 0
            ? "0 words · 0 lines"
            : $"{wordCount:N0} words · {lineCount:N0} lines · ~{readMins} min read";

        UpdateSaveButtonState();
    }

    private void UpdateSaveButtonState()
    {
        SaveButton.IsEnabled = _isDirty || (_currentFilePath == null && !_isWelcomeDocument && _viewMode != ViewMode.Read);
    }

    private void UpdateCursorStatus()
    {
        var text = EditorTextBox.Text;
        int caret = Math.Clamp(EditorTextBox.CaretIndex, 0, text.Length);
        int line = 1;
        int lastLineStart = 0;

        for (int i = 0; i < caret; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lastLineStart = i + 1;
            }
        }

        int col = (caret - lastLineStart) + 1;
        CursorLabel.Text = $"Ln {line}, Col {col}";
    }

    private void UpdateOutlineSidebar(List<OutlineItem> items)
    {
        OutlineListPanel.Children.Clear();

        if (items.Count == 0)
        {
            OutlineListPanel.Children.Add(new TextBlock
            {
                Text = "No headings found",
                FontSize = 12,
                Foreground = Brushes.Gray,
                Margin = new Thickness(8, 6, 8, 6)
            });
            return;
        }

        foreach (var item in items)
        {
            int indent = Math.Max(0, item.Level - 1) * 12;
            var btn = new Button
            {
                Style = (Style)FindResource("OutlineItemButtonStyle"),
                Margin = new Thickness(indent, 1, 0, 1),
                ToolTip = item.Title,
                Content = new TextBlock
                {
                    Text = item.Title,
                    FontSize = item.Level <= 2 ? 12.5 : 12,
                    FontWeight = item.Level == 1 ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };

            var target = item.TargetBlock;
            btn.Click += (_, _) => target.BringIntoView();
            OutlineListPanel.Children.Add(btn);
        }
    }

    private void HandleLinkNavigation(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        // 1. In-document heading anchor (#my-section)
        if (url.StartsWith('#'))
        {
            var anchor = url[1..].Trim();
            if (_currentRendered != null && _currentRendered.AnchorMap.TryGetValue(anchor, out var block))
            {
                block.BringIntoView();
            }
            return;
        }

        // 2. External http(s) or mailto links
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open link:\n{ex.Message}", "MdReader", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        // 3. Relative local file (.md / .markdown / etc.)
        var baseDir = !string.IsNullOrEmpty(_currentFilePath)
            ? Path.GetDirectoryName(_currentFilePath)
            : Directory.GetCurrentDirectory();

        if (!string.IsNullOrEmpty(baseDir))
        {
            var fragmentSplit = url.Split('#', 2);
            var relPath = Uri.UnescapeDataString(fragmentSplit[0]).Replace('/', Path.DirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(baseDir, relPath));

            if (File.Exists(candidate))
            {
                var ext = Path.GetExtension(candidate);
                if (ext is ".md" or ".markdown" or ".mdown" or ".mkd" or ".txt")
                {
                    if (!ConfirmSaveIfDirty())
                        return;

                    LoadMarkdownFromFile(candidate, pushHistory: true, preserveScroll: false);
                    if (fragmentSplit.Length == 2 &&
                        _currentRendered != null &&
                        _currentRendered.AnchorMap.TryGetValue(fragmentSplit[1], out var targetBlock))
                    {
                        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => targetBlock.BringIntoView());
                    }
                    return;
                }

                try
                {
                    Process.Start(new ProcessStartInfo(candidate) { UseShellExecute = true });
                }
                catch
                {
                    // Ignore shell open failure
                }
            }
        }
    }

    private void SetupFileWatcher(string fullPath)
    {
        DisposeWatcher();

        var dir = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return;

        _watcher = new FileSystemWatcher(dir, fileName)
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true
        };

        FileSystemEventHandler handler = (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (DateTime.UtcNow < _suppressWatcherUntilUtc)
                    return;

                _reloadDebounceTimer.Stop();
                _reloadDebounceTimer.Start();
            });
        };

        _watcher.Changed += handler;
        _watcher.Created += handler;
        _watcher.Renamed += (_, e) =>
        {
            if (string.Equals(e.FullPath, _currentFilePath, StringComparison.OrdinalIgnoreCase))
            {
                handler(this, e);
            }
        };
    }

    private void DisposeWatcher()
    {
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    private void NewDocument()
    {
        if (!ConfirmSaveIfDirty())
            return;

        DisposeWatcher();
        _previewDebounceTimer.Stop();
        _currentFilePath = null;
        _isWelcomeDocument = false;
        _isDirty = false;
        ReloadButton.IsEnabled = false;

        SetEditorTextSilently(string.Empty);
        RenderMarkdownText(string.Empty, filePath: null, preserveScroll: false);

        if (_viewMode == ViewMode.Read)
        {
            SetViewMode(ViewMode.Split);
        }
        else
        {
            UpdateSaveButtonState();
            EditorTextBox.Focus();
        }
    }

    private bool SaveCurrentDocument()
    {
        if (string.IsNullOrEmpty(_currentFilePath))
            return SaveDocumentAs();

        return SaveToPath(_currentFilePath);
    }

    private bool SaveDocumentAs()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save Markdown File",
            Filter = "Markdown Files (*.md;*.markdown;*.mdown;*.mkd)|*.md;*.markdown;*.mdown;*.mkd|Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
            DefaultExt = ".md",
            FileName = !string.IsNullOrEmpty(_currentFilePath)
                ? Path.GetFileName(_currentFilePath)
                : "Untitled.md"
        };

        if (!string.IsNullOrEmpty(_currentFilePath))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_currentFilePath);
        }

        if (dialog.ShowDialog(this) != true)
            return false;

        return SaveToPath(dialog.FileName);
    }

    private bool SaveToPath(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            _suppressWatcherUntilUtc = DateTime.UtcNow.AddMilliseconds(750);
            File.WriteAllText(fullPath, EditorTextBox.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            _currentFilePath = fullPath;
            _isWelcomeDocument = false;
            _isDirty = false;
            ReloadButton.IsEnabled = true;

            SetupFileWatcher(fullPath);
            RenderMarkdownText(EditorTextBox.Text, fullPath, preserveScroll: true);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save file:\n{ex.Message}", "MdReader", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    private bool ConfirmSaveIfDirty()
    {
        if (!_isDirty)
            return true;

        string name = !string.IsNullOrEmpty(_currentFilePath)
            ? Path.GetFileName(_currentFilePath)
            : "Untitled";

        var result = MessageBox.Show(
            this,
            $"Save changes to {name}?",
            "MdReader",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        return result switch
        {
            MessageBoxResult.Yes => SaveCurrentDocument(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void ReloadCurrentDocument()
    {
        if (string.IsNullOrEmpty(_currentFilePath))
            return;

        if (_isDirty)
        {
            var confirm = MessageBox.Show(
                this,
                "Discard unsaved changes and reload from disk?",
                "MdReader",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.OK)
                return;
        }

        LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
    }

    private void OpenFileWithDialog()
    {
        if (!ConfirmSaveIfDirty())
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Open Markdown File",
            Filter = "Markdown Files (*.md;*.markdown;*.mdown;*.mkd)|*.md;*.markdown;*.mdown;*.mkd|Text Files (*.txt)|*.txt|All Files (*.*)|*.*"
        };

        if (!string.IsNullOrEmpty(_currentFilePath))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(_currentFilePath);
        }

        if (dialog.ShowDialog(this) == true)
        {
            LoadMarkdownFromFile(dialog.FileName, pushHistory: true, preserveScroll: false);
        }
    }

    private void ToggleOutline()
    {
        _outlineVisible = !_outlineVisible;
        OutlineSidebar.Visibility = _outlineVisible ? Visibility.Visible : Visibility.Collapsed;
        OutlineColumn.Width = _outlineVisible ? new GridLength(230) : new GridLength(0);
    }

    private void NavigateBack()
    {
        if (_history.Count == 0 || !ConfirmSaveIfDirty())
            return;

        while (_history.Count > 0)
        {
            var prev = _history.Pop();
            if (File.Exists(prev))
            {
                LoadMarkdownFromFile(prev, pushHistory: false, preserveScroll: false);
                return;
            }
        }
        BackButton.IsEnabled = false;
    }

    private void UpdateZoomLabel()
    {
        ZoomResetButton.Content = $"{Math.Round(Viewer.Zoom)}%";
        EditorTextBox.FontSize = Math.Round(13.5 * (Viewer.Zoom / 100.0), 1);
    }

    private void TriggerFind()
    {
        if (_viewMode == ViewMode.Edit ||
            EditorTextBox.IsKeyboardFocusWithin ||
            EditorFindBox.IsKeyboardFocusWithin)
        {
            EditorFindPanel.Visibility = Visibility.Visible;
            if (!string.IsNullOrEmpty(EditorTextBox.SelectedText) &&
                !EditorTextBox.SelectedText.Contains('\n'))
            {
                EditorFindBox.Text = EditorTextBox.SelectedText;
            }
            EditorFindBox.Focus();
            EditorFindBox.SelectAll();
        }
        else
        {
            Viewer.Find();
        }
    }

    private void FindInEditor(bool backwards)
    {
        var query = EditorFindBox.Text;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(EditorTextBox.Text))
            return;

        var text = EditorTextBox.Text;
        int idx;

        if (!backwards)
        {
            int start = Math.Min(EditorTextBox.SelectionStart + EditorTextBox.SelectionLength, text.Length);
            idx = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0 && start > 0)
            {
                idx = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
            }
        }
        else
        {
            int start = Math.Max(0, EditorTextBox.SelectionStart - 1);
            idx = text.Length > 0
                ? text.LastIndexOf(query, Math.Min(start, text.Length - 1), StringComparison.OrdinalIgnoreCase)
                : -1;
            if (idx < 0)
            {
                idx = text.LastIndexOf(query, text.Length - 1, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (idx >= 0)
        {
            EditorTextBox.Select(idx, query.Length);
            int lineIdx = EditorTextBox.GetLineIndexFromCharacterIndex(idx);
            if (lineIdx >= 0)
                EditorTextBox.ScrollToLine(lineIdx);
        }
    }

    private void WrapSelection(string prefix, string suffix, string placeholder)
    {
        int start = EditorTextBox.SelectionStart;
        int len = EditorTextBox.SelectionLength;

        if (len > 0)
        {
            string selected = EditorTextBox.SelectedText;
            if (selected.StartsWith(prefix, StringComparison.Ordinal) &&
                selected.EndsWith(suffix, StringComparison.Ordinal) &&
                selected.Length >= prefix.Length + suffix.Length)
            {
                string unwrapped = selected.Substring(prefix.Length, selected.Length - prefix.Length - suffix.Length);
                EditorTextBox.SelectedText = unwrapped;
                EditorTextBox.Select(start, unwrapped.Length);
            }
            else
            {
                EditorTextBox.SelectedText = prefix + selected + suffix;
                EditorTextBox.Select(start + prefix.Length, selected.Length);
            }
        }
        else
        {
            EditorTextBox.SelectedText = prefix + placeholder + suffix;
            EditorTextBox.Select(start + prefix.Length, placeholder.Length);
        }

        EditorTextBox.Focus();
    }

    private void InsertCodeBlock()
    {
        int start = EditorTextBox.SelectionStart;
        int len = EditorTextBox.SelectionLength;
        string body = len > 0 ? EditorTextBox.SelectedText : "code";
        string nl = Environment.NewLine;

        string needsLeadingNl = start > 0 && EditorTextBox.Text[start - 1] != '\n' ? nl : string.Empty;
        string prefix = $"{needsLeadingNl}```{nl}";
        string suffix = $"{nl}```{nl}";

        EditorTextBox.SelectedText = prefix + body + suffix;
        EditorTextBox.Select(start + prefix.Length, body.Length);
        EditorTextBox.Focus();
    }

    private void InsertLink()
    {
        int start = EditorTextBox.SelectionStart;
        int len = EditorTextBox.SelectionLength;
        string label = len > 0 ? EditorTextBox.SelectedText : "link text";
        string replacement = $"[{label}](https://)";

        EditorTextBox.SelectedText = replacement;
        EditorTextBox.Select(start + label.Length + 3, "https://".Length);
        EditorTextBox.Focus();
    }

    private void ToggleLinePrefix(string prefix)
    {
        var text = EditorTextBox.Text;
        int selStart = EditorTextBox.SelectionStart;
        int selEnd = selStart + EditorTextBox.SelectionLength;

        int blockStart = FindLineStart(text, selStart);
        int blockEnd = FindLineEnd(text, selEnd > selStart && selEnd > 0 && text[selEnd - 1] == '\n' ? selEnd - 1 : selEnd);

        string slice = text.Substring(blockStart, blockEnd - blockStart);
        var rawLines = slice.Split(["\r\n", "\n"], StringSplitOptions.None);
        bool allPrefixed = rawLines.All(l => l.StartsWith(prefix, StringComparison.Ordinal));

        for (int i = 0; i < rawLines.Length; i++)
        {
            if (allPrefixed)
            {
                rawLines[i] = rawLines[i][prefix.Length..];
            }
            else if (!rawLines[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                rawLines[i] = prefix + rawLines[i];
            }
        }

        string updated = string.Join(Environment.NewLine, rawLines);
        EditorTextBox.Select(blockStart, blockEnd - blockStart);
        EditorTextBox.SelectedText = updated;
        EditorTextBox.Select(blockStart, updated.Length);
        EditorTextBox.Focus();
    }

    private void IndentSelection(bool unindent)
    {
        int selStart = EditorTextBox.SelectionStart;
        int selLen = EditorTextBox.SelectionLength;

        if (!unindent && selLen == 0)
        {
            EditorTextBox.SelectedText = "  ";
            EditorTextBox.Select(selStart + 2, 0);
            return;
        }

        var text = EditorTextBox.Text;
        int blockStart = FindLineStart(text, selStart);
        int blockEnd = FindLineEnd(text, selStart + selLen);
        string slice = text.Substring(blockStart, blockEnd - blockStart);
        var lines = slice.Split(["\r\n", "\n"], StringSplitOptions.None);

        for (int i = 0; i < lines.Length; i++)
        {
            if (unindent)
            {
                if (lines[i].StartsWith("  ", StringComparison.Ordinal))
                    lines[i] = lines[i][2..];
                else if (lines[i].StartsWith("\t", StringComparison.Ordinal) || lines[i].StartsWith(" ", StringComparison.Ordinal))
                    lines[i] = lines[i][1..];
            }
            else
            {
                lines[i] = "  " + lines[i];
            }
        }

        string updated = string.Join(Environment.NewLine, lines);
        EditorTextBox.Select(blockStart, blockEnd - blockStart);
        EditorTextBox.SelectedText = updated;
        EditorTextBox.Select(blockStart, updated.Length);
    }

    private bool HandleSmartEnter()
    {
        if (EditorTextBox.SelectionLength > 0)
            return false;

        var text = EditorTextBox.Text;
        int caret = EditorTextBox.CaretIndex;
        int lineStart = FindLineStart(text, caret);
        string currentLine = text.Substring(lineStart, caret - lineStart);

        // 1. Task list item (- [ ] / - [x])
        var taskMatch = TaskListLineRegex.Match(currentLine);
        if (taskMatch.Success)
        {
            if (string.IsNullOrWhiteSpace(taskMatch.Groups[3].Value))
            {
                EditorTextBox.Select(lineStart, caret - lineStart);
                EditorTextBox.SelectedText = string.Empty;
                return true;
            }

            string indent = taskMatch.Groups[1].Value;
            string markerChar = taskMatch.Groups[2].Value[0].ToString();
            string insert = $"{Environment.NewLine}{indent}{markerChar} [ ] ";
            EditorTextBox.SelectedText = insert;
            EditorTextBox.Select(caret + insert.Length, 0);
            return true;
        }

        // 2. Unordered bullet (- / * / +)
        var bulletMatch = BulletListLineRegex.Match(currentLine);
        if (bulletMatch.Success)
        {
            if (string.IsNullOrWhiteSpace(bulletMatch.Groups[3].Value))
            {
                EditorTextBox.Select(lineStart, caret - lineStart);
                EditorTextBox.SelectedText = string.Empty;
                return true;
            }

            string insert = $"{Environment.NewLine}{bulletMatch.Groups[1].Value}{bulletMatch.Groups[2].Value}";
            EditorTextBox.SelectedText = insert;
            EditorTextBox.Select(caret + insert.Length, 0);
            return true;
        }

        // 3. Ordered list (1. / 1) )
        var ordMatch = OrderedListLineRegex.Match(currentLine);
        if (ordMatch.Success && int.TryParse(ordMatch.Groups[2].Value, out int num))
        {
            if (string.IsNullOrWhiteSpace(ordMatch.Groups[5].Value))
            {
                EditorTextBox.Select(lineStart, caret - lineStart);
                EditorTextBox.SelectedText = string.Empty;
                return true;
            }

            string insert = $"{Environment.NewLine}{ordMatch.Groups[1].Value}{num + 1}{ordMatch.Groups[3].Value}{ordMatch.Groups[4].Value}";
            EditorTextBox.SelectedText = insert;
            EditorTextBox.Select(caret + insert.Length, 0);
            return true;
        }

        // 4. Blockquote (> )
        var quoteMatch = QuoteLineRegex.Match(currentLine);
        if (quoteMatch.Success)
        {
            if (string.IsNullOrWhiteSpace(quoteMatch.Groups[2].Value))
            {
                EditorTextBox.Select(lineStart, caret - lineStart);
                EditorTextBox.SelectedText = string.Empty;
                return true;
            }

            string insert = $"{Environment.NewLine}{quoteMatch.Groups[1].Value}";
            EditorTextBox.SelectedText = insert;
            EditorTextBox.Select(caret + insert.Length, 0);
            return true;
        }

        return false;
    }

    private static int FindLineStart(string text, int index)
    {
        int i = Math.Clamp(index, 0, text.Length);
        while (i > 0 && text[i - 1] != '\n') i--;
        return i;
    }

    private static int FindLineEnd(string text, int index)
    {
        int i = Math.Clamp(index, 0, text.Length);
        while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
        return i;
    }

    private void EditorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorTextChanged)
            return;

        _isDirty = true;
        _isWelcomeDocument = false;
        UpdateChrome(EditorTextBox.Text, _currentFilePath);

        if (_viewMode == ViewMode.Split)
        {
            _previewDebounceTimer.Stop();
            _previewDebounceTimer.Start();
        }
    }

    private void EditorTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_viewMode != ViewMode.Read)
        {
            UpdateCursorStatus();
        }
    }

    private void EditorTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.B:
                    WrapSelection("**", "**", "bold text");
                    e.Handled = true;
                    return;
                case Key.I:
                    WrapSelection("*", "*", "italic text");
                    e.Handled = true;
                    return;
                case Key.K:
                    InsertLink();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.Tab && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
        {
            IndentSelection(unindent: mods == ModifierKeys.Shift);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && mods == ModifierKeys.None)
        {
            if (HandleSmartEnter())
            {
                e.Handled = true;
            }
        }
    }

    private void EditorFindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            FindInEditor(backwards: Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EditorFindPanel.Visibility = Visibility.Collapsed;
            EditorTextBox.Focus();
            e.Handled = true;
        }
    }

    private void EditorFindNext_Click(object sender, RoutedEventArgs e) => FindInEditor(backwards: false);

    private void EditorFindPrev_Click(object sender, RoutedEventArgs e) => FindInEditor(backwards: true);

    private void EditorFindClose_Click(object sender, RoutedEventArgs e)
    {
        EditorFindPanel.Visibility = Visibility.Collapsed;
        EditorTextBox.Focus();
    }

    private void NewButton_Click(object sender, RoutedEventArgs e) => NewDocument();

    private void OpenButton_Click(object sender, RoutedEventArgs e) => OpenFileWithDialog();

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveCurrentDocument();

    private void SaveAsButton_Click(object sender, RoutedEventArgs e) => SaveDocumentAs();

    private void BackButton_Click(object sender, RoutedEventArgs e) => NavigateBack();

    private void ReloadButton_Click(object sender, RoutedEventArgs e) => ReloadCurrentDocument();

    private void SampleButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmSaveIfDirty())
            return;

        var samplePath = FindSampleFile();
        if (samplePath != null)
        {
            LoadMarkdownFromFile(samplePath, pushHistory: true, preserveScroll: false);
        }
        else
        {
            MessageBox.Show(this, "sample.md was not found next to the application.", "MdReader", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static string? FindSampleFile()
    {
        string[] candidates =
        [
            Path.Combine(Directory.GetCurrentDirectory(), "sample.md"),
            Path.Combine(AppContext.BaseDirectory, "sample.md"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "sample.md"))
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private void ReadButton_Click(object sender, RoutedEventArgs e) => SetViewMode(ViewMode.Read);

    private void SplitButton_Click(object sender, RoutedEventArgs e) => SetViewMode(ViewMode.Split);

    private void EditButton_Click(object sender, RoutedEventArgs e) => SetViewMode(ViewMode.Edit);

    private void OutlineButton_Click(object sender, RoutedEventArgs e) => ToggleOutline();

    private void FindButton_Click(object sender, RoutedEventArgs e) => TriggerFind();

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewer.IncreaseZoom();

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewer.DecreaseZoom();

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Viewer.Zoom = 100;

    private void FormatBold_Click(object sender, RoutedEventArgs e) => WrapSelection("**", "**", "bold text");

    private void FormatItalic_Click(object sender, RoutedEventArgs e) => WrapSelection("*", "*", "italic text");

    private void FormatStrike_Click(object sender, RoutedEventArgs e) => WrapSelection("~~", "~~", "strikethrough");

    private void FormatCode_Click(object sender, RoutedEventArgs e) => WrapSelection("`", "`", "code");

    private void FormatCodeBlock_Click(object sender, RoutedEventArgs e) => InsertCodeBlock();

    private void FormatHeading_Click(object sender, RoutedEventArgs e) => ToggleLinePrefix("## ");

    private void FormatBullet_Click(object sender, RoutedEventArgs e) => ToggleLinePrefix("- ");

    private void FormatTask_Click(object sender, RoutedEventArgs e) => ToggleLinePrefix("- [ ] ");

    private void FormatQuote_Click(object sender, RoutedEventArgs e) => ToggleLinePrefix("> ");

    private void FormatLink_Click(object sender, RoutedEventArgs e) => InsertLink();

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 && File.Exists(files[0]))
        {
            if (ConfirmSaveIfDirty())
            {
                LoadMarkdownFromFile(files[0], pushHistory: true, preserveScroll: false);
            }
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;

        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N:
                    NewDocument();
                    e.Handled = true;
                    break;
                case Key.O:
                    OpenFileWithDialog();
                    e.Handled = true;
                    break;
                case Key.S:
                    SaveCurrentDocument();
                    e.Handled = true;
                    break;
                case Key.E:
                    SetViewMode(_viewMode == ViewMode.Read ? ViewMode.Split : ViewMode.Read);
                    e.Handled = true;
                    break;
                case Key.R:
                    ReloadCurrentDocument();
                    e.Handled = true;
                    break;
                case Key.F:
                    TriggerFind();
                    e.Handled = true;
                    break;
                case Key.OemPlus:
                case Key.Add:
                    Viewer.IncreaseZoom();
                    e.Handled = true;
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    Viewer.DecreaseZoom();
                    e.Handled = true;
                    break;
                case Key.D0:
                case Key.NumPad0:
                    Viewer.Zoom = 100;
                    e.Handled = true;
                    break;
            }
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (e.Key == Key.O)
            {
                ToggleOutline();
                e.Handled = true;
            }
            else if (e.Key == Key.S)
            {
                SaveDocumentAs();
                e.Handled = true;
            }
        }
        else if (mods == ModifierKeys.Alt && e.SystemKey == Key.Left && !EditorTextBox.IsKeyboardFocusWithin)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None && e.Key == Key.F5)
        {
            ReloadCurrentDocument();
            e.Handled = true;
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            var nested = FindVisualChild<T>(child);
            if (nested != null)
                return nested;
        }
        return null;
    }

    internal void SetEditorTextForVerify(string text)
    {
        EditorTextBox.Text = text;
    }

    internal void FlushPreviewForVerify()
    {
        _previewDebounceTimer.Stop();
        RenderMarkdownText(EditorTextBox.Text, _currentFilePath, preserveScroll: false);
    }

    internal void ApplyBoldForVerify(int start, int length)
    {
        EditorTextBox.Select(start, length);
        WrapSelection("**", "**", "bold text");
    }

    internal bool SaveToPathForVerify(string path) => SaveToPath(path);

    internal void DiscardChangesForVerify()
    {
        _isDirty = false;
    }

    internal void CleanupForVerify()
    {
        _reloadDebounceTimer.Stop();
        _previewDebounceTimer.Stop();
        DisposeWatcher();
    }
}
