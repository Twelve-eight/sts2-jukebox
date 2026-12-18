using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using SpireJukebox.Core;

namespace SpireJukebox.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = [];

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length >= 2 && string.Equals(args[0], "--audit-pe", StringComparison.OrdinalIgnoreCase))
        {
            return AuditPeAssemblyRefs(args[1]);
        }

        Console.WriteLine("=== SpireJukebox Core & Regression Unit Test Suite (.NET 9) ===");

        // 1. AudioTagReader core + M3 regression tests
        Run("AudioTagReader: ID3v2.3 UTF-8 Title + Artist (CJK)", TestId3v23Utf8);
        Run("AudioTagReader: ID3v2.3 UTF-16 LE BOM Title + Artist", TestId3v23Utf16LeBom);
        Run("AudioTagReader: ID3v2.3 UTF-16 BE BOM + ID3v2.4 Synchsafe UTF-8", TestId3v23Utf16BeAndV24);
        Run("AudioTagReader: ID3v1 Trailing TAG Fallback", TestId3v1Fallback);
        Run("AudioTagReader: Ogg Vorbis Comment (OggS + 0x03vorbis)", TestOggVorbisComment);
        Run("AudioTagReader: FLAC METADATA_BLOCK_VORBIS_COMMENT", TestFlacVorbisComment);
        Run("AudioTagReader: WAV RIFF LIST/INFO (INAM/IART)", TestWavRiffInfo);
        Run("AudioTagReader [M3]: WAV trailing LIST/INFO after 700KB data chunk", TestWavTrailingInfoAfterLargeDataChunk);
        Run("AudioTagReader [M3]: FLAC & ID3v2 tags after 700KB PICTURE/APIC block", TestFlacAndId3v2AfterLargePicture);
        Run("AudioTagReader [M3]: Vorbis >64KB METADATA_BLOCK_PICTURE followed by TITLE/ARTIST", TestVorbisOversizedPictureCommentBeforeTitle);
        Run("AudioTagReader [M3]: GBK (CP936) Chinese tags + UTF-16 odd-length + ID3v2.2/synchsafe guards", TestGbkChineseTagsAndEdgeCases);
        Run("AudioTagReader: Corrupt / Truncated / Empty / Missing Safe Fallback", TestCorruptAndFallback);

        // 2. GameTrackCatalog & GalGame Toast formatting tests
        Run("GameTrackCatalog: All 24 live v0.115.0 StS2 tracks preserve official untranslated English names & trigger scenarios", TestAllVanillaTracks);
        Run("GameTrackCatalog: Boss dynamic phases, search by ZH boss names & non-clobbering Act Progress guard", TestBossPhasesAndScenarioSearch);
        Run("GameTrackCatalog: Unknown custom FMOD & res:// path beautification", TestUnknownTrackBeautify);
        Run("GameTrackCatalog: Middle-ellipsis path truncation & GalGame Toast format", TestToastFormatting);

        // 3. JukeboxConfigStore tests
        Run("JukeboxConfigStore: JSON round-trip, key normalization, clamping & defaults", TestConfigPersistenceAndNormalization);
        Run("JukeboxConfigStore: Corrupt JSON recovers gracefully to defaults", TestCorruptConfigRecovery);

        // 4. AsciiPathBridge core + B1 regression tests
        Run("AsciiPathBridge: Pure ASCII passthrough & CJK hardlink bridge", TestAsciiPathBridge);
        Run("AsciiPathBridge [B1]: Read-only source 1st/2nd play, source attr preserved & temp copy cleanup", TestAsciiPathBridgeReadOnlyAndCleanup);
        Run("AsciiPathBridge [B1]: ResolveAsciiCacheDirectory avoids non-ASCII user profile", TestAsciiCacheDirResolution);

        // 5. JukeboxController core + M1/M2/Minor regression tests
        Run("JukeboxController: Folder scan, search filter & track tag extraction", TestControllerScanAndFilter);
        Run("JukeboxController [M1]: LocalVolumeMath FMOD vs Godot fallback (no double Master)", TestLocalVolumeMathNoDoubleMaster);
        Run("JukeboxController [M1]: Short-play (<1.5s x3) auto-advance circuit breaker", TestShortPlayCircuitBreaker);
        Run("JukeboxController [M2]: Live hook BGM/Master sync, BaseLib UpdateVolumes & Stop reset to 100%", TestControllerMuteRestoreAndLiveVolumes);
        Run("JukeboxController [Minor]: Loop modes & PlayFile failure preserves index/history", TestControllerLoopModesAndFailureSafety);
        Run("Favorites & External Links: Persistence, cross-source filter & strict https-only sanitization", TestFavoritesAndExternalLinks);

        Console.WriteLine();
        Console.WriteLine($"=== SUMMARY: {_passed} passed, {_failed} failed ===");
        if (Failures.Count > 0)
        {
            foreach (string f in Failures)
                Console.Error.WriteLine("  FAIL: " + f);
            return 1;
        }
        return 0;
    }

    private static int AuditPeAssemblyRefs(string dllPath)
    {
        if (!File.Exists(dllPath))
        {
            Console.Error.WriteLine($"[PE AUDIT FAIL] File not found: {dllPath}");
            return 2;
        }

        var fi = new FileInfo(dllPath);
        byte[] allBytes = File.ReadAllBytes(dllPath);
        string sha256 = Convert.ToHexString(SHA256.HashData(allBytes)).ToLowerInvariant();

        Console.WriteLine("=== PE AssemblyRefs Audit ===");
        Console.WriteLine($"File   : {fi.FullName}");
        Console.WriteLine($"Size   : {fi.Length} bytes");
        Console.WriteLine($"SHA-256: {sha256}");

        using var fs = new MemoryStream(allBytes, writable: false);
        using var pe = new PEReader(fs);
        if (!pe.HasMetadata)
        {
            Console.Error.WriteLine("[PE AUDIT FAIL] PE has no CLR metadata.");
            return 3;
        }

        var reader = pe.GetMetadataReader();
        var refs = new List<(string Name, Version Version)>();
        foreach (var handle in reader.AssemblyReferences)
        {
            var r = reader.GetAssemblyReference(handle);
            string name = reader.GetString(r.Name);
            refs.Add((name, r.Version));
        }

        refs.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        Console.WriteLine($"AssemblyRefs ({refs.Count}):");

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GodotSharp",
            "0Harmony",
            "sts2"
        };

        bool hasForbidden = false;
        foreach (var (name, ver) in refs)
        {
            bool isAllowed = allowed.Contains(name) || name.StartsWith("System.", StringComparison.OrdinalIgnoreCase);
            string marker = isAllowed ? "OK" : "UNEXPECTED";
            if (name.Contains("BaseLib", StringComparison.OrdinalIgnoreCase) || !isAllowed)
            {
                hasForbidden = true;
                marker = "FORBIDDEN";
            }
            Console.WriteLine($"  - {name} (v{ver}) [{marker}]");
        }

        if (hasForbidden)
        {
            Console.Error.WriteLine("[PE AUDIT FAIL] Unexpected or forbidden assembly reference detected!");
            return 4;
        }

        Console.WriteLine("[PE AUDIT PASS] Zero BaseLib / external mod dependencies; matches dependencies: [].");
        return 0;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            string msg = $"{name} -> {ex.GetType().Name}: {ex.Message}";
            Failures.Add(msg);
            Console.Error.WriteLine($"[FAIL] {msg}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected '{expected}', got '{actual}'");
    }

    private static void AssertNear(float expected, float actual, float eps, string label)
    {
        if (MathF.Abs(expected - actual) > eps)
            throw new Exception($"{label}: expected {expected:F4}, got {actual:F4}");
    }

    // ── Synthetic binary builders ───────────────────────────────────────────

    private static byte[] BuildId3v2(byte majorVersion, params (string FrameId, byte EncodingByte, byte[] TextBytes)[] frames)
    {
        return BuildId3v2Raw(majorVersion, 0, frames.Select(f =>
        {
            byte[] payload = new byte[1 + f.TextBytes.Length];
            payload[0] = f.EncodingByte;
            Buffer.BlockCopy(f.TextBytes, 0, payload, 1, f.TextBytes.Length);
            return (f.FrameId, (ushort)0, payload);
        }).ToArray());
    }

    private static byte[] BuildId3v2Raw(byte majorVersion, byte headerFlags, params (string FrameId, ushort Flags, byte[] Payload)[] frames)
    {
        using var body = new MemoryStream();
        foreach (var (id, flags, payload) in frames)
        {
            byte[] idBytes = Encoding.ASCII.GetBytes(id);
            body.Write(idBytes, 0, 4);
            byte[] sizeBuf = new byte[4];
            if (majorVersion == 4)
                WriteSynchsafeInt32(sizeBuf, 0, payload.Length);
            else
                BinaryPrimitives.WriteUInt32BigEndian(sizeBuf, (uint)payload.Length);
            body.Write(sizeBuf, 0, 4);
            byte[] flagBuf = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(flagBuf, flags);
            body.Write(flagBuf, 0, 2);
            body.Write(payload, 0, payload.Length);
        }

        byte[] allBody = body.ToArray();
        byte[] header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = majorVersion;
        header[4] = 0;
        header[5] = headerFlags;
        WriteSynchsafeInt32(header, 6, allBody.Length);

        byte[] full = new byte[header.Length + allBody.Length + 32];
        Buffer.BlockCopy(header, 0, full, 0, header.Length);
        Buffer.BlockCopy(allBody, 0, full, header.Length, allBody.Length);
        return full;
    }

    private static void WriteSynchsafeInt32(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)((value >> 21) & 0x7F);
        buf[offset + 1] = (byte)((value >> 14) & 0x7F);
        buf[offset + 2] = (byte)((value >> 7) & 0x7F);
        buf[offset + 3] = (byte)(value & 0x7F);
    }

    private static byte[] BuildVorbisCommentPayload(string vendor, params string[] comments)
    {
        using var ms = new MemoryStream();
        byte[] vendorBytes = Encoding.UTF8.GetBytes(vendor);
        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)vendorBytes.Length);
        ms.Write(u32);
        ms.Write(vendorBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)comments.Length);
        ms.Write(u32);
        foreach (string c in comments)
        {
            byte[] cb = Encoding.UTF8.GetBytes(c);
            BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)cb.Length);
            ms.Write(u32);
            ms.Write(cb);
        }
        return ms.ToArray();
    }

    private static byte[] BuildOggPagesForPacket(byte[] packetPayload, byte firstHeaderType)
    {
        using var all = new MemoryStream();
        int offset = 0;
        bool continued = false;
        while (offset < packetPayload.Length || !continued)
        {
            int maxPageBody = 255 * 20; // keep pages cleanly under 255 segments
            int chunk = Math.Min(maxPageBody, packetPayload.Length - offset);
            bool isLastPageOfPacket = (offset + chunk) >= packetPayload.Length;

            var segs = new List<byte>();
            int rem = chunk;
            while (rem >= 255)
            {
                segs.Add(255);
                rem -= 255;
            }
            if (isLastPageOfPacket)
            {
                segs.Add((byte)rem);
            }
            else if (rem > 0)
            {
                // Adjust chunk down to multiple of 255 so packet continues onto next page
                chunk -= rem;
            }

            byte hdrType = continued ? (byte)0x01 : firstHeaderType;
            all.Write(Encoding.ASCII.GetBytes("OggS"));
            all.WriteByte(0);
            all.WriteByte(hdrType);
            all.Write(new byte[8]);
            all.Write(new byte[4]);
            all.Write(new byte[4]);
            all.Write(new byte[4]);
            all.WriteByte((byte)segs.Count);
            foreach (byte s in segs) all.WriteByte(s);
            all.Write(packetPayload, offset, chunk);

            offset += chunk;
            continued = true;
            if (isLastPageOfPacket)
                break;
        }
        return all.ToArray();
    }

    private static byte[] BuildSyntheticOggComments(params string[] vorbisComments)
    {
        byte[] idPacket = new byte[30];
        idPacket[0] = 0x01;
        Encoding.ASCII.GetBytes("vorbis").CopyTo(idPacket, 1);

        byte[] vc = BuildVorbisCommentPayload("SpireJukeboxTestEncoder", vorbisComments);
        byte[] commentPacket = new byte[7 + vc.Length];
        commentPacket[0] = 0x03;
        Encoding.ASCII.GetBytes("vorbis").CopyTo(commentPacket, 1);
        Buffer.BlockCopy(vc, 0, commentPacket, 7, vc.Length);

        byte[] p0 = BuildOggPagesForPacket(idPacket, 0x02);
        byte[] p1 = BuildOggPagesForPacket(commentPacket, 0x00);
        byte[] all = new byte[p0.Length + p1.Length];
        Buffer.BlockCopy(p0, 0, all, 0, p0.Length);
        Buffer.BlockCopy(p1, 0, all, p0.Length, p1.Length);
        return all;
    }

    private static byte[] BuildSyntheticOgg(string title, string artist) =>
        BuildSyntheticOggComments($"TITLE={title}", $"ARTIST={artist}");

    private static byte[] BuildSyntheticFlac(string title, string artist, int leadingPictureBytes = 0)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("fLaC"));

        // Block 0: STREAMINFO (type 0, non-last, 34 bytes)
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(34);
        ms.Write(new byte[34]);

        if (leadingPictureBytes > 0)
        {
            // Block 1: PICTURE (type 6, non-last)
            ms.WriteByte(0x06);
            ms.WriteByte((byte)((leadingPictureBytes >> 16) & 0xFF));
            ms.WriteByte((byte)((leadingPictureBytes >> 8) & 0xFF));
            ms.WriteByte((byte)(leadingPictureBytes & 0xFF));
            ms.Write(new byte[leadingPictureBytes]);
        }

        // Last Block: VORBIS_COMMENT (type 4, last = 0x84)
        byte[] vc = BuildVorbisCommentPayload("FlacTest", $"title={title}", $"artist={artist}");
        ms.WriteByte(0x84);
        ms.WriteByte((byte)((vc.Length >> 16) & 0xFF));
        ms.WriteByte((byte)((vc.Length >> 8) & 0xFF));
        ms.WriteByte((byte)(vc.Length & 0xFF));
        ms.Write(vc);
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticWavWithInfo(byte[] titleBytes, byte[] artistBytes, int leadingDataChunkBytes = 0)
    {
        using var infoBody = new MemoryStream();
        infoBody.Write(Encoding.ASCII.GetBytes("INFO"));

        void WriteInfoSub(string fourCc, byte[] raw)
        {
            byte[] valBytes = [.. raw, 0x00];
            infoBody.Write(Encoding.ASCII.GetBytes(fourCc));
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)valBytes.Length);
            infoBody.Write(len);
            infoBody.Write(valBytes);
            if ((valBytes.Length & 1) == 1) infoBody.WriteByte(0);
        }

        WriteInfoSub("INAM", titleBytes);
        WriteInfoSub("IART", artistBytes);
        byte[] listPayload = infoBody.ToArray();

        using var wav = new MemoryStream();
        int dataSectionLen = leadingDataChunkBytes > 0 ? 8 + leadingDataChunkBytes + (leadingDataChunkBytes & 1) : 0;
        int riffSize = 4 + dataSectionLen + 8 + listPayload.Length;

        wav.Write(Encoding.ASCII.GetBytes("RIFF"));
        Span<byte> u32 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)riffSize);
        wav.Write(u32);
        wav.Write(Encoding.ASCII.GetBytes("WAVE"));

        if (leadingDataChunkBytes > 0)
        {
            wav.Write(Encoding.ASCII.GetBytes("data"));
            BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)leadingDataChunkBytes);
            wav.Write(u32);
            wav.Write(new byte[leadingDataChunkBytes]);
            if ((leadingDataChunkBytes & 1) == 1) wav.WriteByte(0);
        }

        wav.Write(Encoding.ASCII.GetBytes("LIST"));
        BinaryPrimitives.WriteUInt32LittleEndian(u32, (uint)listPayload.Length);
        wav.Write(u32);
        wav.Write(listPayload);
        return wav.ToArray();
    }

    // ── Test Cases ──────────────────────────────────────────────────────────

    private static void TestId3v23Utf8()
    {
        byte[] mp3 = BuildId3v2(3,
            ("TIT2", 3, Encoding.UTF8.GetBytes("蔓生密林的回响\0")),
            ("TPE1", 3, Encoding.UTF8.GetBytes("Clark Aboud")));
        var meta = AudioTagReader.ReadFromBytes(mp3, ".mp3");
        AssertEqual("蔓生密林的回响", meta.Title, "ID3v2.3 UTF-8 Title");
        AssertEqual("Clark Aboud", meta.Artist, "ID3v2.3 UTF-8 Artist");
        AssertEqual("蔓生密林的回响 - Clark Aboud", meta.FormatDisplayTitle("fallback"), "Formatted Title");
    }

    private static void TestId3v23Utf16LeBom()
    {
        byte[] titleBytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("星辰与尖塔\0")];
        byte[] artistBytes = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("尖塔交响乐团")];
        byte[] mp3 = BuildId3v2(3, ("TIT2", 1, titleBytes), ("TPE1", 1, artistBytes));
        var meta = AudioTagReader.ReadFromBytes(mp3, ".mp3");
        AssertEqual("星辰与尖塔", meta.Title, "ID3v2.3 UTF-16 LE Title");
        AssertEqual("尖塔交响乐团", meta.Artist, "ID3v2.3 UTF-16 LE Artist");
    }

    private static void TestId3v23Utf16BeAndV24()
    {
        byte[] titleBe = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("永劫沙漏")];
        byte[] artistBe = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("Aeonglass Choir")];
        byte[] mp3Be = BuildId3v2(3, ("TIT2", 1, titleBe), ("TPE1", 1, artistBe));
        var metaBe = AudioTagReader.ReadFromBytes(mp3Be, ".mp3");
        AssertEqual("永劫沙漏", metaBe.Title, "ID3v2.3 UTF-16 BE Title");
        AssertEqual("Aeonglass Choir", metaBe.Artist, "ID3v2.3 UTF-16 BE Artist");

        byte[] mp3V24 = BuildId3v2(4,
            ("TIT2", 3, Encoding.UTF8.GetBytes("Glory Finale")),
            ("TPE1", 3, Encoding.UTF8.GetBytes("Spire Ensemble")));
        var metaV24 = AudioTagReader.ReadFromBytes(mp3V24, ".mp3");
        AssertEqual("Glory Finale", metaV24.Title, "ID3v2.4 UTF-8 Title");
        AssertEqual("Spire Ensemble", metaV24.Artist, "ID3v2.4 UTF-8 Artist");
    }

    private static void TestId3v1Fallback()
    {
        byte[] mp3 = new byte[256];
        int tail = mp3.Length - 128;
        Encoding.ASCII.GetBytes("TAG").CopyTo(mp3, tail);
        Encoding.Latin1.GetBytes("Exordium Classic").CopyTo(mp3, tail + 3);
        Encoding.Latin1.GetBytes("MegaCrit").CopyTo(mp3, tail + 33);

        var meta = AudioTagReader.ReadFromBytes(mp3, ".mp3");
        AssertEqual("Exordium Classic", meta.Title, "ID3v1 Title");
        AssertEqual("MegaCrit", meta.Artist, "ID3v1 Artist");
    }

    private static void TestOggVorbisComment()
    {
        byte[] ogg = BuildSyntheticOgg("底层船坞夜曲", "Underdocks Quartet");
        var meta = AudioTagReader.ReadFromBytes(ogg, ".ogg");
        AssertEqual("底层船坞夜曲", meta.Title, "Ogg Title");
        AssertEqual("Underdocks Quartet", meta.Artist, "Ogg Artist");
    }

    private static void TestFlacVorbisComment()
    {
        byte[] flac = BuildSyntheticFlac("帝王巨蟹之怒", "Hive Percussion");
        var meta = AudioTagReader.ReadFromBytes(flac, ".flac");
        AssertEqual("帝王巨蟹之怒", meta.Title, "FLAC Title");
        AssertEqual("Hive Percussion", meta.Artist, "FLAC Artist");
    }

    private static void TestWavRiffInfo()
    {
        byte[] wav = BuildSyntheticWavWithInfo(Encoding.UTF8.GetBytes("Campfire Rest"), Encoding.UTF8.GetBytes("Spire Acoustic"));
        var meta = AudioTagReader.ReadFromBytes(wav, ".wav");
        AssertEqual("Campfire Rest", meta.Title, "WAV Title");
        AssertEqual("Spire Acoustic", meta.Artist, "WAV Artist");
    }

    private static void TestWavTrailingInfoAfterLargeDataChunk()
    {
        // M3 regression: 700 KB PCM data chunk (larger than 512 KB cap) BEFORE trailing LIST/INFO!
        byte[] wav = BuildSyntheticWavWithInfo(
            Encoding.UTF8.GetBytes("尾部音轨标题"),
            Encoding.UTF8.GetBytes("WaveMaster"),
            leadingDataChunkBytes: 700 * 1024);

        var meta = AudioTagReader.ReadFromBytes(wav, ".wav");
        AssertEqual("尾部音轨标题", meta.Title, "WAV trailing INAM after 700KB data");
        AssertEqual("WaveMaster", meta.Artist, "WAV trailing IART after 700KB data");
    }

    private static void TestFlacAndId3v2AfterLargePicture()
    {
        // M3 regression: 700 KB FLAC PICTURE block before VORBIS_COMMENT
        byte[] flac = BuildSyntheticFlac("封面之后无损曲", "Lossless Ensemble", leadingPictureBytes: 700 * 1024);
        var flacMeta = AudioTagReader.ReadFromBytes(flac, ".flac");
        AssertEqual("封面之后无损曲", flacMeta.Title, "FLAC Title after 700KB PICTURE");
        AssertEqual("Lossless Ensemble", flacMeta.Artist, "FLAC Artist after 700KB PICTURE");

        // M3 regression: 700 KB ID3v2.3 APIC cover frame before TIT2/TPE1
        byte[] bigApic = new byte[700 * 1024];
        byte[] mp3 = BuildId3v2Raw(3, 0,
            ("APIC", 0, bigApic),
            ("TIT2", 0, [3, .. Encoding.UTF8.GetBytes("大图之后的曲名")]),
            ("TPE1", 0, [3, .. Encoding.UTF8.GetBytes("CoverSkipper")]));
        var id3Meta = AudioTagReader.ReadFromBytes(mp3, ".mp3");
        AssertEqual("大图之后的曲名", id3Meta.Title, "ID3v2.3 Title after 700KB APIC");
        AssertEqual("CoverSkipper", id3Meta.Artist, "ID3v2.3 Artist after 700KB APIC");
    }

    private static void TestVorbisOversizedPictureCommentBeforeTitle()
    {
        // M3 regression: 80 KB (> 64 KB MaxSingleFieldBytes) METADATA_BLOCK_PICTURE comment BEFORE TITLE/ARTIST
        string hugePicComment = "METADATA_BLOCK_PICTURE=" + new string('A', 80 * 1024);
        byte[] ogg = BuildSyntheticOggComments(hugePicComment, "TITLE=秘境回声", "ARTIST=SpireBand");
        var meta = AudioTagReader.ReadFromBytes(ogg, ".ogg");
        AssertEqual("秘境回声", meta.Title, "Ogg TITLE after >64KB METADATA_BLOCK_PICTURE");
        AssertEqual("SpireBand", meta.Artist, "Ogg ARTIST after >64KB METADATA_BLOCK_PICTURE");
    }

    private static void TestGbkChineseTagsAndEdgeCases()
    {
        // GBK (CP936) bytes for "尖塔唱片机" and "双子星"
        byte[] gbkTitle = [0xBC, 0xE2, 0xCB, 0xFE, 0xB3, 0xAA, 0xC6, 0xAC, 0xBB, 0xFA];
        byte[] gbkArtist = [0xCB, 0xAB, 0xD7, 0xD3, 0xD0, 0xC7];

        if (OperatingSystem.IsWindows())
        {
            // 1. ID3v2.3 enc=0 (commonly written in GBK by Chinese taggers)
            byte[] mp3Gbk = BuildId3v2(3, ("TIT2", 0, gbkTitle), ("TPE1", 0, gbkArtist));
            var mId3v2 = AudioTagReader.ReadFromBytes(mp3Gbk, ".mp3");
            AssertEqual("尖塔唱片机", mId3v2.Title, "ID3v2 enc=0 GBK Title");
            AssertEqual("双子星", mId3v2.Artist, "ID3v2 enc=0 GBK Artist");

            // 2. ID3v1 GBK
            byte[] id3v1 = new byte[256];
            int tail = id3v1.Length - 128;
            Encoding.ASCII.GetBytes("TAG").CopyTo(id3v1, tail);
            gbkTitle.CopyTo(id3v1, tail + 3);
            gbkArtist.CopyTo(id3v1, tail + 33);
            var mId3v1 = AudioTagReader.ReadFromBytes(id3v1, ".mp3");
            AssertEqual("尖塔唱片机", mId3v1.Title, "ID3v1 GBK Title");
            AssertEqual("双子星", mId3v1.Artist, "ID3v1 GBK Artist");

            // 3. WAV LIST/INFO GBK
            byte[] wavGbk = BuildSyntheticWavWithInfo(gbkTitle, gbkArtist);
            var mWav = AudioTagReader.ReadFromBytes(wavGbk, ".wav");
            AssertEqual("尖塔唱片机", mWav.Title, "WAV INFO GBK Title");
            AssertEqual("双子星", mWav.Artist, "WAV INFO GBK Artist");
        }

        // 4. UTF-16 LE with odd trailing byte and embedded BOM \uFEFF
        byte[] oddUtf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("\uFEFF尖塔夜曲"), 0xAA];
        byte[] mp3Odd = BuildId3v2(3, ("TIT2", 1, oddUtf16));
        var mOdd = AudioTagReader.ReadFromBytes(mp3Odd, ".mp3");
        AssertEqual("尖塔夜曲", mOdd.Title, "UTF-16 odd-length + BOM strip");

        // 5. ID3v2.3 compressed frame (flag 0x0080) skipped cleanly, next valid frame still read
        byte[] mp3Comp = BuildId3v2Raw(3, 0,
            ("TIT2", 0x0080, [0x00, 0x00, 0x00, 0x10, 0x78, 0x9C]),
            ("TPE1", 0x0000, [3, .. Encoding.UTF8.GetBytes("UncompressedArtist")]));
        var mComp = AudioTagReader.ReadFromBytes(mp3Comp, ".mp3");
        AssertEqual(null, mComp.Title, "Compressed TIT2 should be skipped");
        AssertEqual("UncompressedArtist", mComp.Artist, "Valid TPE1 after compressed frame still read");

        // 6. ID3v2.2 with header compression bit 0x40 rejected cleanly
        byte[] v22Compressed = [(byte)'I', (byte)'D', (byte)'3', 2, 0, 0x40, 0, 0, 0, 20, .. new byte[30]];
        var mV22 = AudioTagReader.ReadFromBytes(v22Compressed, ".mp3");
        AssertEqual(null, mV22.Title, "Compressed ID3v2.2 returns empty");

        // 7. Invalid synchsafe header (MSB 0x80 set) rejected cleanly
        byte[] badSync = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x80, 0, 0, 10, .. new byte[30]];
        var mSync = AudioTagReader.ReadFromBytes(badSync, ".mp3");
        AssertEqual(null, mSync.Title, "Invalid synchsafe header returns empty");
    }

    private static void TestCorruptAndFallback()
    {
        byte[] badId3 = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F, (byte)'T', (byte)'I', (byte)'T'];
        AssertEqual(null, AudioTagReader.ReadFromBytes(badId3, ".mp3").Title, "Corrupt ID3 Title");

        byte[] badFlac = [(byte)'f', (byte)'L', (byte)'a', (byte)'C', 0x84, 0xFF, 0xFF, 0xFF, 0x01];
        AssertEqual(null, AudioTagReader.ReadFromBytes(badFlac, ".flac").Title, "Corrupt FLAC Title");

        byte[] badOgg = [(byte)'O', (byte)'g', (byte)'g', (byte)'S', 0, 0, 0, 0, 0, 0];
        AssertEqual(null, AudioTagReader.ReadFromBytes(badOgg, ".ogg").Title, "Corrupt Ogg Title");

        AssertEqual(null, AudioTagReader.ReadFromBytes([], ".mp3").Title, "Empty bytes Title");

        string display = AudioTagReader.ReadDisplayTitle(@"G:\nonexistent\我的收藏BGM.mp3", out string? artist);
        AssertEqual("我的收藏BGM", display, "Missing file fallback display title");
        AssertEqual(null, artist, "Missing file fallback artist");
    }

    private static void TestAllVanillaTracks()
    {
        string[] liveEvents =
        [
            "event:/music/menu_update",
            "event:/temp/sfx/game_over",
            "event:/music/act1_a1_v1",
            "event:/music/act1_a2_v2",
            "event:/music/act1_b1_v1",
            "event:/music/act1_b2_v1",
            "event:/music/act1_b_boss_lagavulin_matriarch",
            "event:/music/act1_b_boss_soul_fysh",
            "event:/music/act1_b_boss_waterfall_giant",
            "event:/music/act1_boss_ceremonial_beast",
            "event:/music/act1_boss_the_kin",
            "event:/music/act1_boss_vantom",
            "event:/music/act2_a1_v2",
            "event:/music/act2_a2_v2",
            "event:/music/act2_boss_kaiser_crab",
            "event:/music/act2_boss_knowledge_demon",
            "event:/music/act2_boss_the_insatiable",
            "event:/music/act3_a1_v1",
            "event:/music/act3_a2_v1",
            "event:/music/act3_boss_aeonglass",
            "event:/music/act3_boss_queen",
            "event:/music/act3_boss_test_subject",
            "event:/music/byrdlett_evolution_music",
            "event:/music/event_wongos"
        ];

        AssertEqual(24, GameTrackCatalog.GetVanillaCatalog().Count, "Visible vanilla catalog should have exact 24 live v0.115.0 tracks (no duplicate aliases)");

        foreach (string ev in liveEvents)
        {
            string zh = GameTrackCatalog.ResolveGameTrackTitle(ev, isChinese: true);
            string en = GameTrackCatalog.ResolveGameTrackTitle(ev, isChinese: false);
            Assert(!string.IsNullOrWhiteSpace(zh) && !zh.Contains("event:/"), $"Title missing for {ev}: {zh}");
            AssertEqual(en, zh, $"Official English-only track must NOT be translated into Chinese for {ev}");
            Assert(!zh.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF), $"Unexpected unofficial CJK translation for {ev}: {zh}");

            string? scZh = GameTrackCatalog.ResolveTriggerScenario(ev, isChinese: true);
            string? scEn = GameTrackCatalog.ResolveTriggerScenario(ev, isChinese: false);
            Assert(!string.IsNullOrWhiteSpace(scZh), $"Trigger scenario ZH missing for {ev}");
            Assert(!string.IsNullOrWhiteSpace(scEn), $"Trigger scenario EN missing for {ev}");
        }

        // Legacy alias still resolves by lookup even though excluded from visible catalog
        AssertEqual("Main Menu", GameTrackCatalog.ResolveGameTrackTitle("event:/music/main_menu", isChinese: true), "Legacy alias lookup works");
    }

    private static void TestBossPhasesAndScenarioSearch()
    {
        // 1. Verify Boss & Act dynamic phase parameter formatting
        string? v1 = GameTrackCatalog.FormatPhaseParameterNote("vantom_progress", 1f, isChinese: true, out bool toastV1);
        string? v2 = GameTrackCatalog.FormatPhaseParameterNote("vantom_progress", 2f, isChinese: true, out bool toastV2);
        string? v3 = GameTrackCatalog.FormatPhaseParameterNote("vantom_progress", 3f, isChinese: true, out bool toastV3);
        Assert(toastV1 && toastV2 && toastV3 && v1!.Contains("墨") && v2!.Contains("墨水长枪") && v3!.Contains("肢解"),
            $"Vantom phase notes unexpected: {v1} | {v2} | {v3}");

        string? ts1 = GameTrackCatalog.FormatPhaseParameterNote("test_subject_progress", 1f, isChinese: true, out bool toastTs1);
        string? ts2 = GameTrackCatalog.FormatPhaseParameterNote("test_subject_progress", 2f, isChinese: true, out bool toastTs2);
        Assert(toastTs1 && toastTs2 && ts1!.Contains("假死") && ts2!.Contains("重生"),
            $"Test Subject phase notes unexpected: {ts1} | {ts2}");

        string? q1 = GameTrackCatalog.FormatPhaseParameterNote("queen_progress", 1f, isChinese: true, out bool toastQ1);
        string? q2 = GameTrackCatalog.FormatPhaseParameterNote("queen_progress", 2f, isChinese: true, out bool toastQ2);
        Assert(!toastQ1 && toastQ2 && q1 != null && q2!.Contains("激怒"),
            $"Queen phase notes unexpected: {q1} | {q2}");

        string? a1 = GameTrackCatalog.FormatPhaseParameterNote("aeonglass_progress", 1f, isChinese: true, out bool toastA1);
        Assert(!toastA1 && a1 != null, $"Aeonglass phase note unexpected: {a1}");

        string? e2 = GameTrackCatalog.FormatPhaseParameterNote("Progress", 8f, isChinese: true, out bool toastE2);
        Assert(toastE2 && e2!.Contains("精英战·二阶段"), $"Elite Phase 2 note unexpected: {e2}");

        // 2. Verify Chinese boss names search works on untranslated English catalog + Act Progress guard protects Boss tracks
        string tempRoot = CreateTempTestDir("boss-phases");
        try
        {
            var store = new JukeboxConfigStore(Path.Combine(tempRoot, "config.json"));
            store.Load(Path.Combine(tempRoot, "Music"));
            var ctrl = new JukeboxController(store, new FakeLocalAudioBackend(), new FakeGameAudioHost(), () => true);

            Assert(ctrl.FilterGameTracks("女王").Any(t => t.RawPath == "event:/music/act3_boss_queen"), "ZH search '女王' finds The Queen");
            Assert(ctrl.FilterGameTracks("永世沙漏").Any(t => t.RawPath == "event:/music/act3_boss_aeonglass"), "ZH search '永世沙漏' finds Aeonglass");
            Assert(ctrl.FilterGameTracks("墨灵").Any(t => t.RawPath == "event:/music/act1_boss_vantom"), "ZH search '墨灵' finds Vantom");
            Assert(ctrl.FilterGameTracks("实验体").Any(t => t.RawPath == "event:/music/act3_boss_test_subject"), "ZH search '实验体' finds Test Subject");

            int toastCount = 0;
            ToastDisplayData? lastToast = null;
            ctrl.ToastRequested += td => { toastCount++; lastToast = td; };

            ctrl.OnGameTrackStarted("event:/music/act1_boss_vantom", TrackSourceKind.GameFmod);
            AssertEqual(1, toastCount, "Initial boss track emits toast");

            // Act Progress update with mismatched expectedTrackRawPath MUST NOT overwrite Vantom's phase
            ctrl.OnGameTrackPhaseUpdated("Progress", 6f, expectedTrackRawPath: "event:/music/act1_a1_v1");
            AssertEqual(null, ctrl.CurrentGameTrack!.VariantNote, "Act Progress must not clobber Boss track");

            // Genuine Vantom phase transition emits updated toast (only once per distinct phase)
            ctrl.OnGameTrackPhaseUpdated("vantom_progress", 2f);
            AssertEqual(2, toastCount, "Vantom phase 2 emits toast");
            Assert(lastToast != null && lastToast.TitleLine.Contains("Vantom") && lastToast.TitleLine.Contains("墨水长枪"),
                $"Vantom phase 2 toast unexpected: {lastToast?.TitleLine}");

            // M2 regression: Ceremonial Beast P2 + ringing=1 -> ringing=0 restores P2 cleanly without duplicate P2 toast
            ctrl.OnGameTrackStarted("event:/music/act1_boss_ceremonial_beast", TrackSourceKind.GameFmod);
            int cbToastsStart = toastCount;
            ctrl.OnGameTrackPhaseUpdated("ceremonial_beast_progress", 1f);
            AssertEqual(cbToastsStart + 1, toastCount, "Ceremonial Beast P2 toasts once");
            ctrl.OnGameTrackPhaseUpdated("ringing", 1f);
            Assert(ctrl.CurrentGameTrack!.VariantNote!.Contains("阶段二") && ctrl.CurrentGameTrack.VariantNote.Contains("昏眩失真"),
                $"Aux ringing should compose with P2, got: {ctrl.CurrentGameTrack.VariantNote}");
            ctrl.OnGameTrackPhaseUpdated("ringing", 0f);
            Assert(ctrl.CurrentGameTrack.VariantNote!.Contains("阶段二") && !ctrl.CurrentGameTrack.VariantNote.Contains("昏眩"),
                $"Clearing ringing=0 must restore P2 note cleanly, got: {ctrl.CurrentGameTrack.VariantNote}");
            ctrl.OnGameTrackPhaseUpdated("ceremonial_beast_progress", 1f);
            AssertEqual(cbToastsStart + 1, toastCount, "Repeated Ceremonial Beast P2 must NOT spam toast");

            // M5 regression: Background game track start while Local Playlist is active must NOT fire ActiveTrackChanged
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);
            File.WriteAllBytes(Path.Combine(musicDir, "LocalSong.ogg"), BuildSyntheticOgg("Local Song", "Tester"));
            ctrl.ScanLocalFolders();
            Assert(ctrl.PlayLocalIndex(0), "Play local song");
            int activeEvents = 0;
            ctrl.ActiveTrackChanged += _ => activeEvents++;
            ctrl.OnGameTrackStarted("event:/music/act3_boss_queen", TrackSourceKind.GameFmod);
            AssertEqual(0, activeEvents, "Background game BGM switch during Local playback must not hijack ActiveTrackChanged");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestUnknownTrackBeautify()
    {
        AssertEqual("Crimson Spire Boss",
            GameTrackCatalog.ResolveGameTrackTitle("event:/music/crimson_spire_boss", isChinese: false),
            "Custom FMOD beautify");

        string modRes = GameTrackCatalog.ResolveGameTrackTitle("res://ActsFromThePast/bgm/exordium_theme_1.ogg", isChinese: true);
        Assert(modRes.Contains("Acts From The Past") && modRes.Contains("Exordium Theme 1"),
            $"Mod resource beautify unexpected: '{modRes}'");
    }

    private static void TestToastFormatting()
    {
        string longLocal = @"D:\Games\MusicCollection\Soundtracks\SlayTheSpire2\CustomBossMix\01_Final_Ascension_Theme.flac";
        string truncated = GameTrackCatalog.FormatPathForDisplay(longLocal, maxChars: 54);
        Assert(truncated.Length <= 54, $"Truncated path too long ({truncated.Length}): {truncated}");
        Assert(truncated.StartsWith(@"D:\"), $"Truncated path lost drive prefix: {truncated}");
        Assert(truncated.EndsWith("01_Final_Ascension_Theme.flac"), $"Truncated path lost filename: {truncated}");
        Assert(truncated.Contains("..."), $"Truncated path missing ellipsis: {truncated}");

        var track = new JukeboxTrackInfo(
            TrackId: JukeboxConfigStore.NormalizeTrackKey(longLocal),
            DisplayTitle: "终焉飞升 - Spire Band",
            RawPath: longLocal,
            SourceKind: TrackSourceKind.LocalFile);

        var toastZh = GameTrackCatalog.BuildToastData(track, isChinese: true, durationSeconds: 5f, maxPathChars: 54);
        AssertEqual("♪ 终焉飞升 - Spire Band", toastZh.TitleLine, "Toast Line 1 ZH");
        Assert(toastZh.PathLine.StartsWith("[本地音乐] "), $"Toast Line 2 ZH tag wrong: {toastZh.PathLine}");
        AssertEqual(longLocal, toastZh.FullPath, "Toast FullPath preserved");

        var gameTrack = new JukeboxTrackInfo(
            TrackId: "event:/music/act1_boss_vantom",
            DisplayTitle: "Act 1 Boss — Vantom",
            RawPath: "event:/music/act1_boss_vantom",
            SourceKind: TrackSourceKind.GameFmod);
        var toastEn = GameTrackCatalog.BuildToastData(gameTrack, isChinese: false, durationSeconds: 6f);
        AssertEqual("♪ Act 1 Boss — Vantom", toastEn.TitleLine, "Toast Line 1 EN");
        AssertEqual("[Game BGM] event:/music/act1_boss_vantom", toastEn.PathLine, "Toast Line 2 EN");
    }

    private static void TestConfigPersistenceAndNormalization()
    {
        string tempRoot = CreateTempTestDir("config-store");
        try
        {
            string cfgPath = Path.Combine(tempRoot, "config.json");
            var store = new JukeboxConfigStore(cfgPath);
            store.Load(Path.Combine(tempRoot, "Music"));

            string k1 = JukeboxConfigStore.NormalizeTrackKey(@"D:\Music\Sub\\Song.MP3");
            string k2 = JukeboxConfigStore.NormalizeTrackKey(@"d:/music/sub/song.mp3");
            AssertEqual(k1, k2, "Windows slash & case normalization");

            AssertNear(1.0f, store.GetTrackVolume(k1), 0.0001f, "Default track volume");
            AssertNear(0.0f, store.SetTrackVolume("event:/music/a", -0.8f), 0.0001f, "Clamp low");
            AssertNear(1.5f, store.SetTrackVolume("event:/music/b", 2.9f), 0.0001f, "Clamp high");
            AssertNear(1.0f, store.SetTrackVolume("event:/music/c", float.NaN), 0.0001f, "Clamp NaN");
            AssertNear(0.65f, store.SetTrackVolume(@"D:\Music\Sub\Song.MP3", 0.65f), 0.0001f, "Custom 65%");
            Assert(store.HasCustomTrackVolume(@"d:/music/sub/song.mp3"), "Normalized custom hit");

            store.Data.Corner = CornerAnchor.TopRight;
            store.Data.ToastDurationSeconds = 7.5f;
            store.Data.LoopMode = LoopMode.Shuffle;
            store.AddMusicFolder(Path.Combine(tempRoot, "ExtraMusic"));
            Assert(store.Save(), "Config Save returned true");

            var reloaded = new JukeboxConfigStore(cfgPath);
            reloaded.Load(Path.Combine(tempRoot, "Music"));
            AssertEqual(CornerAnchor.TopRight, reloaded.Data.Corner, "Reloaded corner");
            AssertNear(7.5f, reloaded.Data.ToastDurationSeconds, 0.001f, "Reloaded toast duration");
            AssertEqual(LoopMode.Shuffle, reloaded.Data.LoopMode, "Reloaded loop mode");
            AssertNear(0.65f, reloaded.GetTrackVolume(@"d:/music/sub/song.mp3"), 0.0001f, "Reloaded normalized track vol");
            AssertNear(0.0f, reloaded.GetTrackVolume("event:/music/a"), 0.0001f, "Reloaded 0%");
            AssertNear(1.5f, reloaded.GetTrackVolume("event:/music/b"), 0.0001f, "Reloaded 150%");

            reloaded.SetTrackVolume(@"d:/music/sub/song.mp3", 1.0f);
            Assert(!reloaded.HasCustomTrackVolume(@"D:\Music\Sub\Song.MP3"), "Reset to 1.0 clears custom entry");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestCorruptConfigRecovery()
    {
        string tempRoot = CreateTempTestDir("config-corrupt");
        try
        {
            string cfgPath = Path.Combine(tempRoot, "config.json");
            File.WriteAllText(cfgPath, "{ broken json !!!");
            bool warned = false;
            var store = new JukeboxConfigStore(cfgPath, _ => warned = true);
            store.Load(Path.Combine(tempRoot, "Music"));
            Assert(warned, "Expected warning on corrupt JSON");
            AssertEqual(CornerAnchor.BottomLeft, store.Data.Corner, "Fallback default corner");
            Assert(Directory.GetFiles(tempRoot, "config.json.corrupt.*.bak").Length == 1,
                "M1: Corrupt config.json must be backed up before reset");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestAsciiPathBridge()
    {
        string tempRoot = CreateTempTestDir("ascii-bridge");
        try
        {
            string cacheDir = Path.Combine(tempRoot, "ascii_cache");
            string asciiFile = Path.Combine(tempRoot, "spire_track_01.ogg");
            File.WriteAllBytes(asciiFile, BuildSyntheticOgg("ASCII Song", "Tester"));

            var resAscii = AsciiPathBridge.EnsureAsciiSafePath(asciiFile, cacheDir, out string? err1);
            AssertEqual(null, err1, "ASCII passthrough error");
            Assert(resAscii != null && !resAscii.UsedBridge && resAscii.SafePath == asciiFile, "ASCII direct passthrough");

            string cjkDir = Path.Combine(tempRoot, "我的尖塔歌单");
            Directory.CreateDirectory(cjkDir);
            string cjkFile = Path.Combine(cjkDir, "第一幕_蔓生密林.flac");
            byte[] payload = BuildSyntheticFlac("蔓生密林", "尖塔乐团");
            File.WriteAllBytes(cjkFile, payload);

            var resCjk = AsciiPathBridge.EnsureAsciiSafePath(cjkFile, cacheDir, out string? err2);
            AssertEqual(null, err2, "CJK bridge error");
            Assert(resCjk != null && resCjk.UsedBridge, "CJK must use bridge");
            Assert(AsciiPathBridge.IsPureAscii(resCjk!.SafePath), $"SafePath must be pure ASCII: {resCjk.SafePath}");
            Assert(resCjk.SafePath.EndsWith(".flac", StringComparison.OrdinalIgnoreCase), "Preserves extension");
            Assert(payload.SequenceEqual(File.ReadAllBytes(resCjk.SafePath)), "Bridged bytes match source");
            if (OperatingSystem.IsWindows())
            {
                Assert(resCjk.IsHardLink && !resCjk.IsTemporaryCopy, "Same-volume Windows bridge should use 0-byte hardlink");
            }
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestAsciiPathBridgeReadOnlyAndCleanup()
    {
        string tempRoot = CreateTempTestDir("ascii-readonly");
        try
        {
            string cacheDir = Path.Combine(tempRoot, "ascii_cache");
            string cjkDir = Path.Combine(tempRoot, "只读收藏集");
            Directory.CreateDirectory(cjkDir);
            string roFile = Path.Combine(cjkDir, "只读测试曲目.flac");
            byte[] payload1 = BuildSyntheticFlac("只读曲一", "Tester");
            File.WriteAllBytes(roFile, payload1);
            File.SetAttributes(roFile, File.GetAttributes(roFile) | FileAttributes.ReadOnly);

            try
            {
                // 1st bridge on ReadOnly source
                var r1 = AsciiPathBridge.EnsureAsciiSafePath(roFile, cacheDir, out string? e1);
                AssertEqual(null, e1, "1st ReadOnly bridge error");
                Assert(r1 != null && AsciiPathBridge.IsPureAscii(r1.SafePath), "1st ReadOnly bridge pure ASCII");

                // 2nd bridge on same ReadOnly source must succeed cleanly without crash!
                var r2 = AsciiPathBridge.EnsureAsciiSafePath(roFile, cacheDir, out string? e2);
                AssertEqual(null, e2, "2nd ReadOnly bridge error");
                Assert(r2 != null && r2.SafePath == r1!.SafePath, "2nd ReadOnly bridge deterministic reuse");
                Assert((File.GetAttributes(roFile) & FileAttributes.ReadOnly) != 0, "Source ReadOnly attribute MUST stay intact!");

                // Simulate source updated while remaining ReadOnly -> new versioned hard link works without failing on old RO link!
                File.SetAttributes(roFile, File.GetAttributes(roFile) & ~FileAttributes.ReadOnly);
                byte[] payload2 = BuildSyntheticFlac("只读曲二更新版", "Tester2");
                File.WriteAllBytes(roFile, payload2);
                File.SetLastWriteTimeUtc(roFile, DateTime.UtcNow.AddSeconds(10));
                File.SetAttributes(roFile, File.GetAttributes(roFile) | FileAttributes.ReadOnly);

                var r3 = AsciiPathBridge.EnsureAsciiSafePath(roFile, cacheDir, out string? e3);
                AssertEqual(null, e3, "Modified ReadOnly bridge error");
                Assert(r3 != null && payload2.SequenceEqual(File.ReadAllBytes(r3.SafePath)), "Modified ReadOnly bytes updated");
                Assert((File.GetAttributes(roFile) & FileAttributes.ReadOnly) != 0, "Source ReadOnly STILL intact!");

                // Verify TryDeleteTempCopy safely deletes ReadOnly cp_* copy while refusing to delete hl_* hardlink!
                Directory.CreateDirectory(cacheDir);
                string fakeCp = Path.Combine(cacheDir, "cp_deadbeef00112233.mp3");
                File.WriteAllBytes(fakeCp, [1, 2, 3]);
                File.SetAttributes(fakeCp, File.GetAttributes(fakeCp) | FileAttributes.ReadOnly);
                AsciiPathBridge.TryDeleteTempCopy(fakeCp);
                Assert(!File.Exists(fakeCp), "TryDeleteTempCopy must clear ReadOnly and delete cp_* copy");

                if (r3!.IsHardLink)
                {
                    AsciiPathBridge.TryDeleteTempCopy(r3.SafePath);
                    Assert(File.Exists(r3.SafePath), "TryDeleteTempCopy must NOT delete hl_* hardlink");
                }
            }
            finally
            {
                // Clear ReadOnly so temp dir cleanup succeeds
                foreach (string f in Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
            }
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestAsciiCacheDirResolution()
    {
        string nonAsciiPreferred = @"C:\Users\中文用户名\AppData\Roaming\SlayTheSpire2\SpireJukebox\ascii_cache";
        string asciiFallback = @"G:\omp works\.tmp\spirejukebox-build\ascii_cache";
        AssertEqual(asciiFallback, AsciiPathBridge.ResolveAsciiCacheDirectory(nonAsciiPreferred, null, asciiFallback),
            "Should choose pure-ASCII fallback");
        AssertEqual(null, AsciiPathBridge.ResolveAsciiCacheDirectory(nonAsciiPreferred, @"D:\中文备选\cache"),
            "Should return null when all candidates are non-ASCII");
    }

    private static void TestControllerScanAndFilter()
    {
        string tempRoot = CreateTempTestDir("ctrl-scan");
        try
        {
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);

            File.WriteAllBytes(Path.Combine(musicDir, "01_overgrowth.mp3"),
                BuildId3v2(3, ("TIT2", 3, Encoding.UTF8.GetBytes("森林序曲")), ("TPE1", 3, Encoding.UTF8.GetBytes("Alpha"))));
            File.WriteAllBytes(Path.Combine(musicDir, "02_underdocks.ogg"), BuildSyntheticOgg("船坞狂想", "Beta"));
            File.WriteAllBytes(Path.Combine(musicDir, "03_hive.flac"), BuildSyntheticFlac("巢穴共振", "Gamma"));
            File.WriteAllText(Path.Combine(musicDir, "readme.txt"), "not audio");

            var store = new JukeboxConfigStore(Path.Combine(tempRoot, "config.json"));
            store.Load(musicDir);
            var ctrl = new JukeboxController(store, new FakeLocalAudioBackend(), new FakeGameAudioHost(), () => true);

            AssertEqual(3, ctrl.ScanLocalFolders(), "Should discover 3 audio files");
            AssertEqual("森林序曲 - Alpha", ctrl.LocalTracks[0].DisplayTitle, "MP3 title");
            AssertEqual(1, ctrl.FilterLocalTracks("beta").Count, "Filter by artist");
            AssertEqual(1, ctrl.FilterLocalTracks("巢穴").Count, "Filter by CJK title");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestLocalVolumeMathNoDoubleMaster()
    {
        // M1 regression: FMOD multiplies Master * Bgm * TrackMult; Godot Master bus already scales Master -> only Bgm * TrackMult!
        AssertNear(0.5f, LocalVolumeMath.ComputeFmodLinear(masterVol: 0.5f, bgmVol: 0.8f, trackMult: 1.25f), 0.0001f, "FMOD linear = 0.5 * 0.8 * 1.25");
        AssertNear(1.0f, LocalVolumeMath.ComputeGodotFallbackLinear(bgmVol: 0.8f, trackMult: 1.25f), 0.0001f, "Godot fallback = 0.8 * 1.25 (NO Master)");
        AssertNear(1.5f, LocalVolumeMath.ComputeGodotFallbackLinear(bgmVol: 1.2f, trackMult: 1.5f), 0.0001f, "Godot fallback clamped at 1.5");
        AssertNear(0.0f, LocalVolumeMath.ComputeFmodLinear(float.NaN, 0.8f, 1.0f), 0.0001f, "NaN sanitized to 0");
    }

    private static void TestShortPlayCircuitBreaker()
    {
        string tempRoot = CreateTempTestDir("ctrl-breaker");
        try
        {
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);
            for (int i = 0; i < 3; i++)
                File.WriteAllBytes(Path.Combine(musicDir, $"bad{i}.ogg"), BuildSyntheticOgg($"Bad {i}", "Corrupt"));

            var store = new JukeboxConfigStore(Path.Combine(tempRoot, "config.json"));
            store.Load(musicDir);
            var backend = new FakeLocalAudioBackend();
            var host = new FakeGameAudioHost { SettingsBgmVol = 0.8f, SettingsMasterVol = 1.0f };
            DateTimeOffset clock = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            int toastCount = 0;

            var ctrl = new JukeboxController(store, backend, host, () => true, utcNowProvider: () => clock);
            ctrl.ToastRequested += _ => toastCount++;
            ctrl.ScanLocalFolders();

            Assert(ctrl.PlayLocalIndex(0), "Play track 0");
            AssertEqual(1, toastCount, "Toast 1");

            // Track 0 ends in 0.8s (< 1.5s) -> auto-advances to track 1 (short count = 1)
            clock = clock.AddSeconds(0.8);
            backend.SimulateTrackEnd();
            ctrl.Tick();
            AssertEqual(1, ctrl.ConsecutiveShortEnds, "Short count = 1");
            AssertEqual(1, ctrl.CurrentLocalIndex, "Advanced to track 1");

            // Track 1 ends in 0.7s -> auto-advances to track 2 (short count = 2)
            clock = clock.AddSeconds(0.7);
            backend.SimulateTrackEnd();
            ctrl.Tick();
            AssertEqual(2, ctrl.ConsecutiveShortEnds, "Short count = 2");
            AssertEqual(2, ctrl.CurrentLocalIndex, "Advanced to track 2");

            int playCountBeforeTrip = backend.PlayCount;
            int toastsBeforeTrip = toastCount;

            // Track 2 ends in 0.5s -> 3rd consecutive short end TRIPS CIRCUIT BREAKER!
            clock = clock.AddSeconds(0.5);
            backend.SimulateTrackEnd();
            ctrl.Tick();
            AssertEqual(3, ctrl.ConsecutiveShortEnds, "Circuit breaker tripped at 3");
            Assert(!backend.IsPlaying, "Local playback halted by circuit breaker");
            AssertEqual(playCountBeforeTrip, backend.PlayCount, "No further PlayFile after breaker trip");
            AssertEqual(toastsBeforeTrip, toastCount, "No extra Toast spam after breaker trip");
            Assert(!string.IsNullOrWhiteSpace(ctrl.LastError), "Circuit breaker sets clear LastError");
            AssertNear(0.8f, host.LastAppliedGameBgmVol, 0.001f, "Game BGM restored after breaker trip");

            // Normal manual play resets breaker; track lasting >= 2s keeps ConsecutiveShortEnds == 0
            Assert(ctrl.PlayLocalIndex(0), "Manual play resets breaker");
            AssertEqual(0, ctrl.ConsecutiveShortEnds, "Breaker reset on manual play");
            clock = clock.AddSeconds(3.0);
            backend.SimulateTrackEnd();
            ctrl.Tick();
            AssertEqual(0, ctrl.ConsecutiveShortEnds, "Normal duration (>=1.5s) keeps short count at 0");
            AssertEqual(1, ctrl.CurrentLocalIndex, "Normal auto-advance succeeded");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestControllerMuteRestoreAndLiveVolumes()
    {
        string tempRoot = CreateTempTestDir("ctrl-m2");
        try
        {
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);
            string songA = Path.Combine(musicDir, "song_a.ogg");
            File.WriteAllBytes(songA, BuildSyntheticOgg("Local Alpha", "BandA"));

            var store = new JukeboxConfigStore(Path.Combine(tempRoot, "config.json"));
            store.Load(musicDir);
            var backend = new FakeLocalAudioBackend();
            var host = new FakeGameAudioHost { SettingsBgmVol = 0.8f, SettingsMasterVol = 0.9f };
            var ctrl = new JukeboxController(store, backend, host, () => true);
            ctrl.ScanLocalFolders();

            ctrl.SetTrackVolume("event:/music/act1_a1_v1", 0.5f);
            ctrl.SetTrackVolume(songA, 1.25f);

            // 1. Game track starts -> applied 0.8 * 0.5 = 0.4
            ctrl.OnGameTrackStarted("event:/music/act1_a1_v1", TrackSourceKind.GameFmod);
            AssertNear(0.4f, host.LastAppliedGameBgmVol, 0.001f, "Game BGM = 0.8 * 0.5");

            // 2. Switch to local -> muted game BGM (0.0), local gets exact (master=0.9, bgm=0.8, track=1.25)
            ctrl.SwitchMode(PlaybackMode.LocalPlaylist, autoPlayLocalIfAvailable: true);
            AssertNear(0.0f, host.LastAppliedGameBgmVol, 0.0001f, "Game BGM muted");
            Assert(host.ModAudioMuted, "ModAudio muted");
            AssertNear(0.9f, backend.LastMaster, 0.0001f, "Local master factor");
            AssertNear(0.8f, backend.LastBgm, 0.0001f, "Local bgm factor");
            AssertNear(1.25f, backend.LastTrackMult, 0.0001f, "Local trackMult factor");

            // 3. M2 Regression: Live hook arrives BEFORE SettingsSave updates (SettingsSave still stale 0.8 / 0.9)!
            float hookedBgm = ctrl.ComputeEffectiveGameBgmVolumeForHook(0.3f);
            AssertNear(0.0f, hookedBgm, 0.0001f, "Hook keeps FMOD game BGM muted while local active");
            AssertNear(0.3f, backend.LastBgm, 0.0001f, "Local backend got LIVE bgm=0.3 (not stale SettingsSave 0.8!)");
            AssertNear(0.3f, host.LastModAudioRawBgm, 0.0001f, "ModAudio host got LIVE rawBgm=0.3");

            ctrl.OnMasterVolumeChanged(0.4f);
            AssertNear(0.4f, backend.LastMaster, 0.0001f, "Local backend got LIVE master=0.4 (not stale SettingsSave 0.9!)");

            // 4. M2 Regression: BaseLib.ModAudio.UpdateVolumes Postfix re-asserts mute when local active
            host.ModAudioMuted = false; // pretend BaseLib overwrote VolumeDb
            ctrl.OnExternalModAudioVolumesUpdated();
            Assert(host.ModAudioMuted, "OnExternalModAudioVolumesUpdated must re-mute ModAudio while local active");

            // 5. Switch back to GameBgm -> restores 0.8 * 0.5 = 0.4, then OnGameTrackStopped resets bus to 100% (0.8)!
            ctrl.SwitchMode(PlaybackMode.GameBgm);
            Assert(!backend.IsPlaying, "Local stopped");
            AssertNear(0.4f, host.LastAppliedGameBgmVol, 0.001f, "Restored game track 0.4");
            Assert(!host.ModAudioMuted, "ModAudio unmuted");

            ctrl.OnGameTrackStopped();
            AssertNear(0.8f, host.LastAppliedGameBgmVol, 0.001f, "M2: OnGameTrackStopped resets FMOD BGM bus to 100% baseline (0.8)");
            AssertNear(1.0f, host.LastModAudioMult, 0.001f, "M2: OnGameTrackStopped resets ModAudio mult to 1.0");
            AssertNear(0.8f, host.SettingsBgmVol, 0.0001f, "SettingsSave.VolumeBgm never mutated");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void TestControllerLoopModesAndFailureSafety()
    {
        string tempRoot = CreateTempTestDir("ctrl-loop");
        try
        {
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);
            for (int i = 0; i < 3; i++)
                File.WriteAllBytes(Path.Combine(musicDir, $"t{i}.ogg"), BuildSyntheticOgg($"Track {i}", "Tester"));

            var store = new JukeboxConfigStore(Path.Combine(tempRoot, "config.json"));
            store.Load(musicDir);
            var backend = new FakeLocalAudioBackend();
            var host = new FakeGameAudioHost();
            DateTimeOffset clock = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var ctrl = new JukeboxController(store, backend, host, () => false, new Random(42), utcNowProvider: () => clock);
            ctrl.ScanLocalFolders();

            Assert(ctrl.PlayLocalIndex(0), "Play 0");
            ctrl.PlayNextLocal();
            AssertEqual(1, ctrl.CurrentLocalIndex, "RepeatAll -> 1");
            ctrl.PlayNextLocal();
            AssertEqual(2, ctrl.CurrentLocalIndex, "RepeatAll -> 2");
            ctrl.PlayNextLocal();
            AssertEqual(0, ctrl.CurrentLocalIndex, "RepeatAll wrap -> 0");
            ctrl.PlayPreviousLocal();
            AssertEqual(2, ctrl.CurrentLocalIndex, "RepeatAll Prev wrap -> 2");

            // Minor regression: failing PlayFile must NOT overwrite CurrentLocalIndex or LastLocalTrack
            string prevSaved = ctrl.Config.LastLocalTrack ?? "";
            backend.ForceFailNext = true;
            Assert(!ctrl.PlayLocalIndex(1), "PlayLocalIndex(1) should fail when backend rejects");
            AssertEqual(2, ctrl.CurrentLocalIndex, "Failed play preserves previous CurrentLocalIndex");
            AssertEqual(prevSaved, ctrl.Config.LastLocalTrack ?? "", "Failed play preserves LastLocalTrack");

            // RepeatOne auto-end (after >= 2s) replays index 2
            AssertEqual(LoopMode.RepeatOne, ctrl.CycleLoopMode(), "Cycle to RepeatOne");
            Assert(ctrl.PlayLocalIndex(2), "Restart index 2");
            clock = clock.AddSeconds(5.0);
            backend.SimulateTrackEnd();
            ctrl.Tick();
            AssertEqual(2, ctrl.CurrentLocalIndex, "RepeatOne replays 2");

            // Shuffle Next & Prev history
            AssertEqual(LoopMode.Shuffle, ctrl.CycleLoopMode(), "Cycle to Shuffle");
            ctrl.PlayNextLocal();
            Assert(ctrl.CurrentLocalIndex != 2, "Shuffle avoids immediate repeat");
            ctrl.PlayPreviousLocal();
            AssertEqual(2, ctrl.CurrentLocalIndex, "Shuffle Prev restores prior track");
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static string CreateTempTestDir(string suffix)
    {
        string path = Path.Combine(@"G:\omp works\.tmp\spirejukebox-build\test-runs", $"{suffix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    // ── Test Doubles ────────────────────────────────────────────────────────

    private sealed class FakeLocalAudioBackend : ILocalAudioBackend
    {
        private bool _endedFlag;
        public string ActiveEngineName => "FakeFMOD";
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public bool ForceFailNext { get; set; }
        public int PlayCount { get; private set; }
        public string? LastPlayedPath { get; private set; }
        public float LastMaster { get; private set; }
        public float LastBgm { get; private set; }
        public float LastTrackMult { get; private set; }

        public bool PlayFile(string filePath, float masterVol, float bgmVol, float trackMult, out string? error)
        {
            if (ForceFailNext)
            {
                ForceFailNext = false;
                error = "Simulated decode error";
                return false;
            }

            error = null;
            PlayCount++;
            LastPlayedPath = filePath;
            LastMaster = masterVol;
            LastBgm = bgmVol;
            LastTrackMult = trackMult;
            IsPlaying = true;
            IsPaused = false;
            _endedFlag = false;
            return true;
        }

        public void Stop()
        {
            IsPlaying = false;
            IsPaused = false;
            _endedFlag = false;
        }

        public void SetPaused(bool paused)
        {
            if (IsPlaying)
                IsPaused = paused;
        }

        public void SetVolumeFactors(float masterVol, float bgmVol, float trackMult)
        {
            LastMaster = masterVol;
            LastBgm = bgmVol;
            LastTrackMult = trackMult;
        }

        public void SimulateTrackEnd() => _endedFlag = true;

        public bool PollTrackEnded()
        {
            if (_endedFlag && IsPlaying && !IsPaused)
            {
                _endedFlag = false;
                IsPlaying = false;
                return true;
            }
            return false;
        }
    }

    private sealed class FakeGameAudioHost : IGameAudioHost
    {
        public float SettingsBgmVol { get; set; } = 0.8f;
        public float SettingsMasterVol { get; set; } = 1.0f;
        public float LastAppliedGameBgmVol { get; private set; } = -1f;
        public bool ModAudioMuted { get; set; }
        public float LastModAudioMult { get; private set; } = 1f;
        public float LastModAudioRawBgm { get; private set; } = 0.8f;

        public float GetSettingsBgmVolume() => SettingsBgmVol;
        public float GetSettingsMasterVolume() => SettingsMasterVol;

        public void ApplyEffectiveGameBgmVolume(float effectiveVolume)
        {
            LastAppliedGameBgmVol = effectiveVolume;
        }

        public void MuteOrScaleModAudio(bool muted, float trackMultiplier, float rawBgmVolume)
        {
            ModAudioMuted = muted;
            LastModAudioMult = trackMultiplier;
            LastModAudioRawBgm = rawBgmVolume;
        }
    }

    private static void TestFavoritesAndExternalLinks()
    {
        // 1. Strict https-only URL validation (blocks file://, javascript:, http://, control chars)
        AssertEqual("https://clarkaboudmusic.bandcamp.com/",
            GameTrackCatalog.TrySanitizeExternalUrl("  https://clarkaboudmusic.bandcamp.com/  "),
            "Valid https URL accepted");
        Assert(GameTrackCatalog.TrySanitizeExternalUrl("http://example.com/song") == null, "Plain http rejected");
        Assert(GameTrackCatalog.TrySanitizeExternalUrl("file:///C:/Windows/calc.exe") == null, "file:// rejected");
        Assert(GameTrackCatalog.TrySanitizeExternalUrl("javascript:alert(1)") == null, "javascript: rejected");
        Assert(GameTrackCatalog.TrySanitizeExternalUrl("https://example.com/\nfoo") == null, "Control char rejected");
        Assert(GameTrackCatalog.TrySanitizeExternalUrl("https://clarkaboudmusic.bandcamp.com@evil.example/") == null, "UserInfo phishing URL rejected");

        // 2. Favorites & custom TrackLinks round-trip persistence + cross-source FilterAllFavoriteTracks
        string tempRoot = CreateTempTestDir("fav-links");
        try
        {
            string musicDir = Path.Combine(tempRoot, "Music");
            Directory.CreateDirectory(musicDir);
            string songPath = Path.Combine(musicDir, "MyFavSong.ogg");
            File.WriteAllBytes(songPath, BuildSyntheticOgg("My Fav Song", "Tester"));

            string cfgPath = Path.Combine(tempRoot, "config.json");
            var store = new JukeboxConfigStore(cfgPath);
            store.Load(musicDir);

            var localBackend = new FakeLocalAudioBackend();
            var gameHost = new FakeGameAudioHost();
            var ctrl = new JukeboxController(store, localBackend, gameHost, () => true);
            ctrl.ScanLocalFolders();

            string localId = ctrl.LocalTracks[0].TrackId;
            string gameId = JukeboxConfigStore.NormalizeTrackKey("event:/music/act3_boss_aeonglass");

            Assert(ctrl.ToggleFavorite(localId), "First toggle favorites local track");
            Assert(ctrl.ToggleFavorite(gameId), "First toggle favorites game track");
            Assert(ctrl.IsFavorite(localId) && ctrl.IsFavorite(gameId), "Both tracks marked favorite");
            AssertEqual(2, store.GetFavoriteCount(), "Favorite count == 2");

            var allFavs = ctrl.FilterAllFavoriteTracks(null);
            AssertEqual(2, allFavs.Count, "FilterAllFavoriteTracks returns both local and game favorites");
            var searchFav = ctrl.FilterAllFavoriteTracks("Aeonglass");
            AssertEqual(1, searchFav.Count, "FilterAllFavoriteTracks search filters accurately");
            AssertEqual("Act 3 Boss — Aeonglass", searchFav[0].DisplayTitle, "Official untranslated English title preserved in favorites");

            // Official fallback link for StS2 vanilla GameFmod -> Clark Aboud Bandcamp
            TrackExternalLink? gameLink = ctrl.ResolveExternalLink(searchFav[0]);
            Assert(gameLink != null && gameLink.Url == GameTrackCatalog.OfficialComposerBandcampUrl && !gameLink.IsExactTrackLink,
                $"GameFmod fallback link unexpected: {gameLink?.Url}");

            // Local track has no link until user sets valid https link
            Assert(ctrl.ResolveExternalLink(ctrl.LocalTracks[0]) == null, "Local track has no default external link");
            Assert(!store.SetCustomTrackLink(localId, "file:///evil.exe"), "Custom non-https link rejected");
            Assert(store.SetCustomTrackLink(localId, "https://store.steampowered.com/app/2868840/"), "Custom https link accepted");
            TrackExternalLink? localLink = ctrl.ResolveExternalLink(ctrl.LocalTracks[0]);
            Assert(localLink != null && localLink.IsExactTrackLink && localLink.Url.StartsWith("https://store.steampowered.com/"),
                $"Custom local link resolution failed: {localLink?.Url}");

            // Reload from disk verifies JSON persistence + sanitization
            var reloaded = new JukeboxConfigStore(cfgPath);
            reloaded.Load(musicDir);
            AssertEqual(2, reloaded.GetFavoriteCount(), "Reloaded favorite count preserved");
            Assert(reloaded.IsFavorite(localId) && reloaded.IsFavorite(gameId), "Reloaded favorite keys preserved");
            Assert(reloaded.GetCustomTrackLink(localId)?.StartsWith("https://store.steampowered.com/") == true, "Reloaded custom link preserved");

            // M4 regression: Orphan persisted favorite (e.g., removed mod BGM) still surfaces in FilterAllFavoriteTracks so user can unfavorite
            Assert(reloaded.ToggleFavorite("res://RemovedMod/bgm/hidden_theme.ogg"), "Add orphan mod favorite");
            var ctrl2 = new JukeboxController(reloaded, new FakeLocalAudioBackend(), new FakeGameAudioHost(), () => true);
            var favsWithOrphan = ctrl2.FilterAllFavoriteTracks(null);
            AssertEqual(reloaded.GetFavoriteCount(), favsWithOrphan.Count, "Orphan favorites must remain visible and match favorite count");
            Assert(favsWithOrphan.Any(t => t.TrackId == "res://removedmod/bgm/hidden_theme.ogg"), "Orphan track present in favorites list");

            // Untoggle removes favorite
            Assert(!reloaded.ToggleFavorite(localId), "Second toggle removes favorite");
            AssertEqual(2, reloaded.GetFavoriteCount(), "Favorite count decremented to 2");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
