using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;
using RadioTranscriber.Core.Recordings;
using Windows.Storage.Pickers;

namespace RadioTranscriber.App.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly (string Label, int Days)[] RetentionOptions =
    [
        ("Delete immediately", 0),
        ("Keep 1 day", 1),
        ("Keep 7 days", 7),
        ("Keep 14 days", 14),
        ("Keep 30 days", 30),
    ];

    private readonly List<string> _modelIds = [];
    private AppSettings _settings = new();

    public SettingsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Load();
    }

    private async void Load()
    {
        _settings = AppSettings.Load();

        FolderBox.Text = _settings.EffectiveRecordingsRoot;
        ModelFolderBox.Text = _settings.ModelFolder;
        UseFailedFolderCheck.IsChecked = _settings.UseFailedFolder;
        ShowFolderLayout();

        MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTray;
        AutoStartMonitoringCheck.IsChecked = _settings.AutoStartMonitoring;
        AlertSoundCheck.IsChecked = _settings.AlertSoundEnabled;
        AlertNotificationCheck.IsChecked = _settings.AlertNotificationsEnabled;

        // Read from the registry rather than the settings file: the user may
        // have removed the entry through Windows' own Startup Apps screen, and
        // the checkbox must reflect reality rather than what we last wrote.
        StartWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();

        RetentionCombo.Items.Clear();
        foreach (var (label, _) in RetentionOptions) RetentionCombo.Items.Add(label);
        RetentionCombo.SelectedIndex = Math.Max(0,
            Array.FindIndex(RetentionOptions, o => o.Days == _settings.AudioRetentionDays));

        var bySize = _settings.RetentionMode == "size";
        RetentionByDays.IsChecked = !bySize;
        RetentionBySize.IsChecked = bySize;
        RetentionSizeBox.Value = _settings.AudioRetentionGigabytes;

        DailyDigestCheck.IsChecked = _settings.DailyDigestEnabled;

        // TimePicker wants a TimeSpan; the setting is stored as text so the
        // file stays hand-editable.
        DigestTimePicker.Time = _settings.DailyDigestTime;

        await LoadModelsAsync();
        ShowGpu();
        RefreshStorage();
        LoadBackupSettings();
    }

    private void OnRefreshStorageClick(object sender, RoutedEventArgs e) => RefreshStorage();

    /// <summary>
    /// Writes yesterday's digest immediately, so the user can see what the
    /// feature produces without waiting until tomorrow morning.
    /// </summary>
    private void OnGenerateDigestClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var yesterday = DateTime.Today.AddDays(-1);

            // Overwrite, because this is an explicit request rather than the
            // scheduled run: the user pressing the button expects a file.
            var path = DigestScheduler.Instance.Generate(AppSettings.Load(), yesterday, overwrite: true);

            if (path is null)
            {
                DigestResultText.Text = $"No traffic recorded on {yesterday:d MMM yyyy}, so no digest was written.";
                DigestResultText.Foreground =
                    (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextMutedBrush"];
                return;
            }

            DigestResultText.Text = $"Written to {path}";
            DigestResultText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SuccessBrush"];

            ExportService.Open(path);
        }
        catch (Exception ex)
        {
            DigestResultText.Text = $"Could not write the digest: {ex.Message}";
            DigestResultText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AlertHighBrush"];
        }
    }

    /// <summary>
    /// Spells out the four subfolders.
    /// </summary>
    /// <remarks>
    /// Shown in full because the user has to point their SDR software at the
    /// Live folder by hand. Telling them the root and leaving them to guess
    /// the subfolder name is exactly the sort of thing that ends in an empty
    /// Dashboard and a confused evening.
    /// </remarks>
    private void ShowFolderLayout()
    {
        var folders = new RecordingFolders(
            string.IsNullOrWhiteSpace(FolderBox.Text) ? RecordingFolders.DefaultRoot : FolderBox.Text);

        LiveFolderText.Text = $"Live         {folders.Live}      <- point your SDR software here";
        TranscribedFolderText.Text = $"Transcribed  {folders.Transcribed}";
        FailedFolderText.Text = $"Failed       {folders.Failed}";
        DigestFolderText.Text = $"Daily Digest {folders.DailyDigest}";
    }

    /// <summary>
    /// Shows where the disk is going.
    /// </summary>
    /// <remarks>
    /// Carried over from the Python Settings panel, which reported per-folder
    /// counts and sizes. Audio is almost all of it -- transcripts are text and
    /// the database stays small -- so seeing the split is what makes the
    /// retention setting meaningful rather than an abstract choice.
    /// </remarks>
    private void RefreshStorage()
    {
        StorageRows.Items.Clear();

        var settings = AppSettings.Load();
        long total = 0;

        var folders = settings.Folders;

        // Waiting to be transcribed.
        var (pendingCount, pendingBytes) = folders.PendingUsage();
        total += pendingBytes;
        StorageRows.Items.Add(StorageRow("Live (pending)", pendingCount, pendingBytes, folders.Live));

        // Kept after transcription. This is what retention controls, and the
        // only audio it is allowed to delete.
        var (doneCount, doneBytes) = folders.TranscribedUsage();
        total += doneBytes;
        StorageRows.Items.Add(StorageRow("Transcribed", doneCount, doneBytes, "retention applies here"));

        var (failedCount, failedBytes) = folders.FailedUsage();
        if (failedCount > 0)
        {
            total += failedBytes;
            StorageRows.Items.Add(StorageRow("Failed", failedCount, failedBytes, "could not be transcribed"));
        }

        // Transcripts and search index.
        var dbBytes = App.Repository.GetDatabaseSizeBytes();
        total += dbBytes;
        var totals = App.Repository.GetTotals();
        StorageRows.Items.Add(StorageRow("Database", totals.Transcriptions, dbBytes, "transcripts, alerts and search index"));

        // Models are the largest single item on disk and users are often
        // surprised by them, so they are shown even though nothing here
        // manages them.
        var (modelCount, modelBytes) = FolderUsage(settings.EffectiveModelFolder, "*.bin");
        total += modelBytes;
        StorageRows.Items.Add(StorageRow("Models", modelCount, modelBytes, settings.EffectiveModelFolder));

        StorageRows.Items.Add(StorageRow("Total", null, total, "", emphasise: true));
    }

    private static (int Count, long Bytes) FolderUsage(string? folder, string pattern = "*")
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return (0, 0);

        try
        {
            var files = new DirectoryInfo(folder).EnumerateFiles(pattern, SearchOption.TopDirectoryOnly).ToList();
            return (files.Count, files.Sum(f => f.Length));
        }
        catch (IOException)
        {
            return (0, 0);
        }
    }

    private static Grid StorageRow(string label, long? count, long bytes, string detail, bool emphasise = false)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var name = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = emphasise ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                emphasise ? "TextPrimaryBrush" : "TextSecondaryBrush"],
        };
        Grid.SetColumn(name, 0);
        grid.Children.Add(name);

        var size = new TextBlock
        {
            Text = FormatBytes(bytes),
            FontSize = 12,
            FontWeight = emphasise ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextPrimaryBrush"],
        };
        Grid.SetColumn(size, 1);
        grid.Children.Add(size);

        var extra = count is null ? detail : $"{count:N0} files  ·  {detail}";
        var note = new TextBlock
        {
            Text = extra,
            Style = (Style)Application.Current.Resources["MetaTextStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(note, 2);
        grid.Children.Add(note);

        return grid;
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):N1} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):N0} MB",
        >= 1024 => $"{bytes / 1024.0:N0} KB",
        _ => $"{bytes} B",
    };

    private async Task LoadModelsAsync()
    {
        var modelFolder = _settings.EffectiveModelFolder;

        var catalog = await ModelCatalog.LoadAsync(Path.Combine(modelFolder, "models.json"));
        var manager = new ModelManager(catalog, new ModelDownloader(new HttpClient()), modelFolder);
        var installed = manager.ListInstalled()
            .Select(i => Path.GetFileName(i.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        ModelCombo.Items.Clear();
        _modelIds.Clear();

        foreach (var model in catalog.Models)
        {
            // Say plainly which models are ready to use. Selecting one that is
            // not downloaded is allowed -- it downloads on first start -- but
            // the user should know that is what will happen.
            var state = installed.Contains(model.FileName) ? "ready" : $"{model.SizeDisplay} download";
            ModelCombo.Items.Add($"{model.DisplayName}  ({state})");
            _modelIds.Add(model.Id);
        }

        _catalog = catalog;
        _installedFiles = installed;

        var index = _modelIds.IndexOf(_settings.ModelId);
        ModelCombo.SelectedIndex = index >= 0 ? index : 0;

        UpdateModelDetail();
    }

    private ModelCatalog? _catalog;
    private HashSet<string> _installedFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shows the selected model's description, and offers to download it when
    /// it is not installed.
    /// </summary>
    private void UpdateModelDetail()
    {
        var selected = SelectedModel();
        if (selected is null) return;

        ModelHelpText.Text = selected.Summary;

        var installed = _installedFiles.Contains(selected.FileName);

        DownloadButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        DownloadButton.Content = $"Download ({selected.SizeDisplay})";
    }

    private ModelInfo? SelectedModel()
    {
        if (_catalog is null) return null;
        if (ModelCombo.SelectedIndex < 0 || ModelCombo.SelectedIndex >= _modelIds.Count) return null;
        return _catalog.FindById(_modelIds[ModelCombo.SelectedIndex]);
    }

    private void OnModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateModelDetail();
    }

    /// <summary>
    /// Downloads the selected model, showing progress.
    /// </summary>
    /// <remarks>
    /// The download itself lives in Core and is shared with the console tool.
    /// This only supplies an IProgress implementation that drives a progress
    /// bar instead of printing a line -- which is exactly the seam the model
    /// service was designed around.
    /// </remarks>
    private async void OnDownloadModelClick(object sender, RoutedEventArgs e)
    {
        var model = SelectedModel();
        if (model is null || _catalog is null) return;

        DownloadButton.IsEnabled = false;
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadStatusText.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;

        var progress = new Progress<DownloadProgress>(p =>
        {
            DownloadProgress.Value = p.Percent ?? 0;

            var received = p.BytesReceived / (1024.0 * 1024);
            var speed = p.BytesPerSecond / (1024.0 * 1024);
            var eta = p.EstimatedRemaining is { } remaining ? $"  -  {remaining:mm\\:ss} remaining" : "";

            DownloadStatusText.Text = $"{received:F0} MB  -  {speed:F1} MB/s{eta}";
        });

        try
        {
            var manager = new ModelManager(_catalog, new ModelDownloader(new HttpClient
            {
                // Multi-gigabyte downloads exceed the default 100-second timeout.
                Timeout = Timeout.InfiniteTimeSpan,
            }), _settings.EffectiveModelFolder);

            await manager.ResolveAsync(model.Id, autoDownload: true, progress);

            DownloadStatusText.Text = "Downloaded and verified.";
            DownloadStatusText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SuccessBrush"];

            await LoadModelsAsync();
        }
        catch (Exception ex)
        {
            DownloadStatusText.Text = $"Download failed: {ex.Message}";
            DownloadStatusText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AlertHighBrush"];
        }
        finally
        {
            DownloadButton.IsEnabled = true;
            DownloadProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowGpu()
    {
        var check = SystemCapabilities.Check();

        GpuText.Text = check.MeetsRequirements
            ? $"Graphics: {check.VulkanAdapters.First().Name}"
            : check.Explanation;

        GpuText.Foreground = check.MeetsRequirements
            ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextDimBrush"]
            : (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AlertHighBrush"];
    }

    // -----------------------------------------------------------------------
    // Pickers
    //
    // WinUI 3 pickers must be told which window owns them. In UWP there was
    // only one window so the system knew; here, without InitializeWithWindow
    // the picker throws instead of opening.
    // -----------------------------------------------------------------------

    private nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(App.Main);

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null) FolderBox.Text = folder.Path;
    }

    private async void OnBrowseModelFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        ModelFolderBox.Text = folder.Path;

        // Re-scan straight away so the user sees which models that folder
        // already contains, rather than having to save and come back.
        _settings.ModelFolder = folder.Path;
        await LoadModelsAsync();
    }

    private async Task<string?> PickFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private async void OnImportTalkgroupsClick(object sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync(".xlsx", ".xls");
        if (path is null) return;

        RunImport(() =>
        {
            var entries = TalkgroupImporter.ReadTalkgroups(path);
            var count = App.Repository.UpsertTalkgroups(entries);
            return $"Imported {count:N0} talkgroups.";
        });
    }

    private async void OnImportRadiosClick(object sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync(".xlsx", ".xls");
        if (path is null) return;

        RunImport(() =>
        {
            var entries = TalkgroupImporter.ReadRadios(path);
            var count = App.Repository.UpsertRadios(entries);
            return $"Imported {count:N0} radio IDs.";
        });
    }

    private async void OnImportHistoryClick(object sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync(".json");
        if (path is null) return;

        RunImport(() =>
        {
            var result = new LegacyImporter(App.Database).ImportTranscriptions(path);
            return $"Imported {result.Imported:N0} transcriptions " +
                   $"({result.Skipped:N0} already present, {result.Alerts:N0} alerts).";
        });
    }

    /// <summary>
    /// Runs an import and reports the outcome in place.
    /// </summary>
    /// <remarks>
    /// Import failures are shown rather than thrown: a user picking the wrong
    /// spreadsheet is an ordinary mistake, not a crash.
    /// </remarks>
    private void RunImport(Func<string> import)
    {
        try
        {
            ImportResultText.Text = import();
            ImportResultText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SuccessBrush"];
        }
        catch (Exception ex)
        {
            ImportResultText.Text = $"Import failed: {ex.Message}";
            ImportResultText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AlertHighBrush"];
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _settings.RecordingsRoot = FolderBox.Text;
        _settings.UseFailedFolder = UseFailedFolderCheck.IsChecked == true;
        _settings.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        _settings.AutoStartMonitoring = AutoStartMonitoringCheck.IsChecked == true;
        _settings.AlertSoundEnabled = AlertSoundCheck.IsChecked == true;
        _settings.AlertNotificationsEnabled = AlertNotificationCheck.IsChecked == true;

        // The registry entry is not part of the settings file, so it is applied
        // separately. A failure here is reported rather than swallowed: the
        // checkbox would otherwise claim something untrue.
        var wantStartup = StartWithWindowsCheck.IsChecked == true;
        if (wantStartup != StartupRegistration.IsEnabled() && !StartupRegistration.Set(wantStartup))
        {
            SaveResultText.Text = "Saved, but could not change the Windows startup entry.";
            SaveResultText.Foreground =
                (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["WarningBrush"];
            _settings.Save();
            return;
        }
        _settings.ModelFolder = ModelFolderBox.Text;

        if (ModelCombo.SelectedIndex >= 0 && ModelCombo.SelectedIndex < _modelIds.Count)
        {
            _settings.ModelId = _modelIds[ModelCombo.SelectedIndex];
        }

        if (RetentionCombo.SelectedIndex >= 0)
        {
            _settings.AudioRetentionDays = RetentionOptions[RetentionCombo.SelectedIndex].Days;
        }

        _settings.RetentionMode = RetentionBySize.IsChecked == true ? "size" : "days";
        _settings.AudioRetentionGigabytes = RetentionSizeBox.Value is > 0 and not double.NaN
            ? RetentionSizeBox.Value
            : 20;

        SaveBackupSettings();
        SaveBackupSettings();
        _settings.DailyDigestEnabled = DailyDigestCheck.IsChecked == true;
        _settings.DailyDigestTimeText = DigestTimePicker.Time.ToString(@"hh\:mm");

        _settings.Save();

        SaveResultText.Text = MonitoringService.Instance.IsRunning
            // Settings are read when monitoring starts, so a change made while
            // running has no effect until it is restarted. Saying so avoids a
            // confusing "I changed it and nothing happened".
            ? "Saved. Restart monitoring for changes to take effect."
            : "Saved.";

        SaveResultText.Foreground =
            (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SuccessBrush"];
    }
}
