using System.Diagnostics;

namespace TinyTools.Web.Tools;

/// <summary>
/// Shells out to potrace, the classic bitmap-to-outline vectorizer, for
/// raster -> SVG. Each run gets its own temp working directory. potrace is
/// GPL; keeping it out-of-process (subprocess, never linked) is what keeps
/// this MIT project clean.
/// </summary>
public sealed class PotraceRunner
{
    // Ceiling on potrace's SVG output: photographic uploads vectorize into
    // absurd numbers of paths.
    private const long MaxPotraceSvgBytes = 32L * 1024 * 1024;

    // Well-known locations probed when ConverterSettings.PotracePath is empty.
    private static readonly string[] DefaultCandidates =
    [
        "potrace",
        "/opt/homebrew/bin/potrace",
        "/usr/local/bin/potrace",
        "/usr/bin/potrace",
        // Conventional per-user install location (e.g. a source build).
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/bin/potrace"),
    ];

    private readonly ConverterSettings _settings;

    public PotraceRunner(ConverterSettings settings)
    {
        _settings = settings;
    }

    /// <summary>Resolves the potrace executable, or null when not installed.</summary>
    public string? FindExecutable()
    {
        var configured = _settings.PotracePath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Resolves(configured) ? configured : null;
        }

        foreach (var candidate in DefaultCandidates)
        {
            if (Resolves(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Throws the actionable "not installed" error when potrace is missing.</summary>
    public void EnsureInstalled()
    {
        if (FindExecutable() is null)
        {
            throw new ConversionException(
                "potrace was not found on this machine, so this conversion is unavailable. " +
                "Install it (Ubuntu/Debian: apt-get install potrace, macOS: brew install potrace) " +
                "or set Converter:PotracePath in appsettings.json.");
        }
    }

    // Bare names exec via PATH, so File.Exists would probe the process CWD
    // while the exec resolves a different binary; probe PATH for those only.
    private static bool Resolves(string candidate) =>
        candidate.Contains('/') ? File.Exists(candidate) : IsOnPath(candidate);

    private static bool IsOnPath(string executable) =>
        executable.IndexOf('/') < 0 &&
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Any(dir => File.Exists(Path.Combine(dir, executable)));

    /// <summary>Kills a still-running potrace before the temp dir is deleted underneath it.</summary>
    private static void Reap(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Process may have exited between the check and the kill.
        }
    }

    /// <summary>
    /// Vectorizes a monochrome PBM (potrace's native input: it rejects PNG)
    /// and returns the SVG bytes. An optional <paramref name="fillColor"/>
    /// ("#rrggbb") colors the traced foreground — the color raster->SVG path
    /// traces one layer per palette color.
    /// </summary>
    public async Task<byte[]> TraceAsync(
        byte[] pbmBytes,
        CancellationToken cancellationToken = default,
        string? fillColor = null)
    {
        EnsureInstalled();
        var executable = FindExecutable()!;

        var workDir = Path.Combine(Path.GetTempPath(), "tinytools-potrace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var inputPath = Path.Combine(workDir, "input.pbm");
            await File.WriteAllBytesAsync(inputPath, pbmBytes, cancellationToken);
            var outputPath = Path.Combine(workDir, "output.svg");

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            // -s selects the SVG backend (EPS is potrace's default); -t 2 drops
            // specks smaller than 2 pixels, which keeps noise out of the result.
            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add("-t");
            startInfo.ArgumentList.Add("2");
            if (fillColor is not null)
            {
                startInfo.ArgumentList.Add("-C");
                startInfo.ArgumentList.Add(fillColor);
            }
            startInfo.ArgumentList.Add("-o");
            startInfo.ArgumentList.Add(outputPath);
            startInfo.ArgumentList.Add(inputPath);

            using var process = new Process { StartInfo = startInfo };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Clamp a misconfigured timeout so CancelAfter(0) cannot make every
            // run "time out" instantly.
            var timeoutSeconds = Math.Max(1, _settings.PotraceTimeoutSeconds);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var stdout = string.Empty;
            var stderr = string.Empty;
            try
            {
                process.Start();
                var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
                await Task.WhenAll(stdoutTask, stderrTask);
                await process.WaitForExitAsync(timeoutCts.Token);
                stdout = stdoutTask.Result;
                stderr = stderrTask.Result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not ConversionException)
            {
                Reap(process);
                throw new ConversionException($"Could not run potrace ({executable}).", ex);
            }
            catch (OperationCanceledException)
            {
                Reap(process);

                if (cancellationToken.IsCancellationRequested)
                {
                    throw; // client went away
                }

                throw new ConversionException(
                    $"potrace timed out after {timeoutSeconds}s.");
            }

            if (!File.Exists(outputPath) || process.ExitCode != 0)
            {
                var detail = string.Join(' ', stderr.Trim(), stdout.Trim()).Trim();
                throw new ConversionException(
                    "potrace could not vectorize the image." + (detail.Length > 0 ? $" {detail}" : string.Empty));
            }

            // Noisy photos can explode into hundreds of MB of path data; cap
            // the payload before it is read into memory and streamed.
            if (new FileInfo(outputPath).Length > MaxPotraceSvgBytes)
            {
                throw new ConversionException(
                    "The image is too complex to vectorize: the traced SVG exceeds " +
                    $"{MaxPotraceSvgBytes / (1024 * 1024)} MB. Use simpler artwork.");
            }

            return await File.ReadAllBytesAsync(outputPath, cancellationToken);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup of a temp dir we just created.
            }
        }
    }
}
