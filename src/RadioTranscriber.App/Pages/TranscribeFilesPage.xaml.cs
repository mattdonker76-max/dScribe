// ---------------------------------------------------------------------------
// TranscribeFilesPage.xaml.cs
//
// Transcribes recordings the user picks by hand, for the case where a file is
// not in the watched folder: something from an archive, a clip someone sent
// them, or a recording made before the app was installed.
//
// Deliberately outside the rest of the app. Nothing is written to the database,
// so call counts, airtime totals, statistics and the daily digest are all
// unaffected -- a handful of archived clips should not look like radio traffic
// that happened today. The output is one card the user copies out.
//
// Nothing is moved, renamed or deleted either. ProcessingPipeline is
// constructed with folders: null, which is exactly what that option exists
// for. These are the user's own files sitting wherever they keep them, and
// this page has no business reorganising them.
// ---------------------------------------------------------------------------

using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Alerts;
using RadioTranscriber.Core.Models;
using RadioTranscriber.Core.Recordings;

namespace RadioTranscriber.App.Pages;

public sealed partial class TranscribeFilesPage : Page
{
    private static readonly HttpClient Http = new();

    private CancellationTokenSource? _cancel;

    /// <summary>What the Copy button puts on the clipboard.</summary>
    private readonly StringBuilder _output = new();

    public TranscribeFilesPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        MonitoringWarning.Visibility = MonitoringService.Instance.IsRunning
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        // Leaving the page cancels the run. Letting it continue would leave a
        // batch holding the engine with no way to see it or stop it, and its
        // results would go nowhere.
        _cancel?.Cancel();
    }

    private async void OnChooseFilesClick(object sender, RoutedEventArgs e)
    {
        var files = await Pickers.PickFilesAsync(".wav", ".mp3");
        if (files.Count == 0) return;

        await RunAsync(files.ToList());
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _cancel?.Cancel();
        StatusText.Text = "Stopping after the current file...";
    }

    private async Task RunAsync(List<string> paths)
    {
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;

        SetBusy(true);

        _output.Clear();
        OutputText.Text = "";
        CopyButton.IsEnabled = false;
        ResultHeader.Text = "Transcript";

        // Borrowed when monitoring is running, loaded here when it is not.
        // Only the one loaded here is disposed -- the other belongs to
        // MonitoringService and disposing it would stop live transcription.
        var borrowed = MonitoringService.Instance.Engine;
        TranscriptionEngine? own = null;

        var done = 0;

        try
        {
            var engine = borrowed;

            if (engine is null)
            {
                StatusText.Text = "Loading the model, which takes a few seconds...";
                own = await LoadEngineAsync();
                engine = own;
            }

            // An empty rule set rather than the user's keywords: this page does
            // not raise alerts, and matching them would cost time and produce
            // results nothing consumes.
            var pipeline = new ProcessingPipeline(
                engine, new AlertRules([]), folders: null, useFailedFolder: false);

            for (var i = 0; i < paths.Count; i++)
            {
                token.ThrowIfCancellationRequested();

                // Only when borrowing the live engine: monitoring can recycle
                // it out from under a long batch (see MonitoringService's
                // engine-recycle handling), and the swap must be picked up
                // before the next file or this pipeline keeps calling into
                // an engine that has since been disposed. A file already in
                // flight is unaffected -- disposal waits for it to finish.
                if (borrowed is not null)
                {
                    var live = MonitoringService.Instance.Engine;
                    if (live is not null) pipeline.Engine = live;
                }

                var name = Path.GetFileName(paths[i]);
                StatusText.Text = paths.Count == 1
                    ? $"Transcribing {name}..."
                    : $"Transcribing {i + 1} of {paths.Count}: {name}";

                try
                {
                    var recording = new DiscoveredRecording(
                        paths[i],
                        RecordingFilename.Parse(paths[i]),
                        new FileInfo(paths[i]).Length);

                    var result = await pipeline.ProcessAsync(recording, token);

                    Append(result);
                    done++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // One unreadable file must not lose the rest of the batch,
                    // or the work already done. Say which file and carry on.
                    AppendLine($"[{name} could not be read: {ex.Message}]");
                }
            }

            StatusText.Text = done == paths.Count
                ? $"Finished {done} file(s)."
                : $"Finished {done} of {paths.Count} file(s).";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = done == 0
                ? "Cancelled."
                : $"Cancelled after {done} file(s). What was transcribed is below.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            if (own is not null) await own.DisposeAsync();

            _cancel?.Dispose();
            _cancel = null;

            SetBusy(false);
            CopyButton.IsEnabled = _output.Length > 0;
            ResultHeader.Text = done > 0 ? $"Transcript — {done} file(s)" : "Transcript";
        }
    }

    /// <summary>
    /// Loads a model for this page alone, when monitoring is not running.
    /// </summary>
    /// <remarks>
    /// Mirrors what MonitoringService does at start, including the capability
    /// check. The check comes first so a machine without a usable GPU gets the
    /// real explanation rather than a native failure blamed on the model file.
    /// </remarks>
    private static async Task<TranscriptionEngine> LoadEngineAsync()
    {
        var check = SystemCapabilities.Check();
        if (!check.MeetsRequirements) throw new InvalidOperationException(check.Explanation);

        var settings = AppSettings.Load();
        var modelFolder = settings.EffectiveModelFolder;

        var catalog = await ModelCatalog.LoadAsync(Path.Combine(modelFolder, "models.json"));
        var manager = new ModelManager(catalog, new ModelDownloader(Http), modelFolder);
        var modelPath = await manager.ResolveAsync(settings.ModelId);

        TranscriptionEngine.SelectBackend(Backend.Vulkan);

        // Loading blocks for several seconds; keeping it off the UI thread is
        // what stops the window greying out.
        return await Task.Run(() => new TranscriptionEngine(modelPath, Environment.ProcessorCount));
    }

    /// <summary>
    /// Adds one finished recording to the card.
    /// </summary>
    /// <remarks>
    /// Labelled with the time when the filename carried one, and with the
    /// filename when it did not -- an arbitrary file picked off a desktop has
    /// no timestamp to show, and printing a fabricated one would be worse than
    /// printing none.
    /// </remarks>
    private void Append(ProcessedRecording result)
    {
        var meta = result.Recording.Metadata;

        var label = meta.Timestamp is { } stamp
            ? stamp.ToString("HH:mm:ss")
            : meta.FileName;

        var who = meta.RadioId is not null ? $"  ·  Unit {meta.RadioId}"
                : meta.TalkgroupId is not null ? $"  ·  Talkgroup {meta.TalkgroupId}"
                : "";

        var flag = result.Rough ? "  ·  partial" : "";

        var text = result.IsEmpty ? "(no speech detected)" : result.Text;

        AppendLine($"{label}{who}{flag}");
        AppendLine(text);
        AppendLine("");
    }

    private void AppendLine(string line)
    {
        _output.AppendLine(line);

        // Rebuilt rather than appended to, because TextBlock.Text is a string
        // and there is no cheaper way; a batch is tens of clips, not thousands.
        OutputText.Text = _output.ToString().TrimEnd();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(_output.ToString().TrimEnd());

        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);

        StatusText.Text = "Copied to the clipboard.";
    }

    private void SetBusy(bool busy)
    {
        Busy.IsActive = busy;
        ChooseButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
    }
}
