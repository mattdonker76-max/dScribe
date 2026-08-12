using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core;
using RadioTranscriber.Core.Data;
using RadioTranscriber.Core.Models;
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

        FolderBox.Text = _settings.RecordingsFolder;
        ModelFolderBox.Text = _settings.ModelFolder;
        ProcessExistingCheck.IsChecked = _settings.ProcessExistingOnStart;

        RetentionCombo.Items.Clear();
        foreach (var (label, _) in RetentionOptions) RetentionCombo.Items.Add(label);
        RetentionCombo.SelectedIndex = Math.Max(0,
            Array.FindIndex(RetentionOptions, o => o.Days == _settings.AudioRetentionDays));

        await LoadModelsAsync();
        ShowGpu();
    }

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
        _settings.RecordingsFolder = FolderBox.Text;
        _settings.ProcessExistingOnStart = ProcessExistingCheck.IsChecked == true;
        _settings.ModelFolder = ModelFolderBox.Text;

        if (ModelCombo.SelectedIndex >= 0 && ModelCombo.SelectedIndex < _modelIds.Count)
        {
            _settings.ModelId = _modelIds[ModelCombo.SelectedIndex];
        }

        if (RetentionCombo.SelectedIndex >= 0)
        {
            _settings.AudioRetentionDays = RetentionOptions[RetentionCombo.SelectedIndex].Days;
        }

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
