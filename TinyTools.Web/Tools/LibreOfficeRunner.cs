using System.Diagnostics;

namespace TinyTools.Web.Tools;

/// <summary>
/// Shells out to headless LibreOffice (<c>soffice --convert-to</c>) for the
/// conversions that need a full document layout engine (DOCX -> PDF). Each
/// run gets its own temp working directory and its own LibreOffice user
/// profile (<c>-env:UserInstallation</c>) so parallel requests never fight
/// over the default profile lock.
/// </summary>
public sealed class LibreOfficeRunner
{
    // Well-known locations probed when ConverterSettings.LibreOfficePath is empty.
    private static readonly string[] DefaultCandidates =
    [
        "soffice",
        "/Applications/LibreOffice.app/Contents/MacOS/soffice",
        "/usr/bin/soffice",
        "/usr/bin/soffice.bin",
        "/usr/lib/libreoffice/program/soffice",
    ];

    private readonly ConverterSettings _settings;

    public LibreOfficeRunner(ConverterSettings settings)
    {
        _settings = settings;
    }

    /// <summary>Resolves the LibreOffice executable, or null when not installed.</summary>
    public string? FindExecutable()
    {
        var configured = _settings.LibreOfficePath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) || IsOnPath(configured) ? configured : null;
        }

        foreach (var candidate in DefaultCandidates)
        {
            if (File.Exists(candidate) || IsOnPath(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsOnPath(string executable) =>
        executable.IndexOf('/') < 0 &&
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator)
            .Any(dir => File.Exists(Path.Combine(dir, executable)));

    /// <summary>Kills a still-running soffice tree before the temp dir is deleted underneath it.</summary>
    private static void Reap(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            // Wait for the kill to land: deleting the work dir while dying
            // soffice children still hold files makes the cleanup delete fail
            // and leaks the (tens of MB) profile dir forever.
            process.WaitForExit(5000);
        }
        catch (Exception)
        {
            // Process may have exited between the check and the kill.
        }
    }

    /// <summary>
    /// Runs <c>soffice --headless --convert-to &lt;outputExtension&gt;</c> on a
    /// copy of <paramref name="input"/> and returns the converted bytes.
    /// <paramref name="outputFilter"/> optionally pins LibreOffice's export
    /// filter (e.g. <c>txt:Text (encoded):UTF8</c>); the output file is always
    /// named <c>input.&lt;outputExtension&gt;</c> regardless.
    /// </summary>
    public async Task<byte[]> ConvertAsync(
        Stream input,
        string inputExtension,
        string outputExtension,
        CancellationToken cancellationToken = default,
        string? outputFilter = null)
    {
        var executable = FindExecutable();
        if (executable is null)
        {
            throw new ConversionException(
                "LibreOffice was not found on this machine, so this conversion is unavailable. " +
                "Install LibreOffice (macOS: brew install --cask libreoffice) or set " +
                "Converter:LibreOfficePath in appsettings.json.");
        }

        var workDir = Path.Combine(Path.GetTempPath(), "tinytools-lo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var inputPath = Path.Combine(workDir, "input" + inputExtension);
            await using (var file = File.Create(inputPath))
            {
                await input.CopyToAsync(file, cancellationToken);
            }

            var profileDir = Path.Combine(workDir, "profile");
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            // -env must come first; its own profile avoids "user installation
            // in use" failures when conversions run concurrently.
            startInfo.ArgumentList.Add($"-env:UserInstallation={new Uri(profileDir).AbsoluteUri}");
            startInfo.ArgumentList.Add("--headless");
            startInfo.ArgumentList.Add("--norestore");
            startInfo.ArgumentList.Add("--nologo");
            startInfo.ArgumentList.Add("--convert-to");
            startInfo.ArgumentList.Add(
                outputFilter ?? outputExtension.TrimStart('.'));
            startInfo.ArgumentList.Add("--outdir");
            startInfo.ArgumentList.Add(workDir);
            startInfo.ArgumentList.Add(inputPath);

            using var process = new Process { StartInfo = startInfo };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_settings.LibreOfficeTimeoutSeconds));

            var stdout = string.Empty;
            var stderr = string.Empty;
            try
            {
                process.Start();

                // Drain the pipes first: ReadToEndAsync honours the token, so a
                // stuck child process holding the pipes cannot hang us forever
                // (WaitForExitAsync alone would wait on pipe EOF and ignore it).
                var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
                var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
                await Task.WhenAll(stdoutTask, stderrTask);
                await process.WaitForExitAsync(timeoutCts.Token);
                stdout = stdoutTask.Result;
                stderr = stderrTask.Result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not ConversionException)
            {
                // Reap soffice before the finally deletes its work dir.
                Reap(process);
                throw new ConversionException($"Could not run LibreOffice ({executable}).", ex);
            }
            catch (OperationCanceledException)
            {
                // Covers both client disconnect and timeout: always reap the
                // soffice tree, since we delete the temp dir underneath it.
                Reap(process);

                if (cancellationToken.IsCancellationRequested)
                {
                    throw; // client went away
                }

                throw new ConversionException(
                    $"LibreOffice conversion timed out after {_settings.LibreOfficeTimeoutSeconds}s.");
            }

            var outputPath = Path.Combine(workDir, "input." + outputExtension.TrimStart('.'));
            if (!File.Exists(outputPath) || process.ExitCode != 0)
            {
                var detail = string.Join(' ', stderr.Trim(), stdout.Trim()).Trim();
                throw new ConversionException(
                    "LibreOffice could not convert the file." + (detail.Length > 0 ? $" {detail}" : string.Empty));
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
