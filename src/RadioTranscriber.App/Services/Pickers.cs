// ---------------------------------------------------------------------------
// Pickers.cs
//
// Every file/folder dialog in the app goes through here.
//
// This wraps the Windows App SDK pickers (Microsoft.Windows.Storage.Pickers),
// not the old UWP ones (Windows.Storage.Pickers). The old pickers are brokered
// through a per-user shell service that refuses elevated callers: run the app
// as administrator and every picker throws COMException 0x80004005 (E_FAIL)
// instead of opening -- with InitializeWithWindow wired perfectly correctly.
// That is exactly what happened on 2026-08-16, and the crash log was the only
// witness. The App SDK pickers take the owning window in their constructor
// and work at any elevation.
//
// Two rules this file enforces:
//  - callers get plain paths, because a path is all any caller ever wanted;
//  - a picker that fails to open says so on screen, not just in crash.log.
//    "The button does nothing" is the worst failure shape a UI has.
// ---------------------------------------------------------------------------

using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace RadioTranscriber.App.Services;

public static class Pickers
{
    // Null-forgiving: a picker can only be reached from a button inside the
    // main window, which exists by then.
    private static Microsoft.UI.WindowId OwnerId => App.Main!.AppWindow.Id;

    /// <returns>The chosen folder's path, or null if cancelled.</returns>
    public static async Task<string?> PickFolderAsync()
    {
        try
        {
            var picker = new FolderPicker(OwnerId)
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder,
            };
            var result = await picker.PickSingleFolderAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            await ReportAsync(ex);
            return null;
        }
    }

    /// <returns>The chosen file's path, or null if cancelled.</returns>
    public static async Task<string?> PickFileAsync(params string[] extensions)
    {
        try
        {
            var picker = new FileOpenPicker(OwnerId)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);

            var result = await picker.PickSingleFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            await ReportAsync(ex);
            return null;
        }
    }

    /// <returns>The chosen files' paths; empty if cancelled.</returns>
    public static async Task<IReadOnlyList<string>> PickFilesAsync(params string[] extensions)
    {
        try
        {
            var picker = new FileOpenPicker(OwnerId)
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);

            var results = await picker.PickMultipleFilesAsync();
            return results is null ? [] : results.Select(r => r.Path).ToList();
        }
        catch (Exception ex)
        {
            await ReportAsync(ex);
            return [];
        }
    }

    /// <param name="typeName">Shown in the save dialog's type dropdown.</param>
    /// <param name="extension">With the dot: ".html".</param>
    /// <returns>The path to save to, or null if cancelled.</returns>
    public static async Task<string?> PickSaveAsync(string typeName, string extension, string suggestedName)
    {
        try
        {
            var picker = new FileSavePicker(OwnerId)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = suggestedName,
                DefaultFileExtension = extension,
            };
            picker.FileTypeChoices.Add(typeName, [extension]);

            var result = await picker.PickSaveFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            await ReportAsync(ex);
            return null;
        }
    }

    /// <summary>
    /// Puts a failed picker on screen, then swallows it.
    /// </summary>
    /// <remarks>
    /// The pick calls sit inside async void event handlers, where a thrown
    /// exception goes to the crash log and the user sees a button that does
    /// nothing. Every caller already treats null/empty as "the user cancelled",
    /// so showing the error and returning the cancelled shape keeps them all
    /// safe without each needing its own try/catch.
    /// </remarks>
    private static async Task ReportAsync(Exception ex)
    {
        try
        {
            File.AppendAllText(App.CrashLogPath,
                $"""

                ===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====
                A file picker failed to open (shown to the user):
                {ex}

                """);

            await new ContentDialog
            {
                XamlRoot = App.Main!.Content.XamlRoot,
                Title = "The file dialog could not open",
                Content = $"Windows refused to open the file dialog.\n\n{ex.Message}",
                CloseButtonText = "OK",
            }.ShowAsync();
        }
        catch (Exception)
        {
            // A second dialog may already be open, or the window may be
            // closing. The error is in crash.log either way; reporting must
            // not become a new crash.
        }
    }
}
