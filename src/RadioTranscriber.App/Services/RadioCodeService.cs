// ---------------------------------------------------------------------------
// RadioCodeService.cs
//
// Holds the loaded code book so transcript cards can gloss codes without
// re-reading and re-compiling the file for every line drawn.
// ---------------------------------------------------------------------------

using RadioTranscriber.Core;

namespace RadioTranscriber.App.Services;

public static class RadioCodeService
{
    private static RadioCodeBook? _book;

    /// <summary>
    /// The current code book, loaded on first use.
    /// </summary>
    /// <remarks>
    /// Cached because compiling the match patterns is not free and
    /// <see cref="RadioCodeBook.FindInText"/> runs once per transcript line
    /// rendered -- potentially hundreds of times when a page loads.
    /// </remarks>
    public static RadioCodeBook Current => _book ??= RadioCodeBook.Load();

    /// <summary>Re-reads the file after the user edits it.</summary>
    public static void Reload() => _book = RadioCodeBook.Load();
}
