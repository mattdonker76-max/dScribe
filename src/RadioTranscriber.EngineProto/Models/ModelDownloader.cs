// ---------------------------------------------------------------------------
// ModelDownloader.cs
//
// Downloads model files. These are between 0.5 and 3 GB, which changes what
// "download a file" has to mean:
//
//   * It must resume. A dropped connection 2.8 GB into a 3 GB download should
//     not start again from zero.
//   * It must verify. A download can complete, report success, and still be
//     corrupt. Without a hash check the symptom appears much later as an
//     incomprehensible crash inside the native Whisper library.
//   * It must report progress. Several minutes of no feedback reads as a hang.
//
// This class deliberately knows nothing about how progress is displayed. It
// reports through IProgress<T>, so the console front-end today and the WinUI
// progress bar in Phase 4 both consume the same service.
// ---------------------------------------------------------------------------

using System.Diagnostics;
using System.Security.Cryptography;

namespace RadioTranscriber.EngineProto.Models;

/// <param name="BytesReceived">Total bytes on disk so far, including any resumed from a previous attempt.</param>
/// <param name="TotalBytes">Expected final size, or null if the server didn't say.</param>
/// <param name="BytesPerSecond">Rate over this session only.</param>
public readonly record struct DownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond)
{
    /// <summary>0-100, or null when the total size is unknown.</summary>
    public double? Percent =>
        TotalBytes is > 0 ? Math.Min(100.0, BytesReceived * 100.0 / TotalBytes.Value) : null;

    public TimeSpan? EstimatedRemaining
    {
        get
        {
            if (TotalBytes is not > 0 || BytesPerSecond <= 0) return null;
            var remaining = TotalBytes.Value - BytesReceived;
            return remaining <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(remaining / BytesPerSecond);
        }
    }
}

/// <summary>Raised when a completed download doesn't match its expected hash.</summary>
public sealed class ModelVerificationException(string message) : Exception(message);

public sealed class ModelDownloader(HttpClient http)
{
    /// <summary>How often to raise progress. Frequent enough to look live,
    /// rare enough not to flood a UI thread with updates.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Downloads a model to the given folder and returns the final file path.
    ///
    /// If the file is already present and passes verification, this returns
    /// immediately without re-downloading.
    /// </summary>
    public async Task<string> DownloadAsync(
        ModelInfo model,
        string destinationFolder,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationFolder);

        var finalPath = Path.Combine(destinationFolder, model.FileName);
        var partPath = finalPath + ".part";

        // Already installed and intact -- nothing to do.
        if (File.Exists(finalPath))
        {
            if (await VerifyAsync(finalPath, model.Sha256, ct)) return finalPath;

            // Present but corrupt. Remove it so the download below starts clean
            // rather than the app repeatedly failing to load a bad file.
            File.Delete(finalPath);
        }

        await FetchToPartFileAsync(model, partPath, progress, ct);

        if (!await VerifyAsync(partPath, model.Sha256, ct))
        {
            // A corrupt part file must not be resumed -- resuming would append
            // to already-bad bytes and fail forever. Delete and let the user retry.
            File.Delete(partPath);
            throw new ModelVerificationException(
                $"{model.DisplayName} downloaded but failed its integrity check. " +
                "The download was probably corrupted in transit. Please try again.");
        }

        // Move is atomic on the same volume, so the final path never exists in a
        // half-written state. Anything that sees the file sees a complete one.
        File.Move(partPath, finalPath, overwrite: true);
        return finalPath;
    }

    /// <summary>
    /// Does the actual transfer, resuming from an existing .part file if possible.
    /// </summary>
    private async Task FetchToPartFileAsync(
        ModelInfo model,
        string partPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        var alreadyHave = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        // Guard against a stale .part that is somehow bigger than the finished
        // file should be -- resuming from it could never succeed.
        if (alreadyHave >= model.SizeBytes && model.SizeBytes > 0)
        {
            File.Delete(partPath);
            alreadyHave = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);

        // Ask the server to send only the bytes we're missing.
        if (alreadyHave > 0) request.Headers.Range = new(alreadyHave, null);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        // 206 means the server honoured the range and we can append. Anything
        // else (typically 200) means it's sending the whole file from the
        // start, so the existing partial bytes must be discarded.
        var resuming = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
        if (!resuming) alreadyHave = 0;

        var totalBytes = model.SizeBytes > 0
            ? model.SizeBytes
            : response.Content.Headers.ContentLength + alreadyHave;

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var destination = new FileStream(
            partPath,
            resuming ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 1024 * 128,
            useAsync: true);

        var buffer = new byte[1024 * 128];
        var received = alreadyHave;
        var sessionStart = alreadyHave;

        var clock = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;

        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;

            // Throttle progress reports; raising one per 128 KB chunk would be
            // thousands of updates for a 3 GB file.
            if (clock.Elapsed - lastReport >= ProgressInterval)
            {
                lastReport = clock.Elapsed;
                var speed = clock.Elapsed.TotalSeconds > 0
                    ? (received - sessionStart) / clock.Elapsed.TotalSeconds
                    : 0;
                progress?.Report(new DownloadProgress(received, totalBytes, speed));
            }
        }

        // Final report so consumers always end at 100% rather than at whatever
        // the last throttled update happened to be.
        var finalSpeed = clock.Elapsed.TotalSeconds > 0
            ? (received - sessionStart) / clock.Elapsed.TotalSeconds
            : 0;
        progress?.Report(new DownloadProgress(received, totalBytes, finalSpeed));
    }

    /// <summary>
    /// Checks a file against its expected SHA-256.
    /// </summary>
    /// <remarks>
    /// Hashing 3 GB takes a few seconds, which is a fair price for catching a
    /// corrupt model here rather than as a native crash later. An entry with no
    /// hash recorded (e.g. a hand-edited catalog) is accepted rather than
    /// rejected, so a missing hash never blocks a user.
    /// </remarks>
    public static async Task<bool> VerifyAsync(string path, string expectedSha256, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256)) return true;
        if (!File.Exists(path)) return false;

        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct);
        var actual = Convert.ToHexString(hash).ToLowerInvariant();

        return string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal);
    }
}
