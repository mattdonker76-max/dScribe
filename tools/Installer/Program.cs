// ---------------------------------------------------------------------------
// Radio Transcriber beta installer.
//
// Sideloading an MSIX requires the signing certificate to be trusted by the
// machine. This installer carries the PUBLIC half of that certificate, puts it
// in the Trusted People store, and installs the package sitting beside it.
//
// Trusted People, not Trusted Root. Trusted People is the store Windows checks
// specifically for sideloaded app packages, so this grants exactly the trust
// needed to install this app and nothing else. Adding a certificate to Trusted
// Root would let it vouch for websites and drivers too, which is far more
// authority than a beta test warrants.
//
// Everything it does is reported and reversible, and the uninstall steps are
// printed at the end, because asking someone to trust a certificate without
// telling them how to undo it is not a fair thing to ask.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;

const string AppName = "Radio Transcriber";

Console.Title = $"Install {AppName}";
WriteHeader();

try
{
    var folder = AppContext.BaseDirectory;

    // --- Find the package ---------------------------------------------------
    var package = Directory.GetFiles(folder, "*.msix").FirstOrDefault()
                  ?? Directory.GetFiles(folder, "*.msixbundle").FirstOrDefault();

    if (package is null)
    {
        Fail($"""
            No .msix file found next to this installer.

            Both files need to be in the same folder:
              - Install {AppName}.exe   (this program)
              - RadioTranscriber.App_*.msix

            If you downloaded them separately, move them into one folder and
            run this again.
            """);
        return 1;
    }

    Console.WriteLine($"  Package : {Path.GetFileName(package)}");
    Console.WriteLine($"  Size    : {new FileInfo(package).Length / 1024.0 / 1024:N0} MB");
    Console.WriteLine();

    // --- Trust the certificate ---------------------------------------------
    Step("Trusting the signing certificate");

    var certBytes = ReadEmbeddedCertificate();
    if (certBytes is null)
    {
        Fail("This installer is damaged: its certificate is missing. Please ask for a fresh copy.");
        return 1;
    }

    using var certificate = X509CertificateLoader.LoadCertificate(certBytes);

    using (var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine))
    {
        store.Open(OpenFlags.ReadWrite);

        var already = store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, false);
        if (already.Count > 0)
        {
            Console.WriteLine("    Already trusted, nothing to do.");
        }
        else
        {
            store.Add(certificate);
            Console.WriteLine($"    Added: {certificate.Subject}");
            Console.WriteLine($"    Valid until: {certificate.NotAfter:d MMMM yyyy}");
        }

        store.Close();
    }

    Console.WriteLine();

    // --- Install the package ------------------------------------------------
    Step($"Installing {AppName}");
    Console.WriteLine("    This can take a minute. Please wait.");
    Console.WriteLine();

    // Add-AppxPackage is the supported way to install a signed MSIX. Driving it
    // through PowerShell avoids taking a dependency on the packaging APIs in a
    // tool that has to stay small and start instantly.
    var result = RunPowerShell($"Add-AppxPackage -Path \"{package}\" -ErrorAction Stop");

    if (result.ExitCode != 0)
    {
        Fail($"""
            The installation failed.

            {Summarise(result.Output)}

            Full details:
            {result.Output.Trim()}
            """);
        return 1;
    }

    Console.WriteLine();
    Console.WriteLine($"  {AppName} is installed.");
    Console.WriteLine("  You will find it in the Start menu.");
    Console.WriteLine();
    WriteUninstallNotes();
    Pause();
    return 0;
}
catch (Exception ex)
{
    Fail($"Something went wrong:\n\n{ex.Message}");
    return 1;
}

// ---------------------------------------------------------------------------

static void WriteHeader()
{
    Console.WriteLine();
    Console.WriteLine("  ===========================================");
    Console.WriteLine($"   Install {AppName}  (beta)");
    Console.WriteLine("  ===========================================");
    Console.WriteLine();
    Console.WriteLine("  This will:");
    Console.WriteLine("    1. Trust the certificate this app was signed with");
    Console.WriteLine("    2. Install the app");
    Console.WriteLine();
}

static void Step(string text)
{
    Console.ForegroundColor = ConsoleColor.Cyan;
    Console.WriteLine($"  {text}...");
    Console.ResetColor();
}

static void Fail(string message)
{
    Console.WriteLine();
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("  FAILED");
    Console.ResetColor();
    Console.WriteLine();

    foreach (var line in message.Split('\n')) Console.WriteLine($"  {line.TrimEnd()}");

    Console.WriteLine();
    Pause();
}

static void Pause()
{
    Console.WriteLine("  Press any key to close.");
    try { Console.ReadKey(true); } catch (InvalidOperationException) { /* no console */ }
}

static byte[]? ReadEmbeddedCertificate()
{
    using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RadioTranscriber.cer");
    if (stream is null) return null;

    using var memory = new MemoryStream();
    stream.CopyTo(memory);
    return memory.ToArray();
}

static (int ExitCode, string Output) RunPowerShell(string command)
{
    var info = new ProcessStartInfo
    {
        FileName = "powershell.exe",
        // Bypass because the machine's execution policy is none of this
        // installer's business and would otherwise block a legitimate install.
        Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command}\"",
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
    };

    using var process = Process.Start(info);
    if (process is null) return (1, "Could not start PowerShell.");

    var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
    process.WaitForExit();

    return (process.ExitCode, output);
}

/// <summary>
/// Turns the most common Add-AppxPackage failures into something a
/// non-developer can act on.
/// </summary>
static string Summarise(string output)
{
    if (output.Contains("0x800B0109") || output.Contains("not trusted"))
        return "The certificate was not accepted. Try running this installer again as administrator.";

    if (output.Contains("0x80073CFF") || output.Contains("signature"))
        return "Windows rejected the package signature. The download may be incomplete or corrupted -- try downloading it again.";

    if (output.Contains("0x80073D06") || output.Contains("higher version"))
        return $"A newer version of {AppName} is already installed. Uninstall it first, then run this again.";

    if (output.Contains("0x80073CF9"))
        return "Windows could not install the package. Restarting the computer and trying again usually clears this.";

    return "See the details below.";
}

static void WriteUninstallNotes()
{
    Console.WriteLine("  ---------------------------------------------------");
    Console.WriteLine("  To remove everything later:");
    Console.WriteLine();
    Console.WriteLine($"    1. Uninstall \"{AppName}\" from Settings > Apps");
    Console.WriteLine("    2. Remove the certificate (optional):");
    Console.WriteLine("       - Run certlm.msc as administrator");
    Console.WriteLine("       - Go to Trusted People > Certificates");
    Console.WriteLine("       - Delete \"RadioTranscriberTest\"");
    Console.WriteLine("  ---------------------------------------------------");
    Console.WriteLine();
}
