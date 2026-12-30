using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiConverter.Models;

public sealed class AudioTrack
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FilePath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Original audio file duration in seconds.</summary>
    public double SourceDuration { get; set; }

    /// <summary>Start position on the multitrack timeline in seconds.</summary>
    public double OffsetSeconds { get; set; }

    /// <summary>Trim start point inside the source file in seconds.</summary>
    public double TrimStartSeconds { get; set; }

    /// <summary>Trim end point inside the source file in seconds (0 or >= SourceDuration means full length).</summary>
    public double TrimEndSeconds { get; set; }

    /// <summary>Track volume multiplier (1.0 = 100%, range 0.0 ~ 2.0).</summary>
    public double Volume { get; set; } = 1.0;

    /// <summary>Fade-in duration in seconds.</summary>
    public double FadeInSeconds { get; set; }

    /// <summary>Fade-out duration in seconds.</summary>
    public double FadeOutSeconds { get; set; }

    /// <summary>5-band EQ gains in dB (-12 ~ +12).</summary>
    public double EqBand1Db { get; set; } // 60Hz
    public double EqBand2Db { get; set; } // 230Hz
    public double EqBand3Db { get; set; } // 910Hz
    public double EqBand4Db { get; set; } // 3.6kHz
    public double EqBand5Db { get; set; } // 14kHz

    /// <summary>Legacy 3-band EQ properties kept for loading older .mcproj files.</summary>
    public double? EqLowDb { get; set; }
    public double? EqMidDb { get; set; }
    public double? EqHighDb { get; set; }

    public bool IsMuted { get; set; }
    public bool IsSolo { get; set; }
    public bool IsFromReferenceVideo { get; set; }
    public bool IsSilence { get; set; }

    /// <summary>Visual lane (row) index on the timeline. Multiple clips may share a lane and overlap. -1 means auto-assign.</summary>
    public int LaneIndex { get; set; } = -1;

    /// <summary>Relative path saved inside project JSON for portability.</summary>
    public string? RelativePath { get; set; }

    /// <summary>Runtime waveform peaks (0..1), not serialized to project JSON.</summary>
    [JsonIgnore]
    public float[] WaveformPeaks { get; set; } = [];

    /// <summary>Runtime flag when a file from a loaded project is missing on disk.</summary>
    [JsonIgnore]
    public bool IsMissingFile { get; set; }

    /// <summary>Effective duration of the trimmed clip in seconds.</summary>
    [JsonIgnore]
    public double ClipDuration
    {
        get
        {
            double end = TrimEndSeconds > 0 ? Math.Min(TrimEndSeconds, SourceDuration) : SourceDuration;
            double start = Math.Clamp(TrimStartSeconds, 0, Math.Max(0, end));
            return Math.Max(0.0, end - start);
        }
    }

    /// <summary>End time of this clip on the timeline in seconds.</summary>
    [JsonIgnore]
    public double TimelineEnd => Math.Max(0.0, OffsetSeconds) + ClipDuration;

    public void NormalizeRanges()
    {
        if (SourceDuration < 0) SourceDuration = 0;
        OffsetSeconds = Math.Max(0, OffsetSeconds);
        TrimStartSeconds = Math.Clamp(TrimStartSeconds, 0, Math.Max(0, SourceDuration));

        if (TrimEndSeconds <= 0 || TrimEndSeconds > SourceDuration)
            TrimEndSeconds = SourceDuration;

        if (TrimEndSeconds < TrimStartSeconds)
            TrimEndSeconds = TrimStartSeconds;

        Volume = Math.Clamp(Volume, 0.0, 2.0);
        // Migrate legacy 3-band EQ if present and 5-band values are untouched
        if ((EqLowDb.HasValue || EqMidDb.HasValue || EqHighDb.HasValue) &&
            EqBand1Db == 0 && EqBand2Db == 0 && EqBand3Db == 0 && EqBand4Db == 0 && EqBand5Db == 0)
        {
            EqBand1Db = EqLowDb ?? 0;
            EqBand2Db = (EqLowDb ?? 0) * 0.5;
            EqBand3Db = EqMidDb ?? 0;
            EqBand4Db = (EqHighDb ?? 0) * 0.5;
            EqBand5Db = EqHighDb ?? 0;
            EqLowDb = null;
            EqMidDb = null;
            EqHighDb = null;
        }
        EqBand1Db = Math.Clamp(EqBand1Db, -12.0, 12.0);
        EqBand2Db = Math.Clamp(EqBand2Db, -12.0, 12.0);
        EqBand3Db = Math.Clamp(EqBand3Db, -12.0, 12.0);
        EqBand4Db = Math.Clamp(EqBand4Db, -12.0, 12.0);
        EqBand5Db = Math.Clamp(EqBand5Db, -12.0, 12.0);

        double clipLen = ClipDuration;
        FadeInSeconds = Math.Clamp(FadeInSeconds, 0.0, clipLen);
        FadeOutSeconds = Math.Clamp(FadeOutSeconds, 0.0, clipLen);
    }
}

public sealed class AudioProject
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "새 오디오 프로젝트";
    public double MasterVolume { get; set; } = 1.0;
    public string ExportFormat { get; set; } = "MP3";
    public string? ReferenceVideoPath { get; set; }
    public string? ReferenceVideoRelativePath { get; set; }
    public double ReferenceVideoDuration { get; set; }
    public double ReferenceVideoTrimStartSeconds { get; set; }
    public double ReferenceVideoTrimEndSeconds { get; set; }
    public int LaneCount { get; set; }
    public List<AudioTrack> Tracks { get; set; } = [];

    [JsonIgnore]
    public bool HasReferenceVideo => !string.IsNullOrWhiteSpace(ReferenceVideoPath) && File.Exists(ReferenceVideoPath);

    [JsonIgnore]
    public double ReferenceVideoEffectiveEnd =>
        ReferenceVideoTrimEndSeconds > 0 ? Math.Min(ReferenceVideoTrimEndSeconds, ReferenceVideoDuration) : ReferenceVideoDuration;

    [JsonIgnore]
    public double ReferenceVideoVisibleDuration
    {
        get
        {
            double end = ReferenceVideoEffectiveEnd;
            double start = Math.Clamp(ReferenceVideoTrimStartSeconds, 0.0, Math.Max(0.0, end));
            return Math.Max(0.0, end - start);
        }
    }

    [JsonIgnore]
    public double TotalDuration
    {
        get
        {
            double audioMax = Tracks.Count == 0 ? 0.0 : Tracks.Max(t => t.TimelineEnd);
            return HasReferenceVideo ? Math.Max(audioMax, ReferenceVideoVisibleDuration) : audioMax;
        }
    }

    public IReadOnlyList<AudioTrack> GetActiveTracks()
    {
        bool anySolo = Tracks.Any(t => t.IsSolo && !t.IsSilence && !t.IsMissingFile && File.Exists(t.FilePath));
        return Tracks
            .Where(t => !t.IsSilence && !t.IsMissingFile && File.Exists(t.FilePath) && t.ClipDuration > 0.01)
            .Where(t => anySolo ? t.IsSolo : !t.IsMuted)
            .ToList();
    }

    public void EnsureLaneIndices()
    {
        if (Tracks.Count == 0) return;
        if (Tracks.Any(t => t.LaneIndex < 0))
        {
            for (int i = 0; i < Tracks.Count; i++)
            {
                if (Tracks[i].LaneIndex < 0)
                    Tracks[i].LaneIndex = i;
            }
        }
    }

    public int GetLaneCount()
    {
        EnsureLaneIndices();
        int used = Tracks.Count == 0 ? 0 : Tracks.Max(t => Math.Max(0, t.LaneIndex)) + 1;
        return Math.Max(LaneCount, used);
    }

    public int AddEmptyLane()
    {
        int next = GetLaneCount();
        LaneCount = next + 1;
        return next;
    }

    public void RemoveEmptyLane(int laneIndex)
    {
        if (GetTracksInLane(laneIndex).Count > 0) return;
        foreach (AudioTrack t in Tracks)
        {
            if (t.LaneIndex > laneIndex)
                t.LaneIndex--;
        }
        LaneCount = Math.Max(0, GetLaneCount() - 1);
    }

    public List<AudioTrack> GetTracksInLane(int laneIndex)
    {
        EnsureLaneIndices();
        return Tracks.Where(t => t.LaneIndex == laneIndex).ToList();
    }

    public void CompactEmptyLanes()
    {
        EnsureLaneIndices();
        var used = Tracks.Select(t => t.LaneIndex).Distinct().OrderBy(x => x).ToList();
        var map = new Dictionary<int, int>();
        for (int i = 0; i < used.Count; i++)
            map[used[i]] = i;
        foreach (AudioTrack t in Tracks)
            t.LaneIndex = map[t.LaneIndex];
        LaneCount = used.Count;
    }
}

public static class AudioProjectStore
{
    public const string FileExtension = ".mcproj";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static void Save(AudioProject project, string projectPath)
    {
        string? projDir = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        foreach (AudioTrack track in project.Tracks)
        {
            track.NormalizeRanges();
            if (!string.IsNullOrEmpty(projDir) && !string.IsNullOrEmpty(track.FilePath))
            {
                try
                {
                    track.RelativePath = Path.GetRelativePath(projDir, track.FilePath);
                }
                catch
                {
                    track.RelativePath = null;
                }
            }
        }

        if (!string.IsNullOrEmpty(projDir) && !string.IsNullOrWhiteSpace(project.ReferenceVideoPath))
        {
            try
            {
                project.ReferenceVideoRelativePath = Path.GetRelativePath(projDir, project.ReferenceVideoPath);
            }
            catch
            {
                project.ReferenceVideoRelativePath = null;
            }
        }
        else
        {
            project.ReferenceVideoRelativePath = null;
        }

        string json = JsonSerializer.Serialize(project, JsonOptions);
        File.WriteAllText(projectPath, json);
    }

    public static AudioProject Load(string projectPath)
    {
        string json = File.ReadAllText(projectPath);
        AudioProject project = JsonSerializer.Deserialize<AudioProject>(json, JsonOptions)
            ?? throw new InvalidDataException("프로젝트 파일을 읽을 수 없습니다.");

        string? projDir = Path.GetDirectoryName(Path.GetFullPath(projectPath));
        if (!string.IsNullOrWhiteSpace(project.ReferenceVideoPath) && !File.Exists(project.ReferenceVideoPath))
        {
            if (!string.IsNullOrEmpty(projDir) && !string.IsNullOrEmpty(project.ReferenceVideoRelativePath))
            {
                string candidate = Path.GetFullPath(Path.Combine(projDir, project.ReferenceVideoRelativePath));
                if (File.Exists(candidate))
                    project.ReferenceVideoPath = candidate;
            }
        }

        foreach (AudioTrack track in project.Tracks)
        {
            if (track.IsSilence)
            {
                track.IsMissingFile = false;
                if (string.IsNullOrWhiteSpace(track.DisplayName))
                    track.DisplayName = $"무음 ({track.SourceDuration:0.##}초)";
                track.WaveformPeaks = new float[64];
                track.NormalizeRanges();
                continue;
            }

            if (string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath))
            {
                if (!string.IsNullOrEmpty(projDir) && !string.IsNullOrEmpty(track.RelativePath))
                {
                    string candidate = Path.GetFullPath(Path.Combine(projDir, track.RelativePath));
                    if (File.Exists(candidate))
                        track.FilePath = candidate;
                }
            }

            if (string.IsNullOrWhiteSpace(track.DisplayName))
                track.DisplayName = Path.GetFileName(track.FilePath);

            track.IsMissingFile = string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath);
            track.NormalizeRanges();
        }

        project.EnsureLaneIndices();
        project.CompactEmptyLanes();

        if (string.IsNullOrWhiteSpace(project.ExportFormat))
            project.ExportFormat = "MP3";
        project.MasterVolume = Math.Clamp(project.MasterVolume, 0.0, 2.0);
        if (project.ReferenceVideoDuration > 0)
        {
            project.ReferenceVideoTrimStartSeconds = Math.Clamp(project.ReferenceVideoTrimStartSeconds, 0.0, project.ReferenceVideoDuration);
            if (project.ReferenceVideoTrimEndSeconds <= 0 || project.ReferenceVideoTrimEndSeconds > project.ReferenceVideoDuration)
                project.ReferenceVideoTrimEndSeconds = 0;
            else if (project.ReferenceVideoTrimEndSeconds < project.ReferenceVideoTrimStartSeconds)
                project.ReferenceVideoTrimEndSeconds = project.ReferenceVideoTrimStartSeconds;
        }
        else
        {
            project.ReferenceVideoTrimStartSeconds = Math.Max(0.0, project.ReferenceVideoTrimStartSeconds);
            project.ReferenceVideoTrimEndSeconds = Math.Max(0.0, project.ReferenceVideoTrimEndSeconds);
        }
        return project;
    }
}
