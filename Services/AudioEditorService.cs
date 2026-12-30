using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using MultiConverter.Models;

namespace MultiConverter.Services;

public static partial class AudioEditorService
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    [GeneratedRegex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex DurationRegex();

    public static string? FindFfprobePath()
    {
        // 1. Alongside ffmpeg.exe if found
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (!string.IsNullOrEmpty(ffmpeg))
        {
            string besideFfmpeg = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
            if (File.Exists(besideFfmpeg)) return besideFfmpeg;
        }

        // 2. Alongside MultiConverter.exe
        string local = Path.Combine(AppContext.BaseDirectory, "ffprobe.exe");
        if (File.Exists(local)) return local;

        // 3. Search PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "ffprobe.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public static async Task<double> ProbeDurationAsync(string filePath, CancellationToken ct = default)
    {
        string? ffprobe = FindFfprobePath();
        if (!string.IsNullOrEmpty(ffprobe))
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffprobe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-show_entries");
            psi.ArgumentList.Add("format=duration");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            psi.ArgumentList.Add(filePath);

            try
            {
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string output = await proc.StandardOutput.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    if (double.TryParse(output.Trim(), NumberStyles.Float, Inv, out double sec) && sec > 0)
                        return sec;
                }
            }
            catch { }
        }

        // Fallback: parse ffmpeg -i stderr
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (!string.IsNullOrEmpty(ffmpeg))
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);

            try
            {
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string stderr = await proc.StandardError.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    var m = DurationRegex().Match(stderr);
                    if (m.Success)
                    {
                        double h = double.Parse(m.Groups[1].Value, Inv);
                        double min = double.Parse(m.Groups[2].Value, Inv);
                        double s = double.Parse(m.Groups[3].Value, Inv);
                        return h * 3600 + min * 60 + s;
                    }
                }
            }
            catch { }
        }

        return 0.0;
    }

    public static async Task<bool> HasAudioStreamAsync(string filePath, CancellationToken ct = default)
    {
        string? ffprobe = FindFfprobePath();
        if (!string.IsNullOrEmpty(ffprobe))
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffprobe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-select_streams");
            psi.ArgumentList.Add("a:0");
            psi.ArgumentList.Add("-show_entries");
            psi.ArgumentList.Add("stream=codec_type");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            psi.ArgumentList.Add(filePath);

            try
            {
                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string output = await proc.StandardOutput.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    return output.Contains("audio", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
        }

        // Fallback: try extracting a tiny waveform sample
        float[] test = await ExtractWaveformPeaksAsync(filePath, 8, ct);
        return test.Length > 0;
    }

    /// <summary>Extracts normalized amplitude peaks (0..1) for lightweight timeline waveform display.</summary>
    public static async Task<float[]> ExtractWaveformPeaksAsync(string filePath, int targetBars = 240, CancellationToken ct = default)
    {
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || targetBars <= 0) return [];

        const int sampleRate = 2000;
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(filePath);
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add(sampleRate.ToString(Inv));
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("s16le");
        psi.ArgumentList.Add("pipe:1");

        try
        {
            using var proc = new Process { StartInfo = psi };
            if (!proc.Start()) return [];

            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(copyTask, proc.WaitForExitAsync(ct));
            _ = await errTask;

            byte[] bytes = ms.ToArray();
            int sampleCount = bytes.Length / 2;
            if (sampleCount == 0) return [];

            int bars = Math.Min(targetBars, sampleCount);
            var peaks = new float[bars];
            float maxPeak = 0.001f;

            for (int i = 0; i < bars; i++)
            {
                int start = (int)((long)i * sampleCount / bars);
                int end = (int)((long)(i + 1) * sampleCount / bars);
                if (end <= start) end = start + 1;

                int localMax = 0;
                for (int s = start; s < end && s < sampleCount; s++)
                {
                    short val = BitConverter.ToInt16(bytes, s * 2);
                    int abs = val == short.MinValue ? short.MaxValue : Math.Abs(val);
                    if (abs > localMax) localMax = abs;
                }

                float peak = localMax / 32767f;
                peaks[i] = peak;
                if (peak > maxPeak) maxPeak = peak;
            }

            if (maxPeak > 0.001f)
            {
                for (int i = 0; i < peaks.Length; i++)
                    peaks[i] = Math.Clamp(peaks[i] / maxPeak, 0f, 1f);
            }

            return peaks;
        }
        catch
        {
            return [];
        }
    }

    public static string BuildFilterComplex(AudioProject project, out List<AudioTrack> activeTracks)
    {
        project.EnsureLaneIndices();
        activeTracks = project.GetActiveTracks().ToList();
        if (activeTracks.Count == 0)
            return string.Empty;

        // Gather non-muted silence intervals per lane so dragged/pasted silence clips mute overlapping audio on the same lane
        var silenceByLane = project.Tracks
            .Where(t => t.IsSilence && !t.IsMuted && !t.IsMissingFile && t.ClipDuration > 0.01)
            .GroupBy(t => t.LaneIndex)
            .ToDictionary(g => g.Key, g => g.Select(s => (Start: Math.Max(0.0, s.OffsetSeconds), End: s.TimelineEnd)).ToList());

        var parts = new List<string>();
        var mixLabels = new List<string>();

        for (int i = 0; i < activeTracks.Count; i++)
        {
            AudioTrack track = activeTracks[i];
            track.NormalizeRanges();

            double trimStart = track.TrimStartSeconds;
            double trimEnd = track.TrimEndSeconds > 0 ? track.TrimEndSeconds : track.SourceDuration;
            double clipLen = Math.Max(0.01, trimEnd - trimStart);

            var chain = new List<string>
            {
                "aformat=sample_fmts=fltp:sample_rates=44100:channel_layouts=stereo",
                $"atrim=start={Fmt(trimStart)}:end={Fmt(trimEnd)}",
                "asetpts=PTS-STARTPTS"
            };

            // 5-band EQ (only attach filters when gain is non-zero)
            if (Math.Abs(track.EqBand1Db) >= 0.05)
                chain.Add($"equalizer=f=60:width_type=o:width=1.5:g={Fmt(track.EqBand1Db)}");
            if (Math.Abs(track.EqBand2Db) >= 0.05)
                chain.Add($"equalizer=f=230:width_type=o:width=1.5:g={Fmt(track.EqBand2Db)}");
            if (Math.Abs(track.EqBand3Db) >= 0.05)
                chain.Add($"equalizer=f=910:width_type=o:width=1.5:g={Fmt(track.EqBand3Db)}");
            if (Math.Abs(track.EqBand4Db) >= 0.05)
                chain.Add($"equalizer=f=3600:width_type=o:width=1.5:g={Fmt(track.EqBand4Db)}");
            if (Math.Abs(track.EqBand5Db) >= 0.05)
                chain.Add($"equalizer=f=14000:width_type=o:width=1.5:g={Fmt(track.EqBand5Db)}");

            // Curved fade in / fade out (quarter-sine equal-power curve)
            double fadeIn = Math.Clamp(track.FadeInSeconds, 0, clipLen);
            if (fadeIn >= 0.01)
                chain.Add($"afade=t=in:st=0:d={Fmt(fadeIn)}:curve=qsin");

            double fadeOut = Math.Clamp(track.FadeOutSeconds, 0, clipLen);
            if (fadeOut >= 0.01)
            {
                double fadeOutStart = Math.Max(0.0, clipLen - fadeOut);
                chain.Add($"afade=t=out:st={Fmt(fadeOutStart)}:d={Fmt(fadeOut)}:curve=qsin");
            }

            // Track volume
            if (Math.Abs(track.Volume - 1.0) >= 0.005)
                chain.Add($"volume={Fmt(track.Volume)}");

            // Timeline offset delay
            int delayMs = (int)Math.Round(Math.Max(0.0, track.OffsetSeconds) * 1000.0);
            if (delayMs > 0)
                chain.Add($"adelay={delayMs}|{delayMs}");

            // Apply silence masks from overlapping IsSilence clips on the same lane (timeline time = after adelay)
            if (silenceByLane.TryGetValue(track.LaneIndex, out var silList))
            {
                double clipStart = Math.Max(0.0, track.OffsetSeconds);
                double clipEnd = track.TimelineEnd;
                foreach (var (sStart, sEnd) in silList)
                {
                    if (sEnd > clipStart + 0.005 && sStart < clipEnd - 0.005)
                    {
                        double mStart = Math.Max(clipStart, sStart);
                        double mEnd = Math.Min(clipEnd, sEnd);
                        chain.Add($"volume=0:enable='between(t,{Fmt(mStart)},{Fmt(mEnd)})'");
                    }
                }
            }

            string label = $"[a{i}]";
            parts.Add($"[{i}:a]{string.Join(",", chain)}{label}");
            mixLabels.Add(label);
        }

        // Preserve trailing silence clips by padding up to the longest non-muted track end (including IsSilence clips)
        double activeMaxEnd = activeTracks.Max(t => t.TimelineEnd);
        double silenceMaxEnd = project.Tracks
            .Where(t => t.IsSilence && !t.IsMuted && !t.IsMissingFile && t.ClipDuration > 0.01)
            .Select(t => t.TimelineEnd)
            .DefaultIfEmpty(0.0)
            .Max();
        double targetEnd = Math.Max(activeMaxEnd, silenceMaxEnd);
        string padFilter = silenceMaxEnd > activeMaxEnd + 0.01
            ? $"apad=whole_dur={Fmt(targetEnd)},"
            : string.Empty;

        string masterVol = Math.Abs(project.MasterVolume - 1.0) >= 0.005
            ? $"volume={Fmt(project.MasterVolume)},"
            : string.Empty;

        if (activeTracks.Count == 1)
        {
            parts.Add($"{mixLabels[0]}{padFilter}{masterVol}alimiter=limit=0.95[out]");
        }
        else
        {
            parts.Add($"{string.Join("", mixLabels)}amix=inputs={activeTracks.Count}:duration=longest:dropout_transition=0:normalize=0,{padFilter}{masterVol}alimiter=limit=0.95[out]");
        }

        return string.Join(";", parts);
    }

    public static async Task<ConversionResult> BounceAsync(
        AudioProject project,
        string outputPath,
        string format,
        CancellationToken ct = default)
    {
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg))
            return new ConversionResult(false, null, "오디오 합성을 위해 ffmpeg.exe가 필요합니다 (PATH 또는 실행 폴더)");

        string filterComplex = BuildFilterComplex(project, out List<AudioTrack> activeTracks);
        double onlySilenceEnd = project.Tracks
            .Where(t => t.IsSilence && !t.IsMuted && !t.IsMissingFile && t.ClipDuration > 0.01)
            .Select(t => t.TimelineEnd)
            .DefaultIfEmpty(0.0)
            .Max();

        if (activeTracks.Count == 0 && onlySilenceEnd <= 0.01)
            return new ConversionResult(false, null, "합성할 활성 트랙이 없습니다 (뮤트/파일 없음 확인)");

        string? outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error" };
        if (activeTracks.Count == 0)
        {
            args.AddRange(["-f", "lavfi", "-i", "anullsrc=r=44100:cl=stereo", "-t", Fmt(onlySilenceEnd)]);
        }
        else
        {
            foreach (AudioTrack track in activeTracks)
            {
                args.Add("-i");
                args.Add(track.FilePath);
            }

            args.Add("-filter_complex");
            args.Add(filterComplex);
            args.Add("-map");
            args.Add("[out]");
        }
        args.Add("-vn");

        string fmtUpper = format.Trim().ToUpperInvariant();
        switch (fmtUpper)
        {
            case "MP3":
                args.AddRange(["-c:a", "libmp3lame", "-q:a", "2"]);
                break;
            case "WAV":
                args.AddRange(["-c:a", "pcm_s16le"]);
                break;
            case "FLAC":
                args.AddRange(["-c:a", "flac"]);
                break;
            case "OGG":
                args.AddRange(["-c:a", "libvorbis", "-q:a", "5"]);
                break;
            case "M4A":
                args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
                break;
            case "AAC":
                args.AddRange(["-c:a", "aac", "-b:a", "192k", "-f", "adts"]);
                break;
            case "OPUS":
                args.AddRange(["-c:a", "libopus", "-b:a", "128k"]);
                break;
            case "WMA":
                args.AddRange(["-c:a", "wmav2", "-b:a", "192k"]);
                break;
            default:
                args.AddRange(["-c:a", "pcm_s16le"]);
                break;
        }

        args.Add(outputPath);

        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (string a in args)
            psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                return new ConversionResult(false, null, "FFmpeg 실행 실패");

            string stderr = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);

            if (proc.ExitCode != 0)
            {
                TryDelete(outputPath);
                string lastLine = stderr
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .LastOrDefault() ?? "바운싱 실패";
                if (lastLine.Length > 140) lastLine = lastLine[..140] + "...";
                return new ConversionResult(false, null, lastLine);
            }

            return new ConversionResult(true, outputPath, null);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(outputPath);
            return new ConversionResult(false, null, "사용자에 의해 중단됨");
        }
        catch (Exception ex)
        {
            TryDelete(outputPath);
            return new ConversionResult(false, null, ex.Message);
        }
    }

    public static float[] CreateSilencePeaks(int count = 64) => new float[Math.Max(2, count)];

    /// <summary>
    /// Inserts silence of <paramref name="silenceSeconds"/> at timeline position <paramref name="atSeconds"/>.
    /// Clips starting at or after <paramref name="atSeconds"/> are shifted right; clips spanning it are split non-destructively.
    /// A visible silence clip (flat waveform) is also inserted into the timeline.
    /// When <paramref name="targetTrackId"/> is specified, only that track is modified; otherwise all non-missing tracks are processed.
    /// </summary>
    public static (int ShiftedCount, int SplitCount, List<AudioTrack> CreatedTracks) InsertSilence(
        AudioProject project,
        double atSeconds,
        double silenceSeconds,
        Guid? targetTrackId = null)
    {
        var createdTracks = new List<AudioTrack>();
        if (silenceSeconds <= 0.001)
            return (0, 0, createdTracks);

        project.EnsureLaneIndices();
        atSeconds = Math.Max(0.0, atSeconds);
        int shifted = 0;
        int split = 0;
        int insertSilenceAt = -1;
        int silenceLane = targetTrackId is Guid tid
            ? (project.Tracks.FirstOrDefault(t => t.Id == tid)?.LaneIndex ?? 0)
            : 0;
        const double eps = 0.005;

        for (int i = project.Tracks.Count - 1; i >= 0; i--)
        {
            AudioTrack track = project.Tracks[i];
            if (track.IsMissingFile) continue;
            if (targetTrackId.HasValue && track.Id != targetTrackId.Value) continue;

            track.NormalizeRanges();
            double start = track.OffsetSeconds;
            double end = track.TimelineEnd;

            if (atSeconds <= start + eps)
            {
                track.OffsetSeconds = start + silenceSeconds;
                if (insertSilenceAt < 0 || i < insertSilenceAt)
                    insertSilenceAt = i;
                shifted++;
            }
            else if (atSeconds < end - eps)
            {
                if (track.IsSilence)
                {
                    // Extend existing silence clip in place instead of splitting silence into pieces
                    track.SourceDuration += silenceSeconds;
                    track.TrimEndSeconds = track.SourceDuration;
                    track.DisplayName = $"무음 ({track.ClipDuration:0.##}초)";
                    track.NormalizeRanges();
                    insertSilenceAt = -2; // Already represented as a silence clip
                    split++;
                    continue;
                }

                double splitOffsetInClip = atSeconds - start;
                double splitSourcePos = track.TrimStartSeconds + splitOffsetInClip;
                double origTrimEnd = track.TrimEndSeconds > 0 ? track.TrimEndSeconds : track.SourceDuration;

                var secondPart = new AudioTrack
                {
                    Id = Guid.NewGuid(),
                    FilePath = track.FilePath,
                    DisplayName = track.DisplayName,
                    SourceDuration = track.SourceDuration,
                    OffsetSeconds = atSeconds + silenceSeconds,
                    TrimStartSeconds = splitSourcePos,
                    TrimEndSeconds = origTrimEnd,
                    Volume = track.Volume,
                    FadeInSeconds = 0.0,
                    FadeOutSeconds = track.FadeOutSeconds,
                    EqBand1Db = track.EqBand1Db,
                    EqBand2Db = track.EqBand2Db,
                    EqBand3Db = track.EqBand3Db,
                    EqBand4Db = track.EqBand4Db,
                    EqBand5Db = track.EqBand5Db,
                    IsMuted = track.IsMuted,
                    IsSolo = track.IsSolo,
                    IsFromReferenceVideo = track.IsFromReferenceVideo,
                    LaneIndex = track.LaneIndex,
                    WaveformPeaks = track.WaveformPeaks
                };
                secondPart.NormalizeRanges();

                track.TrimEndSeconds = splitSourcePos;
                track.FadeOutSeconds = 0.0;
                track.NormalizeRanges();

                project.Tracks.Insert(i + 1, secondPart);
                createdTracks.Add(secondPart);
                insertSilenceAt = i + 1;
                silenceLane = track.LaneIndex;
                split++;
            }
        }

        if (insertSilenceAt != -2)
        {
            var silenceTrack = new AudioTrack
            {
                Id = Guid.NewGuid(),
                FilePath = string.Empty,
                DisplayName = $"무음 ({silenceSeconds:0.##}초)",
                SourceDuration = silenceSeconds,
                OffsetSeconds = atSeconds,
                TrimStartSeconds = 0.0,
                TrimEndSeconds = silenceSeconds,
                Volume = 1.0,
                IsSilence = true,
                LaneIndex = Math.Max(0, silenceLane),
                WaveformPeaks = CreateSilencePeaks()
            };
            silenceTrack.NormalizeRanges();

            int idx = insertSilenceAt >= 0
                ? Math.Clamp(insertSilenceAt, 0, project.Tracks.Count)
                : project.Tracks.Count;
            project.Tracks.Insert(idx, silenceTrack);
            createdTracks.Insert(0, silenceTrack);
        }

        return (shifted, split, createdTracks);
    }

    /// <summary>
    /// Non-destructively splits the specified track at timeline position <paramref name="atSeconds"/>
    /// into two adjacent clips on the same lane without deleting any audio.
    /// Returns the newly created second clip, or null if <paramref name="atSeconds"/> is outside the clip.
    /// </summary>
    public static AudioTrack? SplitTrackAt(AudioProject project, Guid trackId, double atSeconds)
    {
        project.EnsureLaneIndices();
        int idx = project.Tracks.FindIndex(t => t.Id == trackId);
        if (idx < 0) return null;

        AudioTrack track = project.Tracks[idx];
        if (track.IsMissingFile) return null;

        track.NormalizeRanges();
        double start = track.OffsetSeconds;
        double end = track.TimelineEnd;
        const double minSeg = 0.05;
        if (atSeconds <= start + minSeg || atSeconds >= end - minSeg)
            return null;

        double splitOffsetInClip = atSeconds - start;
        double splitSourcePos = track.TrimStartSeconds + splitOffsetInClip;
        double origTrimEnd = track.TrimEndSeconds > 0 ? track.TrimEndSeconds : track.SourceDuration;

        var secondPart = new AudioTrack
        {
            Id = Guid.NewGuid(),
            FilePath = track.FilePath,
            DisplayName = track.DisplayName,
            SourceDuration = track.SourceDuration,
            OffsetSeconds = atSeconds,
            TrimStartSeconds = splitSourcePos,
            TrimEndSeconds = origTrimEnd,
            Volume = track.Volume,
            FadeInSeconds = 0.0,
            FadeOutSeconds = track.FadeOutSeconds,
            EqBand1Db = track.EqBand1Db,
            EqBand2Db = track.EqBand2Db,
            EqBand3Db = track.EqBand3Db,
            EqBand4Db = track.EqBand4Db,
            EqBand5Db = track.EqBand5Db,
            IsMuted = track.IsMuted,
            IsSolo = track.IsSolo,
            IsSilence = track.IsSilence,
            IsFromReferenceVideo = track.IsFromReferenceVideo,
            LaneIndex = track.LaneIndex,
            WaveformPeaks = track.IsSilence ? CreateSilencePeaks() : track.WaveformPeaks
        };
        secondPart.NormalizeRanges();

        track.TrimEndSeconds = splitSourcePos;
        track.FadeOutSeconds = 0.0;
        track.NormalizeRanges();

        if (track.IsSilence)
        {
            track.DisplayName = $"무음 ({track.ClipDuration:0.##}초)";
            secondPart.DisplayName = $"무음 ({secondPart.ClipDuration:0.##}초)";
        }

        project.Tracks.Insert(idx + 1, secondPart);
        return secondPart;
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
            seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 100}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 100}";
    }

    private static string Fmt(double value) => value.ToString("0.###", Inv);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

/// <summary>Lightweight Windows MCI WAV player supporting play, pause, resume, stop, and seek.</summary>
public sealed class SimpleAudioPlayer : IDisposable
{
    private readonly string _alias = "mc_audio_" + Guid.NewGuid().ToString("N")[..8];
    private bool _isOpen;
    private string? _loadedFile;

    public bool IsOpen => _isOpen;
    public string? LoadedFile => _loadedFile;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendString(string command, StringBuilder? buffer, int bufferSize, IntPtr hwndCallback);

    public bool Load(string wavPath)
    {
        Close();
        if (!File.Exists(wavPath)) return false;

        int err = mciSendString($"open \"{wavPath}\" type waveaudio alias {_alias}", null, 0, IntPtr.Zero);
        if (err != 0) return false;

        mciSendString($"set {_alias} time format milliseconds", null, 0, IntPtr.Zero);
        _isOpen = true;
        _loadedFile = wavPath;
        return true;
    }

    public void PlayFrom(double seconds)
    {
        if (!_isOpen) return;
        int ms = Math.Max(0, (int)Math.Round(seconds * 1000.0));
        mciSendString($"play {_alias} from {ms}", null, 0, IntPtr.Zero);
    }

    public void Pause()
    {
        if (!_isOpen) return;
        mciSendString($"pause {_alias}", null, 0, IntPtr.Zero);
    }

    public void Resume()
    {
        if (!_isOpen) return;
        mciSendString($"resume {_alias}", null, 0, IntPtr.Zero);
    }

    public void Stop()
    {
        if (!_isOpen) return;
        mciSendString($"stop {_alias}", null, 0, IntPtr.Zero);
        mciSendString($"seek {_alias} to start", null, 0, IntPtr.Zero);
    }

    public double GetPositionSeconds()
    {
        if (!_isOpen) return 0;
        var sb = new StringBuilder(64);
        if (mciSendString($"status {_alias} position", sb, sb.Capacity, IntPtr.Zero) == 0 &&
            long.TryParse(sb.ToString().Trim(), out long ms))
        {
            return ms / 1000.0;
        }
        return 0;
    }

    public double GetLengthSeconds()
    {
        if (!_isOpen) return 0;
        var sb = new StringBuilder(64);
        if (mciSendString($"status {_alias} length", sb, sb.Capacity, IntPtr.Zero) == 0 &&
            long.TryParse(sb.ToString().Trim(), out long ms))
        {
            return ms / 1000.0;
        }
        return 0;
    }

    public string GetMode()
    {
        if (!_isOpen) return "stopped";
        var sb = new StringBuilder(64);
        if (mciSendString($"status {_alias} mode", sb, sb.Capacity, IntPtr.Zero) == 0)
            return sb.ToString().Trim().ToLowerInvariant();
        return "stopped";
    }

    public void Close()
    {
        if (_isOpen)
        {
            mciSendString($"stop {_alias}", null, 0, IntPtr.Zero);
            mciSendString($"close {_alias}", null, 0, IntPtr.Zero);
            _isOpen = false;
            _loadedFile = null;
        }
    }

    public void Dispose() => Close();
}
