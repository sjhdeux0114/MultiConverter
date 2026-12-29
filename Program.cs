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

            // 9. Test Images -> single multi-page PDF -> multiple JPGs
            string img1 = Path.Combine(tempDir, "page_a.png");
            string img2 = Path.Combine(tempDir, "page_b.png");
            string img3 = Path.Combine(tempDir, "page_c.png");
            File.Copy(samplePng, img1, overwrite: true);
            File.Copy(samplePng, img2, overwrite: true);
            File.Copy(samplePng, img3, overwrite: true);

            string mergedPdf = Path.Combine(tempDir, "merged_test.pdf");
            var mergeRes = await PdfService.CreatePdfFromImagesAsync([img1, img2, img3], mergedPdf, null, CancellationToken.None);
            if (!mergeRes.Success || mergeRes.OutputCount != 3 || !File.Exists(mergedPdf) || new FileInfo(mergedPdf).Length == 0)
                return 50;

            var pdfItem = MediaDetector.InspectFile(mergedPdf);
            if (pdfItem is null || pdfItem.MediaType != MediaType.Pdf || pdfItem.TargetFormat != "JPG")
                return 51;

            string pdfOutDir = Path.Combine(tempDir, "pdf_out");
            var pdfToJpgRes = await MediaConverter.ConvertAsync(pdfItem, pdfOutDir, CancellationToken.None);
            if (!pdfToJpgRes.Success || pdfToJpgRes.OutputCount != 3)
                return 52;
            for (int p = 1; p <= 3; p++)
            {
                string expectedJpg = Path.Combine(pdfOutDir, $"merged_test_0{p}.jpg");
                if (!File.Exists(expectedJpg) || new FileInfo(expectedJpg).Length == 0)
                    return 53;
            }

            // 10. Test PDF -> JPG with #001 batch numbering tag
            string pdfRenameDir = Path.Combine(tempDir, "pdf_rename_out");
            var pdfRenameRes = await MediaConverter.ConvertAsync(
                pdfItem,
                pdfRenameDir,
                CancellationToken.None,
                new BatchRenameOptions("_test", "", "#001"),
                0);
            if (!pdfRenameRes.Success || pdfRenameRes.OutputCount != 3)
                return 54;
            for (int p = 0; p < 3; p++)
            {
                string expectedJpg = Path.Combine(pdfRenameDir, $"merged_00{p}.jpg");
                if (!File.Exists(expectedJpg) || new FileInfo(expectedJpg).Length == 0)
                    return 55;
            }

            // 11. Test Audio multitrack project save/load, trim, volume, EQ, fade, and bounce
            double dur = await AudioEditorService.ProbeDurationAsync(sampleWav);
            if (dur < 0.3) return 60;

            float[] peaks = await AudioEditorService.ExtractWaveformPeaksAsync(sampleWav, 40);
            if (peaks.Length == 0) return 61;

            var proj = new AudioProject
            {
                Name = "selftest_mix",
                MasterVolume = 0.9,
                ExportFormat = "MP3",
                Tracks =
                [
                    new AudioTrack
                    {
                        FilePath = sampleWav,
                        DisplayName = "tone_a.wav",
                        SourceDuration = dur,
                        OffsetSeconds = 0.0,
                        TrimStartSeconds = 0.05,
                        TrimEndSeconds = Math.Min(dur, 0.45),
                        Volume = 0.8,
                        FadeInSeconds = 0.05,
                        FadeOutSeconds = 0.05,
                        EqBand1Db = 3,
                        EqBand2Db = 1,
                        EqBand3Db = -2,
                        EqBand4Db = 1,
                        EqBand5Db = 2
                    },
                    new AudioTrack
                    {
                        FilePath = sampleWav,
                        DisplayName = "tone_b.wav",
                        SourceDuration = dur,
                        OffsetSeconds = 0.25,
                        TrimStartSeconds = 0.0,
                        TrimEndSeconds = dur,
                        Volume = 0.6,
                        FadeInSeconds = 0.05,
                        FadeOutSeconds = 0.05
                    }
                ]
            };

            string projPath = Path.Combine(tempDir, "test_project.mcproj");
            AudioProjectStore.Save(proj, projPath);
            var loaded = AudioProjectStore.Load(projPath);
            if (loaded.Tracks.Count != 2 || Math.Abs(loaded.Tracks[1].OffsetSeconds - 0.25) > 0.01)
                return 62;

            string bouncedMp3 = Path.Combine(tempDir, "bounced.mp3");
            var bounceRes = await AudioEditorService.BounceAsync(loaded, bouncedMp3, "MP3");
            if (!bounceRes.Success || !File.Exists(bouncedMp3) || new FileInfo(bouncedMp3).Length == 0)
                return 63;

            double bouncedDur = await AudioEditorService.ProbeDurationAsync(bouncedMp3);
            if (bouncedDur < 0.6) return 64;

            // 12. Test HWPX detection and built-in native HWPX -> DOCX conversion
            string sampleHwpx = Path.Combine(tempDir, "sample.hwpx");
            WriteSampleHwpx(sampleHwpx);
            var docItem = MediaDetector.InspectFile(sampleHwpx);
            if (docItem is null || docItem.MediaType != MediaType.Document || docItem.TargetFormat != "HWP")
                return 70;

            string outDocx = Path.Combine(tempDir, "sample.docx");
            var docxRes = DocumentConverter.ConvertHwpxToDocxNative(sampleHwpx, outDocx);
            if (!docxRes.Success || !File.Exists(outDocx) || new FileInfo(outDocx).Length == 0)
                return 71;

            using (var docxZip = System.IO.Compression.ZipFile.OpenRead(outDocx))
            {
                var docXmlEntry = docxZip.GetEntry("word/document.xml");
                if (docXmlEntry is null) return 72;
                using var sr = new StreamReader(docXmlEntry.Open());
                string xmlText = sr.ReadToEnd();
                if (!xmlText.Contains("안녕하세요") || !xmlText.Contains("셀1"))
                    return 73;
            }

            // 13. If sample hwpx_complete_guide.hwpx exists in cwd, verify end-to-end conversion
            string realSample = Path.Combine(Environment.CurrentDirectory, "hwpx_complete_guide.hwpx");
            if (File.Exists(realSample))
            {
                string realOut = Path.Combine(tempDir, "hwpx_complete_guide.docx");
                var realRes = DocumentConverter.ConvertHwpxToDocxNative(realSample, realOut);
                if (!realRes.Success || !File.Exists(realOut) || new FileInfo(realOut).Length == 0)
                    return 74;
                using var realZip = System.IO.Compression.ZipFile.OpenRead(realOut);
                var realDocEntry = realZip.GetEntry("word/document.xml");
                if (realDocEntry is null) return 75;
                _ = System.Xml.Linq.XDocument.Load(realDocEntry.Open());

                string realHwp = Path.Combine(tempDir, "hwpx_complete_guide.hwp");
                var realHwpRes = DocumentConverter.ConvertHwpxToHwpNative(realSample, realHwp);
                if (!realHwpRes.Success || !File.Exists(realHwp) || new FileInfo(realHwp).Length < 512)
                    return 76;
                byte[] magic = new byte[4];
                using (var hfs = File.OpenRead(realHwp))
                    hfs.ReadExactly(magic);
                if (magic[0] != 0xD0 || magic[1] != 0xCF || magic[2] != 0x11 || magic[3] != 0xE0)
                    return 77;

                // 14. Test pure .NET HWP -> HWPX -> DOCX roundtrip (zero hwp.exe usage)
                string roundtripHwpx = Path.Combine(tempDir, "roundtrip.hwpx");
                var toHwpxRes = NativeHwpReader.ConvertHwpToHwpxNative(realHwp, roundtripHwpx);
                if (!toHwpxRes.Success || !File.Exists(roundtripHwpx) || new FileInfo(roundtripHwpx).Length == 0)
                    return 78;

                string roundtripDocx = Path.Combine(tempDir, "roundtrip.docx");
                var toDocxRes = DocumentConverter.ConvertHwpxToDocxNative(roundtripHwpx, roundtripDocx);
                if (!toDocxRes.Success || !File.Exists(roundtripDocx) || new FileInfo(roundtripDocx).Length == 0)
                    return 79;
            }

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

    private static void WriteSampleHwpx(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
        var entry = zip.CreateEntry("Contents/section0.xml");
        using var sw = new StreamWriter(entry.Open());
        sw.Write("""
            <?xml version="1.0" encoding="UTF-8"?>
            <hs:sec xmlns:hs="http://www.hancom.co.kr/hwpml/2011/section"
                    xmlns:hp="http://www.hancom.co.kr/hwpml/2011/paragraph">
              <hp:p>
                <hp:run><hp:t>안녕하세요 HWPX 테스트</hp:t></hp:run>
              </hp:p>
              <hp:p>
                <hp:run>
                  <hp:tbl>
                    <hp:tr>
                      <hp:tc>
                        <hp:subList>
                          <hp:p><hp:run><hp:t>셀1</hp:t></hp:run></hp:p>
                        </hp:subList>
                      </hp:tc>
                    </hp:tr>
                  </hp:tbl>
                </hp:run>
              </hp:p>
            </hs:sec>
            """);
    }
}
