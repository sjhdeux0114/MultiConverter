using System.Drawing.Imaging;
using MultiConverter.Models;
using MultiConverter.Services;

namespace MultiConverter;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
        {
            return RunSelfTestAsync().GetAwaiter().GetResult();
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }

    private static async Task<int> RunSelfTestAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MultiConverterSelfTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Create a sample transparent PNG image
            string samplePng = Path.Combine(tempDir, "sample.png");
            using (var bmp = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                using var brush = new SolidBrush(Color.FromArgb(200, 37, 99, 235));
                g.FillEllipse(brush, 8, 8, 48, 48);
                bmp.Save(samplePng, ImageFormat.Png);
            }

            // 2. Create a sample 1-second 440Hz PCM WAV audio file
            string sampleWav = Path.Combine(tempDir, "tone.wav");
            WriteSampleSineWav(sampleWav);

            // 3. Test mixed auto-detection
            var imgItem = MediaDetector.InspectFile(samplePng);
            var audItem = MediaDetector.InspectFile(sampleWav);
            if (imgItem is null || imgItem.MediaType != MediaType.Image) return 10;
            if (audItem is null || audItem.MediaType != MediaType.Audio) return 11;

            // 4. Test Image -> JPG, ICO, WEBP
            foreach (string fmt in new[] { "JPG", "ICO", "WEBP" })
            {
                imgItem.TargetFormat = fmt;
                var res = await MediaConverter.ConvertAsync(imgItem, tempDir, CancellationToken.None);
                if (!res.Success || string.IsNullOrEmpty(res.OutputPath) || !File.Exists(res.OutputPath) || new FileInfo(res.OutputPath).Length == 0)
                {
                    File.WriteAllText(Path.Combine(tempDir, "error.txt"), $"Image->{fmt} failed: {res.ErrorMessage}");
                    return 20;
                }
            }

            // 5. Test Audio -> MP3, FLAC, OGG
            foreach (string fmt in new[] { "MP3", "FLAC", "OGG" })
            {
                audItem.TargetFormat = fmt;
                var res = await MediaConverter.ConvertAsync(audItem, tempDir, CancellationToken.None);
                if (!res.Success || string.IsNullOrEmpty(res.OutputPath) || !File.Exists(res.OutputPath) || new FileInfo(res.OutputPath).Length == 0)
                {
                    File.WriteAllText(Path.Combine(tempDir, "error.txt"), $"Audio->{fmt} failed: {res.ErrorMessage}");
                    return 30;
                }
            }

            // 6. Test batch filename transformation rules
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("_UE5", "", ""), 0)
                != "bg_layer1_0_Far.png") return 40;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("_UE5", "AB", ""), 0)
                != "bg_layer1_0_FarAB.png") return 41;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("", "", "#01"), 0)
                != "bg_layer1_0_Far_UE5_00.png") return 42;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("", "", "#01"), 2)
                != "bg_layer1_0_Far_UE5_02.png") return 43;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("", "", "#001"), 0)
                != "bg_layer1_0_Far_UE5_000.png") return 44;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("", "", "#001"), 1)
                != "bg_layer1_0_Far_UE5_001.png") return 45;
            if (FileNameTransformer.TransformFileName("bg_layer1_0_Far_UE5.webp", "PNG", new BatchRenameOptions("_UE5", "", "#01"), 1)
                != "bg_layer1_0_Far_01.png") return 46;

            // 7. Test end-to-end conversion with batch rename options
            string renameSrc = Path.Combine(tempDir, "bg_layer1_0_Far_UE5.png");
            File.Copy(samplePng, renameSrc, overwrite: true);
            var renameItem = MediaDetector.InspectFile(renameSrc);
            if (renameItem is null) return 47;
            renameItem.TargetFormat = "JPG";
            var renameRes = await MediaConverter.ConvertAsync(
                renameItem,
                tempDir,
                CancellationToken.None,
                new BatchRenameOptions("_UE5", "", "#01"),
                0);
            if (!renameRes.Success || Path.GetFileName(renameRes.OutputPath) != "bg_layer1_0_Far_00.jpg")
                return 48;

            // 8. Verify embedded app icon resource
            using var iconStream = typeof(Program).Assembly.GetManifestResourceStream("MultiConverter.Assets.app.ico");
            if (iconStream is null || iconStream.Length == 0) return 49;

            return 0;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void WriteSampleSineWav(string path)
    {
        const int sampleRate = 44100;
        const short channels = 1;
        const short bitsPerSample = 16;
        const int numSamples = sampleRate / 2; // 0.5 sec
        int dataBytes = numSamples * channels * (bitsPerSample / 8);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < numSamples; i++)
        {
            short sample = (short)(Math.Sin(2 * Math.PI * 440.0 * i / sampleRate) * 12000);
            bw.Write(sample);
        }
    }
}
