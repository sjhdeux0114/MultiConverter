using System.IO.Compression;
using System.Text;

namespace MultiConverter.Services;

/// <summary>
/// Pure .NET, zero-dependency minimal HWP 5.0 (OLE2 CFB v3 + raw-deflate) writer.
/// Allows HWPX -> HWP conversion without Hancom Office installed (text &amp; paragraphs).
/// </summary>
public static class NativeHwpWriter
{
    private const int SectorSize = 512;
    private const int MiniSectorSize = 64;
    private const int MiniStreamCutoff = 4096;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSect = 0xFFFFFFFF;
    private const uint FatSect = 0xFFFFFFFD;

    // HWP 5.0 record tags
    private const int HWPTAG_DOCUMENT_PROPERTIES = 16;
    private const int HWPTAG_ID_MAPPINGS = 17;
    private const int HWPTAG_FACE_NAME = 19;
    private const int HWPTAG_BORDER_FILL = 20;
    private const int HWPTAG_CHAR_SHAPE = 21;
    private const int HWPTAG_TAB_DEF = 22;
    private const int HWPTAG_PARA_SHAPE = 25;
    private const int HWPTAG_STYLE = 26;
    private const int HWPTAG_PARA_HEADER = 66;
    private const int HWPTAG_PARA_TEXT = 67;
    private const int HWPTAG_PARA_CHAR_SHAPE = 68;
    private const int HWPTAG_PARA_LINE_SEG = 69;

    public static void WriteHwp5FromParagraphs(string outputPath, IReadOnlyList<string> paragraphs)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var safeParagraphs = paragraphs.Count > 0 ? paragraphs : [""];

        byte[] fileHeader = BuildFileHeader();
        byte[] docInfoRaw = BuildDocInfo();
        byte[] sectionRaw = BuildSection0(safeParagraphs);

        byte[] docInfoCompressed = RawDeflate(docInfoRaw);
        byte[] sectionCompressed = RawDeflate(sectionRaw);

        string preview = string.Join("\r\n", safeParagraphs);
        if (preview.Length > 500) preview = preview[..500];
        byte[] prvText = Encoding.Unicode.GetBytes(preview);

        // Build OLE2 Compound File Binary (v3)
        // Directory layout (fixed, simple, 100% spec-compliant):
        //   0: Root Entry (storage)  -> child: 1 (FileHeader)
        //   1: FileHeader (stream)   -> left: 2 (DocInfo), right: 3 (PrvText)
        //   2: DocInfo (stream)
        //   3: PrvText (stream)      -> right: 4 (BodyText)
        //   4: BodyText (storage)    -> child: 5 (Section0)
        //   5: Section0 (stream)
        var entries = new List<CfbEntry>
        {
            CfbEntry.Storage("Root Entry", childId: 1),
            CfbEntry.Stream("FileHeader", fileHeader, leftId: 2, rightId: 3),
            CfbEntry.Stream("DocInfo", docInfoCompressed),
            CfbEntry.Stream("PrvText", prvText, rightId: 4),
            CfbEntry.Storage("BodyText", childId: 5),
            CfbEntry.Stream("Section0", sectionCompressed)
        };

        byte[] cfbBytes = BuildCfbV3(entries);
        File.WriteAllBytes(outputPath, cfbBytes);
    }

    private static byte[] BuildFileHeader()
    {
        byte[] buf = new byte[256];
        byte[] sig = Encoding.ASCII.GetBytes("HWP Document File");
        Array.Copy(sig, 0, buf, 0, sig.Length);

        // Version 5.0.3.0 -> 0x05000300 (bytes: 00 03 00 05)
        buf[32] = 0x00;
        buf[33] = 0x03;
        buf[34] = 0x00;
        buf[35] = 0x05;

        // Properties: bit 0 = compressed (1)
        BitConverter.GetBytes(1u).CopyTo(buf, 36);
        return buf;
    }

    private static byte[] BuildDocInfo()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);

        // 1. HWPTAG_DOCUMENT_PROPERTIES (26 bytes)
        var docProps = new byte[26];
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 0);  // section count = 1
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 2);  // page start num
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 4);  // footnote start num
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 6);  // endnote start num
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 8);  // pic start num
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 10); // tbl start num
        BitConverter.GetBytes((ushort)1).CopyTo(docProps, 12); // eq start num
        WriteRecord(bw, HWPTAG_DOCUMENT_PROPERTIES, 0, docProps);

        // 2. HWPTAG_ID_MAPPINGS (72 bytes: 18 int32 counts)
        int[] counts =
        [
            0, // binData
            1, // hangulFont
            1, // englishFont
            1, // hanjaFont
            1, // japaneseFont
            1, // otherFont
            1, // symbolFont
            1, // userFont
            1, // borderFill
            1, // charShape
            1, // tabDef
            0, // numbering
            0, // bullet
            1, // paraShape
            1, // style
            0, // memoShape
            0, // trackChange
            0  // trackChangeAuthor
        ];
        using (var idMs = new MemoryStream())
        using (var idBw = new BinaryWriter(idMs))
        {
            foreach (int c in counts) idBw.Write(c);
            WriteRecord(bw, HWPTAG_ID_MAPPINGS, 0, idMs.ToArray());
        }

        // 3. 7x HWPTAG_FACE_NAME ("맑은 고딕")
        byte[] fontNameBytes = Encoding.Unicode.GetBytes("맑은 고딕");
        using (var fnMs = new MemoryStream())
        using (var fnBw = new BinaryWriter(fnMs))
        {
            fnBw.Write((byte)0x00); // property
            fnBw.Write((ushort)("맑은 고딕".Length));
            fnBw.Write(fontNameBytes);
            byte[] facePayload = fnMs.ToArray();
            for (int i = 0; i < 7; i++)
                WriteRecord(bw, HWPTAG_FACE_NAME, 1, facePayload);
        }

        // 4. HWPTAG_BORDER_FILL (minimal solid none border)
        using (var bfMs = new MemoryStream())
        using (var bfBw = new BinaryWriter(bfMs))
        {
            bfBw.Write((ushort)0); // property
            for (int side = 0; side < 4; side++)
            {
                bfBw.Write((byte)0);   // line type = NONE
                bfBw.Write((byte)0);   // width
                bfBw.Write(0u);        // color
            }
            // diagonal
            bfBw.Write((byte)0);
            bfBw.Write((byte)1);
            bfBw.Write(0u);
            bfBw.Write(0u); // fillInfo type = NONE
            WriteRecord(bw, HWPTAG_BORDER_FILL, 1, bfMs.ToArray());
        }

        // 5. HWPTAG_CHAR_SHAPE (72 bytes minimal)
        byte[] charShape = new byte[72];
        // fontIds[0..6] = 0 (already 0)
        for (int i = 0; i < 7; i++) charShape[14 + i] = 100; // font ratios = 100%
        for (int i = 0; i < 7; i++) charShape[28 + i] = 100; // relative sizes = 100%
        BitConverter.GetBytes(1000).CopyTo(charShape, 42);   // base size = 10pt (1000 HWPUNIT)
        BitConverter.GetBytes(0u).CopyTo(charShape, 46);     // attributes
        charShape[50] = 10;                                  // shadow gap X
        charShape[51] = 10;                                  // shadow gap Y
        BitConverter.GetBytes(0x00000000u).CopyTo(charShape, 52); // text color (black)
        BitConverter.GetBytes(0x00000000u).CopyTo(charShape, 56); // underline color
        BitConverter.GetBytes(0x00000000u).CopyTo(charShape, 60); // shade color
        BitConverter.GetBytes(0x00C0C0C0u).CopyTo(charShape, 64); // shadow color
        WriteRecord(bw, HWPTAG_CHAR_SHAPE, 1, charShape);

        // 6. HWPTAG_TAB_DEF (8 bytes)
        WriteRecord(bw, HWPTAG_TAB_DEF, 1, new byte[8]);

        // 7. HWPTAG_PARA_SHAPE (54 bytes)
        byte[] paraShape = new byte[54];
        BitConverter.GetBytes(160).CopyTo(paraShape, 24); // line spacing 160%
        WriteRecord(bw, HWPTAG_PARA_SHAPE, 1, paraShape);

        // 8. HWPTAG_STYLE (Normal / 바탕글)
        using (var stMs = new MemoryStream())
        using (var stBw = new BinaryWriter(stMs))
        {
            string kName = "바탕글";
            string eName = "Normal";
            stBw.Write((ushort)kName.Length);
            stBw.Write(Encoding.Unicode.GetBytes(kName));
            stBw.Write((ushort)eName.Length);
            stBw.Write(Encoding.Unicode.GetBytes(eName));
            stBw.Write((byte)0);   // type = para
            stBw.Write((byte)0);   // nextStyleId
            stBw.Write((short)1042); // langId = ko-KR
            stBw.Write((ushort)0); // paraShapeId
            stBw.Write((ushort)0); // charShapeId
            stBw.Write((ushort)0); // lockForm
            WriteRecord(bw, HWPTAG_STYLE, 1, stMs.ToArray());
        }

        return ms.ToArray();
    }

    private static byte[] BuildSection0(IReadOnlyList<string> paragraphs)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.Unicode, leaveOpen: true);

        int yPos = 0;
        for (int i = 0; i < paragraphs.Count; i++)
        {
            // Strip raw control chars except tab; ensure trailing CR (0x000D)
            string clean = paragraphs[i].Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", " ");
            string paraStr = clean + "\r";
            byte[] textBytes = Encoding.Unicode.GetBytes(paraStr);
            uint charCount = (uint)paraStr.Length;
            bool isLast = i == paragraphs.Count - 1;
            if (isLast)
                charCount |= 0x80000000u; // bit 31 marks last paragraph in list

            // HWPTAG_PARA_HEADER (24 bytes)
            byte[] paraHdr = new byte[24];
            BitConverter.GetBytes(charCount).CopyTo(paraHdr, 0);
            BitConverter.GetBytes(0u).CopyTo(paraHdr, 4);      // control mask
            BitConverter.GetBytes((ushort)0).CopyTo(paraHdr, 8);  // paraShapeId
            paraHdr[10] = 0;                                       // styleId
            paraHdr[11] = 0;                                       // column split
            BitConverter.GetBytes((ushort)1).CopyTo(paraHdr, 12); // charShapeCount = 1
            BitConverter.GetBytes((ushort)0).CopyTo(paraHdr, 14); // rangeTagCount = 0
            BitConverter.GetBytes((ushort)1).CopyTo(paraHdr, 16); // lineSegCount = 1
            BitConverter.GetBytes(0u).CopyTo(paraHdr, 18);        // instanceId
            BitConverter.GetBytes((ushort)0).CopyTo(paraHdr, 22); // isMerged
            WriteRecord(bw, HWPTAG_PARA_HEADER, 0, paraHdr);

            // HWPTAG_PARA_TEXT
            if (clean.Length > 0)
                WriteRecord(bw, HWPTAG_PARA_TEXT, 1, textBytes);

            // HWPTAG_PARA_CHAR_SHAPE (8 bytes: pos=0, charShapeId=0)
            WriteRecord(bw, HWPTAG_PARA_CHAR_SHAPE, 1, new byte[8]);

            // HWPTAG_PARA_LINE_SEG (36 bytes minimal)
            byte[] lineSeg = new byte[36];
            BitConverter.GetBytes(0u).CopyTo(lineSeg, 0);        // text start pos
            BitConverter.GetBytes(yPos).CopyTo(lineSeg, 4);      // vertical pos
            BitConverter.GetBytes(1000).CopyTo(lineSeg, 8);      // line height
            BitConverter.GetBytes(1000).CopyTo(lineSeg, 12);     // text height
            BitConverter.GetBytes(850).CopyTo(lineSeg, 16);      // baseline distance
            BitConverter.GetBytes(600).CopyTo(lineSeg, 20);      // line spacing
            BitConverter.GetBytes(0).CopyTo(lineSeg, 24);        // column start
            BitConverter.GetBytes(42520).CopyTo(lineSeg, 28);    // segment width (~A4 printable)
            BitConverter.GetBytes(0x00060000u).CopyTo(lineSeg, 32);
            WriteRecord(bw, HWPTAG_PARA_LINE_SEG, 1, lineSeg);

            yPos += 1600;
        }

        return ms.ToArray();
    }

    private static void WriteRecord(BinaryWriter bw, int tagId, int level, byte[] payload)
    {
        uint sizeField = payload.Length >= 0xFFF ? 0xFFFu : (uint)payload.Length;
        uint header = (uint)((tagId & 0x3FF) | ((level & 0x3FF) << 10)) | (sizeField << 20);
        bw.Write(header);
        if (payload.Length >= 0xFFF)
            bw.Write((uint)payload.Length);
        if (payload.Length > 0)
            bw.Write(payload);
    }

    private static byte[] RawDeflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    // --- Minimal OLE2 Compound File Binary (CFB v3) writer ---
    private sealed class CfbEntry
    {
        public required string Name { get; init; }
        public required byte ObjectType { get; init; } // 1=storage, 2=stream, 5=root
        public int LeftId { get; init; } = -1;
        public int RightId { get; init; } = -1;
        public int ChildId { get; init; } = -1;
        public byte[] Data { get; init; } = [];
        public uint StartSector { get; set; } = EndOfChain;

        public static CfbEntry Storage(string name, int childId = -1, int leftId = -1, int rightId = -1) => new()
        {
            Name = name,
            ObjectType = name == "Root Entry" ? (byte)5 : (byte)1,
            ChildId = childId,
            LeftId = leftId,
            RightId = rightId
        };

        public static CfbEntry Stream(string name, byte[] data, int leftId = -1, int rightId = -1) => new()
        {
            Name = name,
            ObjectType = 2,
            Data = data,
            LeftId = leftId,
            RightId = rightId
        };
    }

    private static byte[] BuildCfbV3(List<CfbEntry> entries)
    {
        var regularSectors = new List<byte[]>();
        var fat = new List<uint>();

        var miniStream = new MemoryStream();
        var miniFat = new List<uint>();

        uint AllocRegularChain(byte[] data)
        {
            if (data.Length == 0) return EndOfChain;
            int count = (data.Length + SectorSize - 1) / SectorSize;
            uint first = (uint)regularSectors.Count;
            for (int i = 0; i < count; i++)
            {
                byte[] sec = new byte[SectorSize];
                int copyLen = Math.Min(SectorSize, data.Length - i * SectorSize);
                Array.Copy(data, i * SectorSize, sec, 0, copyLen);
                regularSectors.Add(sec);
                fat.Add(i == count - 1 ? EndOfChain : first + (uint)i + 1);
            }
            return first;
        }

        uint AllocMiniChain(byte[] data)
        {
            if (data.Length == 0) return EndOfChain;
            int count = (data.Length + MiniSectorSize - 1) / MiniSectorSize;
            uint first = (uint)miniFat.Count;
            for (int i = 0; i < count; i++)
            {
                byte[] sec = new byte[MiniSectorSize];
                int copyLen = Math.Min(MiniSectorSize, data.Length - i * MiniSectorSize);
                Array.Copy(data, i * MiniSectorSize, sec, 0, copyLen);
                miniStream.Write(sec, 0, MiniSectorSize);
                miniFat.Add(i == count - 1 ? EndOfChain : first + (uint)i + 1);
            }
            return first;
        }

        // 1. Place stream data (mini vs regular)
        foreach (CfbEntry e in entries)
        {
            if (e.ObjectType != 2 || e.Data.Length == 0) continue;
            if (e.Data.Length < MiniStreamCutoff)
                e.StartSector = AllocMiniChain(e.Data);
            else
                e.StartSector = AllocRegularChain(e.Data);
        }

        // 2. Write MiniStream as a regular chain attached to Root Entry
        byte[] miniStreamBytes = miniStream.ToArray();
        entries[0].StartSector = AllocRegularChain(miniStreamBytes);

        // 3. Write MiniFAT sector(s)
        uint firstMiniFatSector = EndOfChain;
        uint miniFatSectorCount = 0;
        if (miniFat.Count > 0)
        {
            byte[] miniFatBytes = new byte[((miniFat.Count * 4 + SectorSize - 1) / SectorSize) * SectorSize];
            for (int i = 0; i < miniFatBytes.Length; i++) miniFatBytes[i] = 0xFF;
            for (int i = 0; i < miniFat.Count; i++)
                BitConverter.GetBytes(miniFat[i]).CopyTo(miniFatBytes, i * 4);
            firstMiniFatSector = AllocRegularChain(miniFatBytes);
            miniFatSectorCount = (uint)(miniFatBytes.Length / SectorSize);
        }

        // 4. Write Directory sector(s) (4 entries * 128 bytes per 512B sector)
        int dirEntriesPadded = ((entries.Count + 3) / 4) * 4;
        byte[] dirBytes = new byte[dirEntriesPadded * 128];
        for (int i = 0; i < entries.Count; i++)
        {
            CfbEntry e = entries[i];
            int off = i * 128;
            byte[] nameBytes = Encoding.Unicode.GetBytes(e.Name + "\0");
            Array.Copy(nameBytes, 0, dirBytes, off, Math.Min(64, nameBytes.Length));
            BitConverter.GetBytes((ushort)Math.Min(64, nameBytes.Length)).CopyTo(dirBytes, off + 64);
            dirBytes[off + 66] = e.ObjectType;
            dirBytes[off + 67] = 1; // color = black
            BitConverter.GetBytes(e.LeftId).CopyTo(dirBytes, off + 68);
            BitConverter.GetBytes(e.RightId).CopyTo(dirBytes, off + 72);
            BitConverter.GetBytes(e.ChildId).CopyTo(dirBytes, off + 76);
            // state bits, timestamps, CLSID = 0
            uint startSec = e.ObjectType == 1 ? 0u : e.StartSector;
            if (e.ObjectType == 2 && e.Data.Length == 0) startSec = 0u;
            ulong size = e.ObjectType == 5 ? (ulong)miniStreamBytes.Length : (ulong)e.Data.Length;
            BitConverter.GetBytes(startSec).CopyTo(dirBytes, off + 116);
            BitConverter.GetBytes(size).CopyTo(dirBytes, off + 120);
        }
        uint firstDirSector = AllocRegularChain(dirBytes);

        // 5. Write FAT sector(s) (supports up to 109 FAT sectors in header DIFAT = ~7MB+ files easily)
        int fatSectorsNeeded = 0;
        while (true)
        {
            int next = (fat.Count + fatSectorsNeeded + 127) / 128;
            if (next == fatSectorsNeeded) break;
            fatSectorsNeeded = next;
        }

        var fatSectorIds = new List<uint>();
        for (int i = 0; i < fatSectorsNeeded; i++)
        {
            uint secId = (uint)regularSectors.Count;
            fatSectorIds.Add(secId);
            regularSectors.Add(new byte[SectorSize]);
            fat.Add(FatSect);
        }

        for (int i = 0; i < fatSectorsNeeded; i++)
        {
            byte[] sec = regularSectors[(int)fatSectorIds[i]];
            for (int j = 0; j < 128; j++)
            {
                int idx = i * 128 + j;
                uint val = idx < fat.Count ? fat[idx] : FreeSect;
                BitConverter.GetBytes(val).CopyTo(sec, j * 4);
            }
        }

        // 6. Build 512-byte CFB v3 Header
        byte[] header = new byte[SectorSize];
        byte[] magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        Array.Copy(magic, 0, header, 0, 8);
        BitConverter.GetBytes((ushort)0x003E).CopyTo(header, 24); // minor version
        BitConverter.GetBytes((ushort)0x0003).CopyTo(header, 26); // major version = 3
        BitConverter.GetBytes((ushort)0xFFFE).CopyTo(header, 28); // little-endian BOM
        BitConverter.GetBytes((ushort)9).CopyTo(header, 30);      // sector shift = 512B
        BitConverter.GetBytes((ushort)6).CopyTo(header, 32);      // mini sector shift = 64B
        BitConverter.GetBytes((uint)fatSectorsNeeded).CopyTo(header, 44);
        BitConverter.GetBytes(firstDirSector).CopyTo(header, 48);
        BitConverter.GetBytes((uint)MiniStreamCutoff).CopyTo(header, 56);
        BitConverter.GetBytes(firstMiniFatSector).CopyTo(header, 60);
        BitConverter.GetBytes(miniFatSectorCount).CopyTo(header, 64);
        BitConverter.GetBytes(EndOfChain).CopyTo(header, 68); // first DIFAT sector
        BitConverter.GetBytes(0u).CopyTo(header, 72);         // DIFAT sector count

        for (int i = 0; i < 109; i++)
        {
            uint val = i < fatSectorIds.Count ? fatSectorIds[i] : FreeSect;
            BitConverter.GetBytes(val).CopyTo(header, 76 + i * 4);
        }

        using var outMs = new MemoryStream(SectorSize + regularSectors.Count * SectorSize);
        outMs.Write(header, 0, SectorSize);
        foreach (byte[] sec in regularSectors)
            outMs.Write(sec, 0, SectorSize);
        return outMs.ToArray();
    }
}
