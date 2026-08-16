using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Alerts;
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

        await LoadKeywordsAsync();
        await LoadModelsAsync();
        ShowGpu();
        RefreshStorage();
        LoadBackupSettings();
    }

    private void OnRefreshStorageClick(object sender, RoutedEventArgs e) => RefreshStorage();

    // -----------------------------------------------------------------------
    // Alert keywords
    //
    // Edited here rather than on the Alerts page, which shows what has already
    // fired. Saved on every change instead of waiting for the Save button: a
    // list is edited one row at a time, and losing a row because the page was
    // navigated away from is the kind of thing that makes people distrust an
    // app. It also means every edit goes through the same reload path.
    // -----------------------------------------------------------------------

    private readonly List<AlertKeyword> _keywords = [];

    private static readonly (string Label, AlertPriority Priority)[] PriorityOptions =
    [
        ("High", AlertPriority.High),
        ("Medium", AlertPriority.Medium),
        ("Low", AlertPriority.Low),
    ];

    private async Task LoadKeywordsAsync()
    {
        if (NewKeywordPriority.Items.Count == 0)
        {
            foreach (var (label, _) in PriorityOptions) NewKeywordPriority.Items.Add(label);
            NewKeywordPriority.SelectedIndex = 0;
        }

        var load = await AlertRules.LoadCheckedAsync(_settings.AlertsConfigPath);

        _keywords.Clear();
        _keywords.AddRange(load.Rules.Keywords);

        RenderKeywords();

        // A corrupt file is announced right where the fix is: the list below
        // shows the starter keywords now in force, and saving any change from
        // this editor rewrites the file whole.
        if (load.Problem is not null)
        {
            ShowKeywordMessage(load.Problem, "AlertHighBrush");
        }
    }

    private void RenderKeywords()
    {
        KeywordItems.Items.Clear();

        for (var i = 0; i < _keywords.Count; i++)
        {
            KeywordItems.Items.Add(KeywordRow(i));
        }

        var enabled = _keywords.Count(k => k.Enabled);
        var high = _keywords.Count(k => k.Enabled && k.Priority == AlertPriority.High);

        KeywordCountText.Text = _keywords.Count == 0
            ? "No keywords. Nothing will ever raise an alert."
            : $"{_keywords.Count} keywords, {enabled} on, {high} of those high priority.";
    }

    /// <summary>
    /// One editable row. Built by index rather than captured by value, because
    /// AlertKeyword is a record: two rows holding the same word and priority
    /// compare equal, and removing "one of them" by value would remove
    /// whichever came first.
    /// </summary>
    private UIElement KeywordRow(int index)
    {
        var keyword = _keywords[index];

        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var enabled = new CheckBox
        {
            IsChecked = keyword.Enabled,
            MinWidth = 0,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        enabled.Checked += async (_, _) => await SetKeywordAsync(index, k => k with { Enabled = true });
        enabled.Unchecked += async (_, _) => await SetKeywordAsync(index, k => k with { Enabled = false });
        Grid.SetColumn(enabled, 0);
        grid.Children.Add(enabled);

        var text = new TextBlock
        {
            Text = keyword.Keyword,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                keyword.Enabled ? "TextPrimaryBrush" : "TextDimBrush"],
        };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var priority = new ComboBox { Width = 110, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, _) in PriorityOptions) priority.Items.Add(label);
        priority.SelectedIndex = Math.Max(0,
            Array.FindIndex(PriorityOptions, p => p.Priority == keyword.Priority));

        // Attached after setting SelectedIndex, or populating the box would
        // fire the handler and save on every row during a render.
        priority.SelectionChanged += async (_, _) =>
        {
            if (priority.SelectedIndex < 0) return;
            var chosen = PriorityOptions[priority.SelectedIndex].Priority;
            await SetKeywordAsync(index, k => k with { Priority = chosen });
        };
        Grid.SetColumn(priority, 2);
        grid.Children.Add(priority);

        var remove = new Button
        {
            Content = "remove",
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        remove.Click += async (_, _) =>
        {
            if (index >= _keywords.Count) return;
            _keywords.RemoveAt(index);
            RenderKeywords();
            await PersistKeywordsAsync();
        };
        Grid.SetColumn(remove, 3);
        grid.Children.Add(remove);

        return grid;
    }

    private async Task SetKeywordAsync(int index, Func<AlertKeyword, AlertKeyword> change)
    {
        if (index < 0 || index >= _keywords.Count) return;

        var updated = change(_keywords[index]);
        if (updated == _keywords[index]) return;

        _keywords[index] = updated;

        // Re-render so the dimming of a disabled row follows the checkbox.
        RenderKeywords();
        await PersistKeywordsAsync();
    }

    private void OnNewKeywordKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;

        e.Handled = true;
        OnAddKeywordClick(sender, e);
    }

    private async void OnAddKeywordClick(object sender, RoutedEventArgs e)
    {
        var text = NewKeywordBox.Text.Trim();
        if (text.Length == 0) return;

        if (_keywords.Any(k => string.Equals(k.Keyword, text, StringComparison.OrdinalIgnoreCase)))
        {
            ShowKeywordMessage($"\"{text}\" is already in the list.", "WarningBrush");
            return;
        }

        var priority = PriorityOptions[Math.Max(0, NewKeywordPriority.SelectedIndex)].Priority;

        // Newest first, so a word just added is visible without scrolling a
        // list that may be thirty rows long.
        _keywords.Insert(0, new AlertKeyword(text, priority));
        NewKeywordBox.Text = "";

        RenderKeywords();
        await PersistKeywordsAsync();
    }

    private async void OnRestoreKeywordsClick(object sender, RoutedEventArgs e)
    {
        // Confirmed because it discards everything the user has built up, and
        // there is no undo.
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Restore the starter list?",
            Content = $"This replaces all {_keywords.Count} keywords with the "
                    + "original starter list. Anything you have added or removed will be lost.",
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        _keywords.Clear();
        _keywords.AddRange(AlertRules.Default.Keywords);

        RenderKeywords();
        await PersistKeywordsAsync();
    }

    private async Task PersistKeywordsAsync()
    {
        try
        {
            await AlertRules.SaveAsync(
                _settings.AlertsConfigPath,
                _keywords,
                AlertSoundCheck.IsChecked == true,
                AlertNotificationCheck.IsChecked == true);

            var reloadProblem = await MonitoringService.Instance.ReloadAlertRulesAsync();

            // Just-saved bytes failing to load back would mean the editor and
            // the loader disagree about the format -- a bug, and one the user
            // must hear about, since the rules on screen would not be the
            // rules in force.
            if (reloadProblem is not null)
            {
                ShowKeywordMessage(reloadProblem, "AlertHighBrush");
            }
            else
            {
                ShowKeywordMessage(
                    MonitoringService.Instance.IsRunning
                        ? "Saved, and applied to the session already running."
                        : "Saved.",
                    "TextDimBrush");
            }
        }
        catch (Exception ex)
        {
            // Reported rather than swallowed: the list on screen would
            // otherwise show keywords that are not actually in force.
            ShowKeywordMessage($"Could not save the keywords: {ex.Message}", "AlertHighBrush");
        }
    }

    private void ShowKeywordMessage(string message, string brushKey)
    {
        KeywordResultText.Text = message;
        KeywordResultText.Foreground =
            (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[brushKey];
        KeywordResultText.Visibility = Visibility.Visible;
    }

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

    // -----------------------------------------------------------------------
    // Unit logbook round trip
    //
    // The logbook is not a table: it is a view over the traffic joined to what
    // the user has written about each unit. Only the name and notes are theirs
    // to edit, so only those come back. Everything else is exported as context
    // because deciding what to call a unit means knowing how often it talks and
    // where -- and a column that looks editable but silently is not would be
    // worse than no column at all.
    // -----------------------------------------------------------------------

    private async void OnExportLogbookClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var units = App.Repository.GetUnitLogbook();

            if (units.Count == 0)
            {
                ShowLogbookMessage("No units yet. Nothing to export.", "WarningBrush");
                return;
            }

            var path = await ExportService.SaveCsvAsync(
                Core.Export.CsvReport.UnitLogbook(units), "unit-logbook");

            ShowLogbookMessage(
                path is null
                    ? "Export cancelled."
                    : $"Exported {units.Count:N0} units to {Path.GetFileName(path)}.",
                path is null ? "TextDimBrush" : "SuccessBrush");
        }
        catch (Exception ex)
        {
            ShowLogbookMessage($"Could not export: {ex.Message}", "AlertHighBrush");
        }
    }

    /// <summary>
    /// Imports an edited logbook, after showing what it would change.
    /// </summary>
    /// <remarks>
    /// The confirmation is not ceremony. This writes over names the user may
    /// have built up over weeks, from a file edited in a spreadsheet, and a
    /// spreadsheet edit goes wrong in ways nobody notices until afterwards: a
    /// sort that moved one column, a find and replace that emptied more than
    /// intended, the wrong tab saved. Counting the clears separately matters
    /// most -- that is the number that reveals an accident.
    /// </remarks>
    private async void OnImportLogbookClick(object sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync(".csv");
        if (path is null) return;

        try
        {
            var plan = Core.Data.UnitLogbookImport.Plan(
                await File.ReadAllTextAsync(path),
                App.Repository.GetUnitLogbook());

            if (plan.Skipped > 0 && !plan.ChangesAnything)
            {
                ShowLogbookMessage(
                    $"Nothing imported: {plan.Skipped:N0} row(s) had no readable unit ID. "
                  + "The file needs a radio_id column.",
                    "AlertHighBrush");
                return;
            }

            if (!plan.ChangesAnything)
            {
                ShowLogbookMessage("That file matches what is already stored. Nothing to do.", "TextDimBrush");
                return;
            }

            var summary = new System.Text.StringBuilder();
            if (plan.Updated > 0) summary.AppendLine($"{plan.Updated:N0} unit(s) renamed or re-noted");
            if (plan.New > 0) summary.AppendLine($"{plan.New:N0} unit(s) added");
            if (plan.Cleared > 0) summary.AppendLine($"{plan.Cleared:N0} unit(s) will have a name or note REMOVED");
            if (plan.Unchanged > 0) summary.AppendLine($"{plan.Unchanged:N0} unchanged");
            if (plan.Skipped > 0) summary.AppendLine($"{plan.Skipped:N0} row(s) skipped, no readable unit ID");

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Import this logbook?",
                Content = summary.ToString().TrimEnd(),
                PrimaryButtonText = "Import",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                ShowLogbookMessage("Import cancelled. Nothing was changed.", "TextDimBrush");
                return;
            }

            var written = App.Repository.UpsertRadios(Core.Data.UnitLogbookImport.ToEntries(plan));

            ShowLogbookMessage($"Imported. {written:N0} unit(s) updated.", "SuccessBrush");
        }
        catch (Exception ex)
        {
            ShowLogbookMessage($"Could not import: {ex.Message}", "AlertHighBrush");
        }
    }

    private void ShowLogbookMessage(string message, string brushKey)
    {
        LogbookResultText.Text = message;
        LogbookResultText.Foreground =
            (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[brushKey];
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
