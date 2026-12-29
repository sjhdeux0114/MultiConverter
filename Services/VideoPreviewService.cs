using System.Diagnostics;
using System.Globalization;

namespace MultiConverter.Services;

public static class VideoPreviewService
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Extracts evenly spaced thumbnail frames across the video for the timeline filmstrip.</summary>
    public static async Task<List<Bitmap>> ExtractTimelineThumbnailsAsync(
        string videoPath,
        double durationSeconds,
        int targetCount = 32,
        int thumbHeight = 42,
        CancellationToken ct = default)
    {
        var result = new List<Bitmap>();
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(videoPath) || durationSeconds <= 0.1 || targetCount <= 0)
            return result;

        double fps = Math.Clamp(targetCount / durationSeconds, 0.05, 5.0);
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
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-an");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add($"fps={fps.ToString("0.####", Inv)},scale=-2:{thumbHeight}");
        psi.ArgumentList.Add("-frames:v");
        psi.ArgumentList.Add(targetCount.ToString(Inv));
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("image2pipe");
        psi.ArgumentList.Add("-vcodec");
        psi.ArgumentList.Add("mjpeg");
        psi.ArgumentList.Add("-q:v");
        psi.ArgumentList.Add("7");
        psi.ArgumentList.Add("pipe:1");

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) return result;

            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            Stream stdout = proc.StandardOutput.BaseStream;
            byte[] readBuf = new byte[32768];
            var frameBuf = new List<byte>(8192);
            bool inFrame = false;
            byte prev = 0;

            while (!ct.IsCancellationRequested)
            {
                int read = await stdout.ReadAsync(readBuf, ct);
                if (read <= 0) break;

                for (int i = 0; i < read; i++)
                {
                    byte b = readBuf[i];
                    if (!inFrame)
                    {
                        if (prev == 0xFF && b == 0xD8)
                        {
                            inFrame = true;
                            frameBuf.Clear();
                            frameBuf.Add(0xFF);
                            frameBuf.Add(0xD8);
                        }
                    }
                    else
                    {
                        frameBuf.Add(b);
                        if (prev == 0xFF && b == 0xD9)
                        {
                            inFrame = false;
                            if (frameBuf.Count > 16)
                            {
                                try
                                {
                                    using var ms = new MemoryStream(frameBuf.ToArray());
                                    using var temp = new Bitmap(ms);
                                    result.Add(new Bitmap(temp));
                                }
                                catch { }
                            }
                            frameBuf.Clear();
                        }
                    }
                    prev = b;
                }
            }

            await proc.WaitForExitAsync(ct);
            await stderrTask.ConfigureAwait(false);
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }

        return result;
    }

    /// <summary>Extracts a single preview frame as a Bitmap at the specified timestamp.</summary>
    public static async Task<Bitmap?> ExtractFrameAsync(
        string videoPath,
        double seconds,
        int maxWidth = 480,
        CancellationToken ct = default)
    {
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(videoPath))
            return null;

        double safeSec = Math.Max(0.0, seconds);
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
        psi.ArgumentList.Add("-ss");
        psi.ArgumentList.Add(safeSec.ToString("0.###", Inv));
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-frames:v");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add($"scale='min({maxWidth},iw)':-2");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("image2pipe");
        psi.ArgumentList.Add("-vcodec");
        psi.ArgumentList.Add("mjpeg");
        psi.ArgumentList.Add("-q:v");
        psi.ArgumentList.Add("5");
        psi.ArgumentList.Add("pipe:1");

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) return null;

            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(copyTask, proc.WaitForExitAsync(ct));
            _ = await errTask;

            if (ms.Length < 4) return null;
            ms.Position = 0;
            using var temp = new Bitmap(ms);
            return new Bitmap(temp);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return null;
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            return null;
        }
    }

    /// <summary>
    /// Streams real-time preview frames synced to the given clock function (elapsed playback seconds).
    /// </summary>
    public static async Task StreamFramesAsync(
        string videoPath,
        double startSeconds,
        int fps,
        int maxWidth,
        Action<Bitmap> onFrame,
        CancellationToken ct)
    {
        string? ffmpeg = MediaConverter.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(videoPath))
            return;

        double safeSec = Math.Max(0.0, startSeconds);
        int safeFps = Math.Clamp(fps, 8, 30);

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
        psi.ArgumentList.Add("-re");
        psi.ArgumentList.Add("-ss");
        psi.ArgumentList.Add(safeSec.ToString("0.###", Inv));
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(videoPath);
        psi.ArgumentList.Add("-an");
        psi.ArgumentList.Add("-vf");
        psi.ArgumentList.Add($"fps={safeFps},scale='min({maxWidth},iw)':-2");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("image2pipe");
        psi.ArgumentList.Add("-vcodec");
        psi.ArgumentList.Add("mjpeg");
        psi.ArgumentList.Add("-q:v");
        psi.ArgumentList.Add("6");
        psi.ArgumentList.Add("pipe:1");

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) return;

            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            Stream stdout = proc.StandardOutput.BaseStream;
            byte[] readBuf = new byte[65536];
            var frameBuf = new List<byte>(32768);
            bool inFrame = false;
            byte prev = 0;

            while (!ct.IsCancellationRequested)
            {
                int read = await stdout.ReadAsync(readBuf, ct);
                if (read <= 0) break;

                for (int i = 0; i < read; i++)
                {
                    byte b = readBuf[i];
                    if (!inFrame)
                    {
                        if (prev == 0xFF && b == 0xD8)
                        {
                            inFrame = true;
                            frameBuf.Clear();
                            frameBuf.Add(0xFF);
                            frameBuf.Add(0xD8);
                        }
                    }
                    else
                    {
                        frameBuf.Add(b);
                        if (prev == 0xFF && b == 0xD9)
                        {
                            inFrame = false;
                            if (frameBuf.Count > 16)
                            {
                                try
                                {
                                    using var ms = new MemoryStream(frameBuf.ToArray());
                                    using var temp = new Bitmap(ms);
                                    var bmp = new Bitmap(temp);
                                    onFrame(bmp);
                                }
                                catch { }
                            }
                            frameBuf.Clear();
                        }
                    }
                    prev = b;
                }
            }

            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            await stderrTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
    }
}
