// ---------------------------------------------------------------------------
// ModelCommands.cs
//
// The console front-end for model management: list, download, inspect.
//
// Everything here is presentation only. All the actual work lives in
// ModelCatalog / ModelDownloader / ModelManager, which know nothing about the
// console. That separation is the point: in Phase 4 the WinUI model picker
// binds to those same services and this file is simply not used, rather than
// the logic having to be written a second time behind a different UI.
// ---------------------------------------------------------------------------

using RadioTranscriber.EngineProto.Models;

namespace RadioTranscriber.EngineProto;

public static class ModelCommands
{
    /// <summary>
    /// Prints the catalog and what's installed.
    /// </summary>
    public static void List(ModelManager manager)
    {
        var installed = manager.ListInstalled();

        // A lookup of which catalog entries are on disk, so each row can show
        // its state without hitting the filesystem repeatedly.
        var installedFiles = installed
            .Select(i => Path.GetFileName(i.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Console.WriteLine();
        Console.WriteLine($"Model folder: {manager.ModelFolder}");
        Console.WriteLine();
        Console.WriteLine("AVAILABLE MODELS");
        Console.WriteLine("----------------------------------------------------------------------");

        foreach (var m in manager.Catalog.Models)
        {
            var state = installedFiles.Contains(m.FileName) ? "installed" : "not installed";
            var star = m.Recommended ? " *" : "  ";

            Console.WriteLine($"{star}{m.Id,-24} {m.SizeDisplay,8}  [{state}]");
            Console.WriteLine($"    {m.DisplayName}");
            Console.WriteLine($"    {m.Summary}");
            Console.WriteLine();
        }

        Console.WriteLine("  * = recommended default");
        Console.WriteLine();

        // Anything on disk that the catalog doesn't know about -- a user's own
        // download, or a future model. Worth showing explicitly, because this
        // is the path that keeps working when a new model appears.
        var custom = installed.Where(i => i.Info is null).ToList();
        if (custom.Count > 0)
        {
            Console.WriteLine("CUSTOM MODELS (found on disk, not in the catalog)");
            Console.WriteLine("----------------------------------------------------------------------");
            foreach (var c in custom)
            {
                var info = ModelManager.Inspect(c.Path);
                Console.WriteLine($"  {c.DisplayName,-40} {c.SizeBytes / (1024.0 * 1024):F0} MB");
                Console.WriteLine($"    {info.Description}");
            }
            Console.WriteLine();
        }

        Console.WriteLine("Use any of these with:  --model <id>");
        Console.WriteLine("Or point at any ggml file directly:  --model C:\\path\\to\\ggml-whatever.bin");
        Console.WriteLine();
    }

    /// <summary>
    /// Downloads a catalog model, showing a live progress bar.
    /// </summary>
    public static async Task<int> DownloadAsync(ModelManager manager, string id, CancellationToken ct = default)
    {
        var info = manager.Catalog.FindById(id);
        if (info is null)
        {
            Console.Error.WriteLine($"Unknown model '{id}'.");
            Console.Error.WriteLine($"Known models: {string.Join(", ", manager.Catalog.Models.Select(m => m.Id))}");
            return 1;
        }

        Console.WriteLine($"Downloading {info.DisplayName} ({info.SizeDisplay})");
        Console.WriteLine($"  from {info.Url}");
        Console.WriteLine($"  to   {manager.ModelFolder}");
        Console.WriteLine();

        var reporter = new ConsoleProgressBar();

        try
        {
            var path = await manager.ResolveAsync(id, autoDownload: true, reporter, ct);
            reporter.Finish();

            Console.WriteLine();
            Console.WriteLine($"Verified and installed: {path}");

            var fileInfo = ModelManager.Inspect(path);
            Console.WriteLine($"  {fileInfo.Description}");
            return 0;
        }
        catch (ModelVerificationException ex)
        {
            reporter.Finish();
            Console.Error.WriteLine();
            Console.Error.WriteLine($"FAILED: {ex.Message}");
            return 1;
        }
        catch (HttpRequestException ex)
        {
            reporter.Finish();
            Console.Error.WriteLine();
            Console.Error.WriteLine($"FAILED: could not reach the download server. {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            reporter.Finish();
            Console.Error.WriteLine();
            Console.Error.WriteLine("Cancelled. Partial download kept -- run the same command again to resume.");
            return 1;
        }
    }

    /// <summary>
    /// Renders download progress as a single self-overwriting console line.
    /// </summary>
    /// <remarks>
    /// Implements IProgress&lt;T&gt;, which is the standard .NET way for a
    /// long-running operation to report back without knowing who is listening.
    /// The WinUI version in Phase 4 will be a different implementation of this
    /// same interface, driving a progress bar instead of a line of text.
    /// </remarks>
    private sealed class ConsoleProgressBar : IProgress<DownloadProgress>
    {
        private int _lastLineLength;

        public void Report(DownloadProgress value)
        {
            var received = value.BytesReceived / (1024.0 * 1024);
            var speed = value.BytesPerSecond / (1024.0 * 1024);

            string line;
            if (value.Percent is { } percent && value.TotalBytes is { } total)
            {
                // A 30-character bar made of '#' and '-'.
                var filled = (int)(percent / 100.0 * 30);
                var bar = new string('#', filled) + new string('-', 30 - filled);
                var eta = value.EstimatedRemaining is { } remaining
                    ? $"  ETA {remaining:mm\\:ss}"
                    : "";

                line = $"  [{bar}] {percent,5:F1}%  {received:F0}/{total / (1024.0 * 1024):F0} MB  {speed:F1} MB/s{eta}";
            }
            else
            {
                line = $"  {received:F0} MB downloaded  {speed:F1} MB/s";
            }

            // '\r' returns to the start of the line so the next write overwrites
            // it. Padding clears any leftovers from a previously longer line.
            Console.Write("\r" + line.PadRight(_lastLineLength));
            _lastLineLength = line.Length;
        }

        /// <summary>Moves off the progress line so later output doesn't overwrite it.</summary>
        public void Finish()
        {
            if (_lastLineLength > 0) Console.WriteLine();
        }
    }
}
