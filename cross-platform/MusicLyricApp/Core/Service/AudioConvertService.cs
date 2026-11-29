using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MusicLyricApp.Models;
using NLog;

namespace MusicLyricApp.Core.Service;

/// <summary>
/// Runs the bundled <c>AudioConverter</c> once for a whole batch: it tags the downloaded audio (title / artist /
/// album / duration / release date / cover) and converts it to a standard FLAC or MP3 file.
/// </summary>
/// <remarks>
/// One process for the batch, instead of one per song, is what keeps a big download fast: the converter spreads
/// the jobs over every CPU core, and starting a process per song would cost more than the conversion itself.
/// The converter is pure C++ (miniaudio + LAME + libFLAC) and needs no ffmpeg.
/// </remarks>
public sealed class AudioConvertService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>Where the bundled converter is looked for, then the setting, then the app folder.</summary>
    private readonly Func<string?> _configuredPath;

    public AudioConvertService(Func<string?>? configuredPath = null)
    {
        _configuredPath = configuredPath ?? (() => null);
    }

    public sealed class AudioJob
    {
        public required string SourcePath { get; init; }

        /// <summary>Final file to write, already resolved against the naming / conflict settings.</summary>
        public required string OutputPath { get; init; }

        /// <summary>"mp3", "flac" or "none" (keep the audio, only write the tags).</summary>
        public string Format { get; init; } = "none";

        /// <summary>MP3 bitrate in kbps, or the FLAC compression level (0-8).</summary>
        public int Quality { get; init; }

        public int DurationMs { get; init; }
        public string Title { get; init; } = "";
        public string Artist { get; init; } = "";
        public string Album { get; init; } = "";
        public string Date { get; init; } = "";
        public string Track { get; init; } = "";
        public string Comment { get; init; } = "";
        public string CoverPath { get; init; } = "";

        /// <summary>Where the untouched download is kept when the conversion fails, so the user still gets the song.</summary>
        public string FallbackPath { get; init; } = "";
    }

    public sealed class AudioJobResult
    {
        public bool Success { get; init; }
        public string Error { get; init; } = "";
    }

    /// <summary>
    /// Converts the jobs and returns one result per job (same order). Failures never abort the batch: the source
    /// file is moved to its fallback path and the remaining jobs still run.
    /// </summary>
    public async Task<IReadOnlyList<AudioJobResult>> ConvertAsync(IReadOnlyList<AudioJob> jobs)
    {
        var results = new List<AudioJobResult>(jobs.Count);
        if (jobs.Count == 0)
        {
            return results;
        }

        var converter = ResolveConverterPath();
        if (converter == null)
        {
            Logger.Error("AudioConverter was not found, audio is kept as downloaded");
            foreach (var job in jobs)
            {
                results.Add(new AudioJobResult { Success = false, Error = "AudioConverter not found" });
                KeepFallback(job);
            }

            return results;
        }

        string manifestPath = Path.Combine(Path.GetTempPath(),
            $"musiclyricapp-audio-{Guid.NewGuid():N}.txt");

        try
        {
            await File.WriteAllTextAsync(manifestPath, BuildManifest(jobs), new UTF8Encoding(false));
            var parsed = await RunConverterAsync(converter, manifestPath);

            for (var i = 0; i < jobs.Count; i++)
            {
                var outcome = parsed.TryGetValue(i, out var value) ? value : null;
                if (outcome is { Success: true })
                {
                    if (!string.IsNullOrEmpty(jobs[i].SourcePath) && File.Exists(jobs[i].SourcePath))
                    {
                        TryDelete(jobs[i].SourcePath);
                    }

                    results.Add(new AudioJobResult { Success = true });
                }
                else
                {
                    var message = outcome?.Error is { Length: > 0 } error ? error : "conversion failed";
                    Logger.Warn("Audio conversion failed: {Message}", message);
                    KeepFallback(jobs[i]);
                    results.Add(new AudioJobResult { Success = false, Error = message });
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Audio conversion batch failed");
            results.Clear();
            foreach (var job in jobs)
            {
                KeepFallback(job);
                results.Add(new AudioJobResult { Success = false, Error = ex.Message });
            }
        }
        finally
        {
            TryDelete(manifestPath);
        }

        return results;
    }

    private void KeepFallback(AudioJob job)
    {
        if (string.IsNullOrEmpty(job.FallbackPath) || string.IsNullOrEmpty(job.SourcePath)) return;

        try
        {
            if (!File.Exists(job.SourcePath)) return;
            if (string.Equals(job.SourcePath, job.FallbackPath, StringComparison.OrdinalIgnoreCase)) return;
            File.Move(job.SourcePath, job.FallbackPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Cannot keep the downloaded audio at {Path}", job.FallbackPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A leftover temp file is harmless.
        }
    }

    /// <summary>The bundled converter next to the executable, or the path the user chose in the settings.</summary>
    private string? ResolveConverterPath()
    {
        var configured = _configuredPath();
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var fileName = OperatingSystem.IsWindows() ? "AudioConverter.exe" : "AudioConverter";
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, fileName),
            Path.Combine(AppContext.BaseDirectory, "AudioConverter", fileName),
            Path.Combine(Environment.ProcessPath != null
                ? Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory
                : AppContext.BaseDirectory, fileName)
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    /// <summary>
    /// The manifest the converter reads: every value base64 encoded, so that file names and tags may contain
    /// spaces, quotes, '=' or Chinese characters without any escaping rules.
    /// </summary>
    private static string BuildManifest(IReadOnlyList<AudioJob> jobs)
    {
        var builder = new StringBuilder();
        foreach (var job in jobs)
        {
            static string Encode(string? value) =>
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));

            builder.AppendLine("JOB");
            builder.Append("input ").AppendLine(Encode(job.SourcePath));
            builder.Append("output ").AppendLine(Encode(job.OutputPath));
            builder.Append("format ").AppendLine(Encode(job.Format));
            builder.Append("quality ").AppendLine(job.Quality.ToString());
            builder.Append("duration ").AppendLine(job.DurationMs.ToString());
            builder.Append("title ").AppendLine(Encode(job.Title));
            builder.Append("artist ").AppendLine(Encode(job.Artist));
            builder.Append("album ").AppendLine(Encode(job.Album));
            builder.Append("date ").AppendLine(Encode(job.Date));
            builder.Append("track ").AppendLine(Encode(job.Track));
            builder.Append("comment ").AppendLine(Encode(job.Comment));
            builder.Append("cover ").AppendLine(Encode(job.CoverPath));
            builder.AppendLine("END");
        }

        return builder.ToString();
    }

    private static async Task<Dictionary<int, AudioJobResult>> RunConverterAsync(string converter, string manifestPath)
    {
        var parsed = new Dictionary<int, AudioJobResult>();

        var startInfo = new ProcessStartInfo(converter)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("--manifest");
        startInfo.ArgumentList.Add(manifestPath);

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stderrTask = process.StandardError.ReadToEndAsync();
        string? line;
        while ((line = await process.StandardOutput.ReadLineAsync()) != null)
        {
            if (!line.StartsWith("R ", StringComparison.Ordinal)) continue;

            var parts = line.Split(' ', 4);
            if (parts.Length < 3 || !int.TryParse(parts[1], out var index)) continue;

            var ok = parts[2] == "OK";
            var payload = parts.Length > 3 ? parts[3] : string.Empty;
            string message = string.Empty;
            if (!ok && payload.Length > 0)
            {
                try
                {
                    message = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                }
                catch
                {
                    message = payload;
                }
            }

            parsed[index] = new AudioJobResult { Success = ok, Error = message };
        }

        await process.WaitForExitAsync();
        var stderr = await stderrTask;
        if (stderr.Length > 0 && parsed.Count == 0)
        {
            throw new InvalidOperationException(stderr.Trim());
        }

        return parsed;
    }
}
