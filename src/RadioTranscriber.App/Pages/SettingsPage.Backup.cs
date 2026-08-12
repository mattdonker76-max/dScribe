// ---------------------------------------------------------------------------
// SettingsPage.Backup.cs
//
// The backup, restore and start-over half of the Settings page, split into its
// own file because it is the part that can destroy data and deserves to be
// read on its own.
//
// The rule running through all of it: nothing irreversible happens without the
// user typing or clicking through a dialog that says plainly what will be lost,
// and every destructive action offers to take a backup first.
// ---------------------------------------------------------------------------

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RadioTranscriber.App.Services;
using RadioTranscriber.Core.Data;
using Windows.Storage.Pickers;

namespace RadioTranscriber.App.Pages;

public sealed partial class SettingsPage
{
    private void LoadBackupSettings()
    {
        BackupIncludeAudioCheck.IsChecked = false;
        AutoBackupCheck.IsChecked = _settings.AutoBackupEnabled;
        BackupIntervalBox.Value = _settings.AutoBackupIntervalDays;
        BackupKeepBox.Value = _settings.AutoBackupKeep;
        AutoBackupAudioCheck.IsChecked = _settings.AutoBackupIncludeAudio;

        ShowAutoBackupStatus();
    }

    private void SaveBackupSettings()
    {
        _settings.AutoBackupEnabled = AutoBackupCheck.IsChecked == true;
        _settings.AutoBackupIntervalDays = BackupIntervalBox.Value is > 0 and not double.NaN
            ? (int)BackupIntervalBox.Value : 7;
        _settings.AutoBackupKeep = BackupKeepBox.Value is > 0 and not double.NaN
            ? (int)BackupKeepBox.Value : 5;
        _settings.AutoBackupIncludeAudio = AutoBackupAudioCheck.IsChecked == true;
    }

    /// <summary>
    /// Reports what automatic backups have actually produced.
    /// </summary>
    /// <remarks>
    /// Showing the real files rather than just the setting: a backup feature
    /// the user cannot verify is running is one they will not trust.
    /// </remarks>
    private void ShowAutoBackupStatus()
    {
        var settings = AppSettings.Load();
        var backups = BackupScheduler.ExistingBackups(settings);

        if (backups.Count == 0)
        {
            AutoBackupStatusText.Text = settings.AutoBackupEnabled
                ? $"No automatic backups yet. They will be written to {settings.BackupFolder}"
                : "No automatic backups.";
            return;
        }

        var total = backups.Sum(b => b.Length) / 1024.0 / 1024;
        var newest = backups[0];

        AutoBackupStatusText.Text =
            $"{backups.Count} backup(s), {total:N1} MB total. " +
            $"Most recent {newest.LastWriteTime:d MMM yyyy HH:mm} in {settings.BackupFolder}";
    }

    // -----------------------------------------------------------------------
    // Export and import
    // -----------------------------------------------------------------------

    private async void OnExportBackupClick(object sender, RoutedEventArgs e) =>
        await ExportBackupAsync(BackupIncludeAudioCheck.IsChecked == true);

    /// <summary>
    /// Exports a backup, returning true only if one was actually written.
    /// </summary>
    /// <remarks>
    /// Separate from the click handler so the destructive dialogs can force
    /// <paramref name="includeAudio"/> on and await the result. A pre-deletion
    /// backup that skipped the audio would be missing precisely the thing that
    /// is about to become unrecoverable.
    /// </remarks>
    private async Task<bool> ExportBackupAsync(bool includeAudio)
    {
        var settings = AppSettings.Load();

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"radio-transcriber-backup-{DateTime.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add("Backup archive", [".zip"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSaveFileAsync();
        if (file is null) return false;

        BackupResultText.Text = "Exporting...";
        BackupResultText.Foreground = Brush("TextMutedBrush");

        try
        {
            var progress = new Progress<string>(message => BackupResultText.Text = message);

            // Off the UI thread: with audio this reads and compresses
            // thousands of files and would otherwise freeze the window.
            var manifest = await Task.Run(() => BackupArchive.Export(
                App.Database,
                file.Path,
                settings.ConfigFolder,
                settings.Folders.Transcribed,
                includeAudio,
                AppVersion,
                progress));

            var size = new FileInfo(file.Path).Length / 1024.0 / 1024;

            BackupResultText.Text =
                $"Exported {manifest.TranscriptionCount:N0} transcriptions" +
                (manifest.IncludesAudio ? $" and {manifest.AudioFileCount:N0} audio files" : "") +
                $" to {file.Path} ({size:N1} MB)";
            BackupResultText.Foreground = Brush("SuccessBrush");
            return true;
        }
        catch (Exception ex)
        {
            BackupResultText.Text = $"Export failed: {ex.Message}";
            BackupResultText.Foreground = Brush("AlertHighBrush");
            return false;
        }
    }

    private async void OnImportBackupClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        // Read the manifest before asking anything, so the dialog can describe
        // what is actually in the file rather than what we hope is.
        var manifest = BackupArchive.PeekManifest(file.Path);
        if (manifest is null)
        {
            BackupResultText.Text = "That file is not a Radio Transcriber backup.";
            BackupResultText.Foreground = Brush("AlertHighBrush");
            return;
        }

        var replace = await AskImportModeAsync(manifest);
        if (replace is null) return;

        BackupResultText.Text = "Importing...";
        BackupResultText.Foreground = Brush("TextMutedBrush");

        try
        {
            var settings = AppSettings.Load();
            var progress = new Progress<string>(message => BackupResultText.Text = message);

            var result = await Task.Run(() => BackupArchive.Import(
                App.Database,
                file.Path,
                settings.ConfigFolder,
                settings.Folders.Transcribed,
                replace.Value,
                restoreConfig: replace.Value,
                progress));

            BackupResultText.Text = replace.Value
                ? $"Restored {result.TranscriptionsAdded:N0} transcriptions" +
                  (result.AudioFilesRestored > 0 ? $" and {result.AudioFilesRestored:N0} audio files" : "") + "."
                : $"Merged: {result.TranscriptionsAdded:N0} added, {result.Skipped:N0} already present.";

            BackupResultText.Foreground = Brush("SuccessBrush");
            RefreshStorage();
        }
        catch (Exception ex)
        {
            BackupResultText.Text = $"Import failed: {ex.Message}";
            BackupResultText.Foreground = Brush("AlertHighBrush");
        }
    }

    /// <summary>
    /// Asks whether to merge or replace, describing the archive.
    /// </summary>
    /// <returns>True to replace, false to merge, null if cancelled.</returns>
    private async Task<bool?> AskImportModeAsync(BackupManifest manifest)
    {
        var current = App.Repository.GetTotals();

        var dialog = new ContentDialog
        {
            Title = "Import backup",
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"This backup was made on {manifest.CreatedAt:d MMMM yyyy 'at' HH:mm} and holds "
                             + $"{manifest.TranscriptionCount:N0} transcriptions"
                             + (manifest.IncludesAudio ? $" and {manifest.AudioFileCount:N0} audio files" : ", without audio")
                             + $".\n\nYou currently have {current.Transcriptions:N0} transcriptions.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = "Merge keeps what you have and adds anything missing.\n"
                             + "Replace deletes everything you have now, including your settings, and restores the backup instead.",
                        Style = (Style)Application.Current.Resources["MetaTextStyle"],
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            },
            PrimaryButtonText = "Merge",
            SecondaryButtonText = "Replace everything",
            CloseButtonText = "Cancel",
            // Merge is the safe option, so it is the one a stray Enter picks.
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        var result = await dialog.ShowAsync();

        return result switch
        {
            ContentDialogResult.Primary => false,
            ContentDialogResult.Secondary => true,
            _ => null,
        };
    }

    // -----------------------------------------------------------------------
    // Start over
    // -----------------------------------------------------------------------

    private async void OnClearTrafficClick(object sender, RoutedEventArgs e)
    {
        var totals = App.Repository.GetTotals();
        if (totals.Transcriptions == 0)
        {
            ClearResultText.Text = "There is no traffic to clear.";
            ClearResultText.Foreground = Brush("TextMutedBrush");
            return;
        }

        var confirmed = await ConfirmDestructiveAsync(
            "Clear traffic",
            $"This deletes {totals.Transcriptions:N0} transcriptions, {totals.Alerts:N0} alerts "
            + "and their audio files.\n\n"
            + "Your talkgroup names, unit names, alert keywords and settings are NOT "
            + "affected, and nothing waiting in Live is touched.",
            "Clear traffic");

        if (!confirmed) return;

        try
        {
            var result = await Task.Run(() => App.Repository.ClearTraffic(deleteAudio: true));

            ClearResultText.Text =
                $"Cleared {result.TranscriptionsDeleted:N0} transcriptions, {result.AlertsDeleted:N0} alerts"
                + (result.AudioDeleted > 0 ? $", {result.AudioDeleted:N0} audio files" : "") + ".";
            ClearResultText.Foreground = Brush("SuccessBrush");

            RefreshStorage();
        }
        catch (Exception ex)
        {
            ClearResultText.Text = $"Failed: {ex.Message}";
            ClearResultText.Foreground = Brush("AlertHighBrush");
        }
    }

    private async void OnFullResetClick(object sender, RoutedEventArgs e)
    {
        var totals = App.Repository.GetTotals();

        var confirmed = await ConfirmDestructiveAsync(
            "Full reset",
            $"This clears all data.\n\n"
            + $"Deleted: {totals.Transcriptions:N0} transcriptions, {totals.Alerts:N0} alerts, "
            + $"their audio files, {totals.Talkgroups:N0} talkgroups and every unit name "
            + "you have assigned.\n\n"
            + "Your settings and radio codes are kept. You will need to import "
            + "your talkgroup spreadsheet again.",
            "Reset everything");

        if (!confirmed) return;

        try
        {
            var result = await Task.Run(() => App.Repository.ResetEverything(deleteAudio: true));

            ClearResultText.Text =
                $"Reset. Removed {result.TranscriptionsDeleted:N0} transcriptions and all talkgroup and unit names.";
            ClearResultText.Foreground = Brush("SuccessBrush");

            RefreshStorage();
        }
        catch (Exception ex)
        {
            ClearResultText.Text = $"Failed: {ex.Message}";
            ClearResultText.Foreground = Brush("AlertHighBrush");
        }
    }

    /// <summary>
    /// Confirms a destructive action, offering to back up first.
    /// </summary>
    /// <remarks>
    /// The backup option is on the dialog rather than being something the user
    /// must remember to do beforehand. The moment someone is about to delete
    /// everything is exactly the moment to offer them a way back.
    /// </remarks>
    private async Task<bool> ConfirmDestructiveAsync(string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Back up first (with audio)",
            SecondaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            // Cancel is the default: a stray Enter on a destructive dialog
            // should do nothing.
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        var choice = await dialog.ShowAsync();

        if (choice == ContentDialogResult.Primary)
        {
            // Audio is forced on here regardless of the export checkbox. This
            // is the backup taken moments before the audio is deleted, so it
            // is the one that must contain it.
            //
            // Awaited, not fire-and-forget: the user must see whether the
            // export actually succeeded before deciding to delete.
            await ExportBackupAsync(includeAudio: true);

            // Deliberately not chaining into the delete. Having taken a backup
            // is not the same as having agreed to destroy the original.
            return false;
        }

        return choice == ContentDialogResult.Secondary;
    }

    private static Microsoft.UI.Xaml.Media.Brush Brush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[key];

    private static string AppVersion =>
        System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0.0";
}
