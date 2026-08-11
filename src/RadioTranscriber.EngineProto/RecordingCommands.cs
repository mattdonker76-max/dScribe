// ---------------------------------------------------------------------------
// RecordingCommands.cs
//
// Console diagnostics for filename parsing. Presentation only -- the parsing
// itself lives in Recordings/RecordingFilename.cs.
//
// This exists because a filename parser is exactly the kind of code that looks
// correct and silently mishandles 2% of real input. Running it across every
// recording on disk and printing what it found is how that gets caught.
// ---------------------------------------------------------------------------

using RadioTranscriber.EngineProto.Recordings;

namespace RadioTranscriber.EngineProto;

public static class RecordingCommands
{
    public static int ParseCheck(string folder)
    {
        if (!Directory.Exists(folder))
        {
            Console.Error.WriteLine($"Folder not found: {folder}");
            return 1;
        }

        var files = new DirectoryInfo(folder)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => f.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase)
                        || f.Extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (files.Count == 0)
        {
            Console.Error.WriteLine($"No recordings found under: {folder}");
            return 1;
        }

        var parsed = files.Select(f => RecordingFilename.Parse(f.Name)).ToList();

        var trunked = parsed.Count(p => p.Mode == RecordingMode.Trunked);
        var conventional = parsed.Count(p => p.Mode == RecordingMode.Conventional);
        var unknown = parsed.Count(p => p.Mode == RecordingMode.Unknown);
        var patches = parsed.Count(p => p.IsPatch);
        var noRadio = parsed.Count(p => p.Mode == RecordingMode.Trunked && p.RadioId is null);
        var versioned = parsed.Count(p => p.Version is not null);
        var noTimestamp = parsed.Count(p => p.Timestamp is null);

        Console.WriteLine();
        Console.WriteLine("FILENAME PARSE CHECK");
        Console.WriteLine("----------------------------------------------------------------------");
        Console.WriteLine($"  Folder            : {folder}");
        Console.WriteLine($"  Recordings        : {files.Count:N0}");
        Console.WriteLine();
        Console.WriteLine($"  Trunked           : {trunked:N0}");
        Console.WriteLine($"  Conventional      : {conventional:N0}");
        Console.WriteLine($"  UNPARSED          : {unknown:N0}");
        Console.WriteLine();
        Console.WriteLine($"  Patch talkgroups  : {patches:N0}");
        Console.WriteLine($"  No source radio   : {noRadio:N0}");
        Console.WriteLine($"  Same-second (_Vn) : {versioned:N0}");
        Console.WriteLine($"  Missing timestamp : {noTimestamp:N0}");
        Console.WriteLine();

        // Distinct systems and talkgroups tell us the parse produced sensible
        // values, not just that it matched. A regex can match and still extract
        // rubbish.
        var systems = parsed
            .Where(p => p.Mode != RecordingMode.Unknown)
            .Select(p => p.SystemName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Console.WriteLine($"  Distinct systems  : {systems.Count}");
        foreach (var s in systems.Take(5)) Console.WriteLine($"    - {s}");
        if (systems.Count > 5) Console.WriteLine($"    ... and {systems.Count - 5} more");
        Console.WriteLine();

        var talkgroups = parsed
            .Where(p => p.TalkgroupId is not null)
            .GroupBy(p => p.TalkgroupId!.Value)
            .OrderByDescending(g => g.Count())
            .ToList();

        Console.WriteLine($"  Distinct talkgroups: {talkgroups.Count}  (busiest first)");
        foreach (var g in talkgroups.Take(8))
        {
            var patchNote = g.First().IsPatch ? " [patch]" : "";
            Console.WriteLine($"    TG {g.Key,-8} {g.Count(),5:N0} calls{patchNote}");
        }
        Console.WriteLine();

        var radios = parsed.Where(p => p.RadioId is not null).Select(p => p.RadioId!.Value).Distinct().Count();
        Console.WriteLine($"  Distinct radios   : {radios:N0}");

        var timestamps = parsed.Where(p => p.Timestamp is not null).Select(p => p.Timestamp!.Value).ToList();
        if (timestamps.Count > 0)
        {
            Console.WriteLine($"  Date range        : {timestamps.Min():yyyy-MM-dd HH:mm} to {timestamps.Max():yyyy-MM-dd HH:mm}");
        }
        Console.WriteLine();

        // Any patches found: show them, since these are the files the Python
        // version misclassifies.
        var patchExamples = parsed.Where(p => p.IsPatch).Take(3).ToList();
        if (patchExamples.Count > 0)
        {
            Console.WriteLine("  PATCH EXAMPLES (misfiled as conventional by the Python version):");
            foreach (var p in patchExamples)
            {
                Console.WriteLine($"    {p.DisplayLabel}   radio={p.RadioId?.ToString() ?? "none"}");
            }
            Console.WriteLine();
        }

        // Anything unparsed is a bug. Print them so they can be fixed, rather
        // than reporting a percentage and moving on.
        if (unknown > 0)
        {
            Console.WriteLine("  UNPARSED FILES:");
            foreach (var p in parsed.Where(p => p.Mode == RecordingMode.Unknown).Take(20))
            {
                Console.WriteLine($"    {p.FileName}");
            }
            Console.WriteLine();
        }

        var ok = unknown == 0 && noTimestamp == 0;
        Console.WriteLine(ok
            ? "  PASS: every recording parsed, every timestamp read."
            : "  FAIL: some recordings did not parse. See above.");
        Console.WriteLine();

        return ok ? 0 : 1;
    }
}
