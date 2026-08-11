// ---------------------------------------------------------------------------
// SystemCapabilities.cs
//
// Works out whether this machine can actually run the transcriber.
//
// This app is GPU-only by decision (2026-08-11). CPU inference measured at
// 0.3-0.4x real time on every model worth shipping, meaning a CPU-only machine
// would fall permanently further behind the radio and never catch up. Rather
// than ship something that appears to work and then quietly drowns, we detect
// the situation up front and say so.
//
// Detecting this BEFORE trying to load a model matters for the error message.
// Without this check, a machine with no GPU fails deep inside the native
// library, and the only explanation we could offer was "this model may need a
// newer engine" -- which is wrong, and would send the user chasing the wrong fix.
// ---------------------------------------------------------------------------

using Microsoft.Win32;

namespace RadioTranscriber.EngineProto;

/// <param name="Name">The adapter's name as Windows reports it.</param>
/// <param name="SupportsVulkan">Whether it has a Vulkan driver registered.</param>
/// <param name="DriverVersion">Useful in support conversations.</param>
public sealed record GraphicsAdapter(string Name, bool SupportsVulkan, string? DriverVersion);

/// <param name="MeetsRequirements">True if this machine can run the app.</param>
/// <param name="VulkanLoaderPresent">Whether the Vulkan runtime itself is installed.</param>
/// <param name="Adapters">Every display adapter found.</param>
/// <param name="Explanation">A sentence suitable for showing to a user.</param>
public sealed record SystemCheck(
    bool MeetsRequirements,
    bool VulkanLoaderPresent,
    IReadOnlyList<GraphicsAdapter> Adapters,
    string Explanation)
{
    public IEnumerable<GraphicsAdapter> VulkanAdapters => Adapters.Where(a => a.SupportsVulkan);
}

public static class SystemCapabilities
{
    /// <summary>Registry class GUID that Windows files all display adapters under.</summary>
    private const string DisplayClassKey =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>
    /// Checks whether this machine has a GPU that can run Vulkan.
    /// </summary>
    public static SystemCheck Check()
    {
        // Guarded because the Registry APIs are Windows-only. This app is a
        // Windows desktop product, but the guard keeps the compiler happy and
        // makes the assumption explicit rather than implied.
        if (!OperatingSystem.IsWindows())
        {
            return new SystemCheck(false, false, [],
                "This application requires Windows.");
        }

        var loaderPresent = IsVulkanLoaderPresent();
        var adapters = EnumerateAdapters();
        var vulkanCapable = adapters.Where(a => a.SupportsVulkan).ToList();

        // The two failure modes need different advice, so they get different
        // messages. "Install the Vulkan runtime" is useless if there is no GPU,
        // and "buy a GPU" is wrong if the driver is simply out of date.
        var explanation = (loaderPresent, vulkanCapable.Count) switch
        {
            (_, > 0) =>
                $"Ready. Using {vulkanCapable[0].Name}.",

            (false, 0) when adapters.Count > 0 =>
                $"A graphics adapter was found ({adapters[0].Name}) but the Vulkan runtime is missing. " +
                "Updating your graphics driver from the manufacturer usually installs it.",

            (true, 0) when adapters.Count > 0 =>
                $"Your graphics adapter ({adapters[0].Name}) does not have a Vulkan driver registered. " +
                "Please install the latest graphics driver from the manufacturer's website. " +
                "This application requires a GPU and cannot run on the processor alone.",

            _ =>
                "No compatible graphics adapter was found. This application requires a GPU that " +
                "supports Vulkan and cannot run on the processor alone.",
        };

        return new SystemCheck(vulkanCapable.Count > 0, loaderPresent, adapters, explanation);
    }

    /// <summary>
    /// Is the Vulkan runtime library installed?
    /// </summary>
    /// <remarks>
    /// vulkan-1.dll is the loader: the shim that finds and dispatches to whatever
    /// GPU driver is present. It ships with graphics drivers rather than with
    /// Windows, so its absence usually means the driver was never installed or
    /// is very old.
    /// </remarks>
    private static bool IsVulkanLoaderPresent() =>
        File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));

    /// <summary>
    /// Lists display adapters and whether each has a Vulkan driver registered.
    /// </summary>
    /// <remarks>
    /// Important gotcha, learned the hard way on this machine: the OLD way of
    /// registering a Vulkan driver was a value under
    /// HKLM\SOFTWARE\Khronos\Vulkan\Drivers. That key is EMPTY on modern systems
    /// and its emptiness looks alarmingly like a broken install -- it is not.
    /// Current drivers register through the display adapter's own key, in a
    /// value called VulkanDriverName pointing at an ICD manifest. We check the
    /// modern location first and fall back to the legacy one.
    /// </remarks>
    private static List<GraphicsAdapter> EnumerateAdapters()
    {
        var adapters = new List<GraphicsAdapter>();

        if (!OperatingSystem.IsWindows()) return adapters;

        try
        {
            using var displayClass = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            if (displayClass is null) return adapters;

            foreach (var subKeyName in displayClass.GetSubKeyNames())
            {
                // Subkeys are numbered "0000", "0001", ... Anything else (such
                // as "Properties") is not an adapter.
                if (!subKeyName.All(char.IsDigit)) continue;

                using var adapterKey = displayClass.OpenSubKey(subKeyName);
                if (adapterKey?.GetValue("DriverDesc") is not string name) continue;

                var icdPath = adapterKey.GetValue("VulkanDriverName") as string;

                // The registry can name an ICD manifest that no longer exists,
                // typically after a driver rollback. Verify the file is there
                // rather than trusting the registry entry alone.
                var supportsVulkan = !string.IsNullOrWhiteSpace(icdPath)
                                     && IcdManifestExists(icdPath);

                adapters.Add(new GraphicsAdapter(
                    name,
                    supportsVulkan,
                    adapterKey.GetValue("DriverVersion") as string));
            }

            // Legacy fallback: if nothing reported Vulkan through the modern
            // mechanism but the old Khronos key has entries, an older driver is
            // registered that way and does work.
            if (!adapters.Any(a => a.SupportsVulkan) && HasLegacyVulkanRegistration())
            {
                adapters = adapters
                    .Select(a => a with { SupportsVulkan = true })
                    .ToList();
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            // Can't read the registry. Report no adapters rather than crashing;
            // the caller will surface this as "no compatible adapter found".
        }

        return adapters;
    }

    /// <summary>
    /// Checks an ICD manifest path actually exists. The value can list several
    /// paths separated by semicolons, and any one of them being present is enough.
    /// </summary>
    private static bool IcdManifestExists(string icdPath) =>
        icdPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
               .Any(File.Exists);

    private static bool HasLegacyVulkanRegistration()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\Vulkan\Drivers");
            return key?.GetValueNames().Length > 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prints a diagnostic report. Support can ask a user to run this and paste
    /// the output, which answers most "it won't start" questions immediately.
    /// </summary>
    public static void PrintReport(SystemCheck check, string modelFolder)
    {
        Console.WriteLine();
        Console.WriteLine("SYSTEM CHECK");
        Console.WriteLine("----------------------------------------------------------------------");
        Console.WriteLine($"  Operating system : {Environment.OSVersion.VersionString}");
        Console.WriteLine($"  Logical CPUs     : {Environment.ProcessorCount}");
        Console.WriteLine($"  Vulkan runtime   : {(check.VulkanLoaderPresent ? "present" : "NOT FOUND")}");
        Console.WriteLine();

        if (check.Adapters.Count == 0)
        {
            Console.WriteLine("  Graphics         : none detected");
        }
        else
        {
            Console.WriteLine("  Graphics adapters:");
            foreach (var a in check.Adapters)
            {
                var vulkan = a.SupportsVulkan ? "Vulkan OK" : "no Vulkan driver";
                var version = a.DriverVersion is null ? "" : $", driver {a.DriverVersion}";
                Console.WriteLine($"    - {a.Name}  [{vulkan}{version}]");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"  Model folder     : {modelFolder}");
        Console.WriteLine();
        Console.WriteLine($"  {(check.MeetsRequirements ? "PASS" : "FAIL")}: {check.Explanation}");
        Console.WriteLine();
    }
}
