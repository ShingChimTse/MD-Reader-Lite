using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MdReader.Parsing;
using MdReader.Rendering;

namespace MdReader;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--verify", StringComparison.OrdinalIgnoreCase))
        {
            int code = RunVerification(e.Args[1]);
            Shutdown(code);
            return;
        }

        string? initialFile = e.Args.Length > 0 && File.Exists(e.Args[0])
            ? Path.GetFullPath(e.Args[0])
            : null;

        var window = new MainWindow(initialFile);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    private static int RunVerification(string targetPath)
    {
        try
        {
            var fullPath = Path.GetFullPath(targetPath);
            if (!File.Exists(fullPath))
            {
                Console.Error.WriteLine($"VERIFY_ERROR: File not found: {fullPath}");
                return 1;
            }

            var markdown = File.ReadAllText(fullPath);
            var parser = new MarkdownParser();
            var ast = parser.Parse(markdown);

            var renderer = new FlowDocumentRenderer();
            var rendered = renderer.Render(ast, Path.GetDirectoryName(fullPath), _ => { });

            // Inspect FlowDocument structure & syntax highlight colors
            var distinctCodeBrushes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool foundIndentedCodeLine = false;
            int totalTableRows = 0;

            foreach (var block in rendered.Document.Blocks)
            {
                if (block is Table table)
                {
                    foreach (var group in table.RowGroups)
                        totalTableRows += group.Rows.Count;
                }
                else if (block is Section section && section.Blocks.Count == 2 && section.Blocks.LastBlock is Paragraph codePara)
                {
                    foreach (var inline in codePara.Inlines)
                    {
                        if (inline is Run run)
                        {
                            if (run.Foreground is SolidColorBrush scb)
                                distinctCodeBrushes.Add(scb.Color.ToString());

                            if (run.Text.StartsWith('\u00A0'))
                                foundIndentedCodeLine = true;
                        }
                    }
                }
            }

            if (rendered.Document.TextAlignment != TextAlignment.Left)
            {
                Console.Error.WriteLine("VERIFY_ERROR: FlowDocument.TextAlignment must be Left.");
                return 1;
            }
            if (rendered.Stats.HeadingCount == 0 ||
                rendered.Stats.TableCount == 0 ||
                rendered.Stats.CodeBlockCount == 0 ||
                rendered.Stats.TaskItemCount == 0 ||
                rendered.Stats.AlertBlockCount == 0 ||
                distinctCodeBrushes.Count < 3)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Rendered document missing expected GFM/highlight elements.");
                return 1;
            }

            var iconUri = new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute);
            var iconDecoder = BitmapDecoder.Create(iconUri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (iconDecoder.Frames.Count < 1)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Embedded app.ico has no frames.");
                return 1;
            }

            if (!VerifyEditMode(fullPath))
            {
                return 1;
            }

            Console.WriteLine($"VERIFY_OK: {Path.GetFileName(fullPath)}");
            Console.WriteLine($"  AST Blocks: {ast.Blocks.Count}");
            Console.WriteLine($"  Headings: {rendered.Stats.HeadingCount} (Anchors: {rendered.AnchorMap.Count}, Outline: {rendered.OutlineItems.Count})");
            Console.WriteLine($"  Tables: {rendered.Stats.TableCount} (Total Rows incl. Header: {totalTableRows})");
            Console.WriteLine($"  Task Items: {rendered.Stats.TaskItemCount}");
            Console.WriteLine($"  GitHub Alerts: {rendered.Stats.AlertBlockCount}");
            Console.WriteLine($"  Code Blocks: {rendered.Stats.CodeBlockCount} (Highlighted Runs: {rendered.Stats.HighlightedRunCount}, Distinct Colors: {distinctCodeBrushes.Count}, Indentation Preserved: {foundIndentedCodeLine})");
            Console.WriteLine($"  App Icon Frames: {iconDecoder.Frames.Count}");
            Console.WriteLine("  Edit Mode Verified: True");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"VERIFY_ERROR: {ex}");
            return 1;
        }
    }

    private static bool VerifyEditMode(string samplePath)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mdreader_verify_{Guid.NewGuid():N}.md");
        MainWindow? win = null;

        try
        {
            win = new MainWindow(samplePath);
            if (win.CurrentViewMode != ViewMode.Read || win.IsDirty)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Initial MainWindow state invalid.");
                return false;
            }

            int initialOutlineCount = win.OutlineCount;
            win.SetViewMode(ViewMode.Split);
            if (win.CurrentViewMode != ViewMode.Split)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Failed to switch to Split mode.");
                return false;
            }

            const string addition = "\n\n## Edit Mode Verification Heading\n\n- [x] Verified live split edit\n";
            win.SetEditorTextForVerify(win.EditorText + addition);
            win.FlushPreviewForVerify();

            if (!win.IsDirty || win.OutlineCount != initialOutlineCount + 1)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Split edit did not mark dirty or update outline.");
                return false;
            }

            int idx = win.EditorText.LastIndexOf("Verified", StringComparison.Ordinal);
            if (idx < 0)
            {
                Console.Error.WriteLine("VERIFY_ERROR: Verification marker not found in editor buffer.");
                return false;
            }

            win.ApplyBoldForVerify(idx, "Verified".Length);
            if (!win.EditorText.Contains("**Verified**", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("VERIFY_ERROR: Bold formatting helper did not wrap selection.");
                return false;
            }

            if (!win.SaveToPathForVerify(tempFile) || win.IsDirty || !File.Exists(tempFile))
            {
                Console.Error.WriteLine("VERIFY_ERROR: SaveToPathForVerify failed.");
                return false;
            }

            var savedContent = File.ReadAllText(tempFile);
            if (!savedContent.Contains("**Verified**", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("VERIFY_ERROR: Saved file content mismatch.");
                return false;
            }

            win.SetViewMode(ViewMode.Edit);
            win.SetViewMode(ViewMode.Read);
            win.DiscardChangesForVerify();
            return true;
        }
        finally
        {
            if (win != null)
            {
                win.CleanupForVerify();
                win.Close();
            }

            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
