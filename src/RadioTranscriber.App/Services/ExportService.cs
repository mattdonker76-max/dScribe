// ---------------------------------------------------------------------------
// ExportService.cs
//
// Saves a generated HTML report and offers to open it.
//
// Shared by the three export buttons so the save-and-open behaviour, the
// default filename and the error handling are identical everywhere. Three
// copies of this would drift.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using Windows.Storage.Pickers;

namespace RadioTranscriber.App.Services;

public static class ExportService
{
    /// <param name="suggestedName">Without extension; a date stamp is added.</param>
    /// <returns>The saved path, or null if the user cancelled.</returns>
    public static async Task<string?> SaveHtmlAsync(string html, string suggestedName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            // Date-stamped so repeated exports do not silently overwrite each
            // other, and so the file is self-describing once it leaves the app.
            SuggestedFileName = $"{suggestedName}-{DateTime.Now:yyyy-MM-dd}",
        };

        picker.FileTypeChoices.Add("Web page", [".html"]);

        // WinUI 3 pickers need an owning window or they throw instead of opening.
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Main));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return null;

        await File.WriteAllTextAsync(file.Path, html);
        return file.Path;
    }

    /// <summary>
    /// Saves a CSV file.
    /// </summary>
    /// <remarks>
    /// UTF-8 with a BOM. Excel assumes the system codepage for a BOM-less UTF-8
    /// file, which turns any non-ASCII character in a transcript into mojibake
    /// on open -- a small detail that makes the export look broken.
    /// </remarks>
    public static async Task<string?> SaveCsvAsync(string csv, string suggestedName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"{suggestedName}-{DateTime.Now:yyyy-MM-dd}",
        };

        picker.FileTypeChoices.Add("Comma-separated values", [".csv"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Main));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return null;

        await File.WriteAllTextAsync(file.Path, csv, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return file.Path;
    }

    /// <summary>
    /// Opens a saved report in the default browser.
    /// </summary>
    /// <remarks>
    /// UseShellExecute is required: without it .NET tries to execute the .html
    /// file directly rather than handing it to the shell, and nothing happens.
    /// </remarks>
    public static void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // The report is saved either way; failing to launch a browser is
            // not worth interrupting the user over.
        }
    }
}
