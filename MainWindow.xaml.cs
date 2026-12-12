using System.ComponentModel;
using System.Diagnostics;
using System.IO;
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

public partial class MainWindow : Window
{
    private const string WelcomeMarkdown = """
        # Welcome to MdReader

        A lightweight native **GitHub-Flavored Markdown** desktop viewer built with WPF.

        > [!TIP]
        > Drag and drop any `.md` or `.markdown` file onto this window, click **Open** (`Ctrl+O`), or click **Sample** in the toolbar to view the full formatting showcase.

        ## Features

        - **Clean GitHub Typography** — ClearType rendering with native text selection and `Ctrl+C` copying
        - **GitHub-Flavored Markdown** — Headings, nested lists, task lists, pipe tables, blockquotes, and GitHub alerts
        - **Syntax Highlighting** — Fast single-pass highlighting for C#, Python, JS/TS, JSON, HTML/XML, CSS, YAML, SQL, Shell, and Diff
        - **Live Auto-Reload** — Watches the opened file and updates automatically when saved externally while preserving your scroll position
        - **Quick Navigation** — Click `#anchor` headings, follow relative `.md` links with **Back** history, or open the **Outline** sidebar

        ## Keyboard Shortcuts

        | Action | Shortcut | Notes |
        | :--- | :--- | :--- |
        | Open file | <kbd>Ctrl</kbd> + <kbd>O</kbd> | Browse for `.md`, `.markdown`, or `.txt` |
        | Reload file | <kbd>F5</kbd> / <kbd>Ctrl</kbd> + <kbd>R</kbd> | Manual refresh |
        | Previous file | <kbd>Alt</kbd> + <kbd>Left</kbd> | Navigate back after following local `.md` links |
        | Find in page | <kbd>Ctrl</kbd> + <kbd>F</kbd> | Native incremental document search |
        | Toggle outline | <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>O</kbd> | Heading jump sidebar |
        | Zoom in / out / reset | <kbd>Ctrl</kbd> + <kbd>+</kbd> / <kbd>-</kbd> / <kbd>0</kbd> | Or hold <kbd>Ctrl</kbd> + mouse wheel |
        """;

    private static readonly Regex WordSplitRegex = new(@"\S+", RegexOptions.Compiled);

    private readonly MarkdownParser _parser = new();
    private readonly FlowDocumentRenderer _renderer = new();
    private readonly Stack<string> _history = new();
    private readonly DispatcherTimer _reloadDebounceTimer;

    private FileSystemWatcher? _watcher;
    private RenderedDocument? _currentRendered;
    private string? _currentFilePath;
    private bool _outlineVisible;

    public MainWindow(string? initialFilePath = null)
    {
        InitializeComponent();

        _reloadDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _reloadDebounceTimer.Tick += (_, _) =>
        {
            _reloadDebounceTimer.Stop();
            if (!string.IsNullOrEmpty(_currentFilePath) && File.Exists(_currentFilePath))
            {
                LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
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
            RenderMarkdownText(WelcomeMarkdown, filePath: null, preserveScroll: false);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeWatcher();
        base.OnClosed(e);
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
            RenderMarkdownText(content, fullPath, preserveScroll);
            SetupFileWatcher(fullPath);
            BackButton.IsEnabled = _history.Count > 0;
            ReloadButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not read file:\n{ex.Message}", "MdReader", MessageBoxButton.OK, MessageBoxImage.Error);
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
        if (!string.IsNullOrEmpty(filePath))
        {
            var fileName = Path.GetFileName(filePath);
            Title = $"{fileName} — MdReader";
            FileNameLabel.Text = fileName;
            FilePathLabel.Text = filePath;
        }
        else
        {
            Title = "MdReader";
            FileNameLabel.Text = "Welcome";
            FilePathLabel.Text = "Welcome — Drag & drop a .md file or click Open";
        }

        int lineCount = string.IsNullOrEmpty(markdown) ? 0 : markdown.Split('\n').Length;
        int wordCount = WordSplitRegex.Matches(markdown).Count;
        int readMins = Math.Max(1, (int)Math.Ceiling(wordCount / 200.0));
        StatsLabel.Text = wordCount == 0
            ? "0 words · 0 lines"
            : $"{wordCount:N0} words · {lineCount:N0} lines · ~{readMins} min read";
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

    private void OpenFileWithDialog()
    {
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
    }

    private void OpenButton_Click(object sender, RoutedEventArgs e) => OpenFileWithDialog();

    private void BackButton_Click(object sender, RoutedEventArgs e) => NavigateBack();

    private void ReloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_currentFilePath))
            LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
    }

    private void SampleButton_Click(object sender, RoutedEventArgs e)
    {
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

    private void OutlineButton_Click(object sender, RoutedEventArgs e) => ToggleOutline();

    private void FindButton_Click(object sender, RoutedEventArgs e) => Viewer.Find();

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Viewer.IncreaseZoom();

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Viewer.DecreaseZoom();

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Viewer.Zoom = 100;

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
            LoadMarkdownFromFile(files[0], pushHistory: true, preserveScroll: false);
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
                case Key.O:
                    OpenFileWithDialog();
                    e.Handled = true;
                    break;
                case Key.R:
                    if (!string.IsNullOrEmpty(_currentFilePath))
                        LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
                    e.Handled = true;
                    break;
                case Key.F:
                    Viewer.Find();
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
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O)
        {
            ToggleOutline();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Alt && e.SystemKey == Key.Left)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None && e.Key == Key.F5)
        {
            if (!string.IsNullOrEmpty(_currentFilePath))
                LoadMarkdownFromFile(_currentFilePath, pushHistory: false, preserveScroll: true);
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
}
