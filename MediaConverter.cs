using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VfToVo;

public sealed record MediaTrack(int Index, string Kind, string Language, string Title,
    string Codec, int Channels, IReadOnlyList<string> Dispositions)
{
    public bool IsEnglish => MatchesLanguage("en", "eng");
    public bool IsFrench => MatchesLanguage("fr", "fra", "fre");
    public bool IsDts => Codec.Equals("dts", StringComparison.OrdinalIgnoreCase);
    public bool IsForced => Dispositions.Contains("forced");
    public bool IsCommentary => Dispositions.Contains("comment") ||
        Title.Contains("comment", StringComparison.OrdinalIgnoreCase);
    private bool MatchesLanguage(params string[] languages) =>
        languages.Contains(Language.Split('-', '_')[0], StringComparer.OrdinalIgnoreCase);

    public override string ToString()
    {
        var details = new List<string> { $"Piste {Index}", Language == "und" ? "langue inconnue" : Language, Codec };
        if (Channels > 0) details.Add($"{Channels} canaux");
        if (!string.IsNullOrWhiteSpace(Title)) details.Add(Title);
        if (IsForced) details.Add("forces");
        return string.Join(" | ", details);
    }
}

public sealed record MediaInfo(string Path, double Duration, IReadOnlyList<MediaTrack> Audio,
    IReadOnlyList<MediaTrack> Subtitles)
{
    public MediaTrack? DefaultAudio => Audio.FirstOrDefault(track => track.IsEnglish && !track.IsCommentary)
        ?? Audio.FirstOrDefault(track => track.IsEnglish)
        ?? Audio.FirstOrDefault(track => track.Dispositions.Contains("default"))
        ?? Audio.FirstOrDefault();

    public MediaTrack? DefaultSubtitle => Subtitles.FirstOrDefault(track => track.IsFrench && !track.IsForced)
        ?? Subtitles.FirstOrDefault(track => track.IsFrench);
}

public sealed class MediaConverter
{
    private readonly string ffmpeg;
    private readonly string ffprobe;

    public MediaConverter()
    {
        ffmpeg = FindTool("ffmpeg");
        ffprobe = FindTool("ffprobe");
    }

    private static string FindTool(string name)
    {
        var configured = Environment.GetEnvironmentVariable($"VFTOVO_{name.ToUpperInvariant()}");
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : throw new FileNotFoundException($"Outil introuvable : {configured}");

        var bundled = System.IO.Path.Combine(AppContext.BaseDirectory, "ffmpeg", $"{name}.exe");
        if (File.Exists(bundled)) return bundled;
        throw new FileNotFoundException($"{name}.exe est absent du dossier de l'application ({bundled}). Republiez VF to VO.");
    }

    private static Process CreateProcess(string executable, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return new Process { StartInfo = start };
    }

    private static void StopProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    public async Task<MediaInfo> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        path = System.IO.Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("Film introuvable.", path);
        using var process = CreateProcess(ffprobe, ["-v", "error", "-print_format", "json", "-show_streams", "-show_format", path]);
        process.Start();
        using var registration = cancellationToken.Register(() => StopProcess(process));
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        var json = await output;
        var error = await errors;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Analyse impossible : {error}");
        using var document = JsonDocument.Parse(json);
        var tracks = new List<MediaTrack>();
        foreach (var stream in document.RootElement.GetProperty("streams").EnumerateArray())
        {
            var kind = stream.GetProperty("codec_type").GetString() ?? "";
            if (kind is not ("audio" or "subtitle")) continue;
            var language = "und";
            var title = "";
            if (stream.TryGetProperty("tags", out var tags))
            {
                if (tags.TryGetProperty("language", out var value)) language = value.GetString() ?? "und";
                if (tags.TryGetProperty("title", out value)) title = value.GetString() ?? "";
            }
            var dispositions = new List<string>();
            if (stream.TryGetProperty("disposition", out var disposition))
                foreach (var flag in disposition.EnumerateObject())
                    if (flag.Value.GetInt32() != 0) dispositions.Add(flag.Name);
            tracks.Add(new MediaTrack(stream.GetProperty("index").GetInt32(), kind, language, title,
                stream.TryGetProperty("codec_name", out var codec) ? codec.GetString() ?? "?" : "?",
                stream.TryGetProperty("channels", out var channels) ? channels.GetInt32() : 0, dispositions));
        }
        var duration = 0.0;
        if (document.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var durationValue))
            double.TryParse(durationValue.GetString(), CultureInfo.InvariantCulture, out duration);
        return new MediaInfo(path, duration, tracks.Where(track => track.Kind == "audio").ToArray(),
            tracks.Where(track => track.Kind == "subtitle").ToArray());
    }

    public async Task ConvertAsync(MediaInfo media, string outputPath, MediaTrack? audio, MediaTrack? subtitle,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        outputPath = System.IO.Path.GetFullPath(outputPath);
        if (string.Equals(media.Path, outputPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Le fichier de sortie doit etre different du film source.");
        if (File.Exists(outputPath)) throw new IOException("Ce fichier existe deja. Choisissez un autre nom.");
        if (!Directory.Exists(System.IO.Path.GetDirectoryName(outputPath))) throw new DirectoryNotFoundException("Le dossier de sortie n'existe pas.");
        if (audio is not null && !media.Audio.Contains(audio)) throw new ArgumentException("Piste audio invalide.");
        if (subtitle is not null && !media.Subtitles.Contains(subtitle)) throw new ArgumentException("Piste de sous-titres invalide.");

        var temporaryPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(outputPath)!,
            $".vftovo-{Guid.NewGuid():N}{System.IO.Path.GetExtension(outputPath)}");
        var orderedAudio = media.Audio.OrderBy(track => track == audio ? 0 : 1).ToArray();
        var arguments = new List<string> { "-hide_banner", "-nostdin", "-n", "-i", media.Path, "-map", "0:v?" };
        foreach (var track in orderedAudio) arguments.AddRange(["-map", $"0:{track.Index}"]);
        arguments.AddRange(["-map", "0:s?", "-map", "0:t?", "-map_metadata", "0", "-map_chapters", "0", "-c", "copy"]);
        for (var index = 0; index < orderedAudio.Length; index++)
        {
            arguments.AddRange([$"-disposition:a:{index}", Disposition(orderedAudio[index], orderedAudio[index] == audio)]);
            if (orderedAudio[index].IsDts) arguments.AddRange(DtsToAc3(orderedAudio[index], index));
        }
        for (var index = 0; index < media.Subtitles.Count; index++)
            arguments.AddRange([$"-disposition:s:{index}", Disposition(media.Subtitles[index], media.Subtitles[index] == subtitle)]);
        arguments.AddRange(["-progress", "pipe:1", "-nostats", "-loglevel", "error", temporaryPath]);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var process = CreateProcess(ffmpeg, arguments);
            process.Start();
            using var registration = cancellationToken.Register(() => StopProcess(process));
            var errors = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && media.Duration > 0 &&
                    double.TryParse(line.AsSpan("out_time_us=".Length), CultureInfo.InvariantCulture, out var microseconds))
                    progress?.Report(Math.Clamp(microseconds / 1_000_000 / media.Duration * 100, 0, 99.9));
            }
            await process.WaitForExitAsync(CancellationToken.None);
            var error = await errors;
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException($"FFmpeg a echoue : {error}");
            File.Move(temporaryPath, outputPath, overwrite: false);
            progress?.Report(100);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    // Many TVs (Samsung since 2018 among others) cannot decode DTS: convert it to AC3, which is read everywhere.
    private static IEnumerable<string> DtsToAc3(MediaTrack track, int index)
    {
        var arguments = new List<string> { $"-c:a:{index}", "ac3", $"-b:a:{index}", track.Channels is > 0 and <= 2 ? "192k" : "640k" };
        if (track.Channels > 6) arguments.AddRange([$"-ac:a:{index}", "6"]);
        if (track.Title.Contains("DTS", StringComparison.OrdinalIgnoreCase))
        {
            var title = Regex.Replace(track.Title, @"DTS(?:[-:]?(?:HD|X|ES))?(?:\s+(?:MA|HRA))?", "AC3", RegexOptions.IgnoreCase);
            if (track.Channels > 6) title = Regex.Replace(title, @"\b[67]\.1\b", "5.1");
            arguments.AddRange([$"-metadata:s:a:{index}", $"title={title}"]);
        }
        return arguments;
    }

    private static string Disposition(MediaTrack track, bool isDefault)
    {
        var flags = track.Dispositions.Where(flag => flag != "default").ToList();
        if (isDefault) flags.Add("default");
        return flags.Count == 0 ? "0" : string.Join('+', flags);
    }
}