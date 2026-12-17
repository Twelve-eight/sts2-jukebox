using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace SpireJukebox.Core;

/// <summary>
/// Pure C# streaming audio metadata reader supporting:
/// - ID3v2 (v2.2/v2.3/v2.4 with UTF-8, UTF-16 BOM, UTF-16BE, GBK/Latin1, stream-seeking past APIC cover art,
///   safe skip of compressed/encrypted/grouped frames, strict synchsafe validation)
/// - ID3v1 (trailing 128-byte TAG with UTF-8 -> Windows GBK CP936 -> Latin1 fallback)
/// - Ogg Vorbis Comment (OggS + 0x03vorbis / OpusTags, skipping huge >64KB fields like METADATA_BLOCK_PICTURE)
/// - FLAC METADATA_BLOCK_VORBIS_COMMENT (stream-seeking past large PICTURE blocks)
/// - WAV RIFF LIST/INFO (INAM/IART, stream-seeking past arbitrarily large data chunks)
/// Bounds-checked and exception-safe: corrupt/truncated files cleanly fall back to filename.
/// </summary>
public static class AudioTagReader
{
    private const int MaxSingleBlockBytes = 512 * 1024;
    private const int MaxOggScanBytes = 2 * 1024 * 1024;
    private const int MaxVorbisComments = 1024;
    private const int MaxSingleFieldBytes = 64 * 1024;

    private const uint CodePageGbk = 936;
    private const uint MbErrInvalidChars = 0x00000008;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint dwFlags,
        byte[] lpMultiByteStr,
        int cbMultiByte,
        [Out] char[]? lpWideCharStr,
        int cchWideChar);

    public static readonly string[] SupportedExtensions = [".mp3", ".ogg", ".wav", ".flac"];

    public static bool IsSupportedAudioFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        string ext = Path.GetExtension(path);
        for (int i = 0; i < SupportedExtensions.Length; i++)
        {
            if (string.Equals(ext, SupportedExtensions[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static AudioTagMetadata ReadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return AudioTagMetadata.Empty;

        try
        {
            if (!File.Exists(filePath))
                return AudioTagMetadata.Empty;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            return ReadFromStream(stream, ext);
        }
        catch
        {
            return AudioTagMetadata.Empty;
        }
    }

    public static AudioTagMetadata ReadFromBytes(byte[] data, string extensionHint = "")
    {
        if (data == null || data.Length == 0)
            return AudioTagMetadata.Empty;

        try
        {
            using var ms = new MemoryStream(data, writable: false);
            return ReadFromStream(ms, extensionHint.ToLowerInvariant());
        }
        catch
        {
            return AudioTagMetadata.Empty;
        }
    }

    public static string ReadDisplayTitle(string filePath, out string? artist)
    {
        string fallback = Path.GetFileNameWithoutExtension(filePath);
        if (string.IsNullOrWhiteSpace(fallback))
            fallback = filePath;

        var meta = ReadFromFile(filePath);
        artist = string.IsNullOrWhiteSpace(meta.Artist) ? null : meta.Artist.Trim();
        return meta.FormatDisplayTitle(fallback);
    }

    public static AudioTagMetadata ReadFromStream(Stream stream, string extensionHint = "")
    {
        if (stream == null || !stream.CanRead)
            return AudioTagMetadata.Empty;

        try
        {
            if (!stream.CanSeek)
            {
                // Non-seekable stream: buffer bounded prefix into MemoryStream
                byte[] prefix = ReadUpTo(stream, MaxSingleBlockBytes);
                using var ms = new MemoryStream(prefix, writable: false);
                return ReadFromSeekableStream(ms, extensionHint);
            }

            return ReadFromSeekableStream(stream, extensionHint);
        }
        catch
        {
            return AudioTagMetadata.Empty;
        }
    }

    private static AudioTagMetadata ReadFromSeekableStream(Stream stream, string extensionHint)
    {
        long totalLength = stream.Length;
        if (totalLength < 4)
            return AudioTagMetadata.Empty;

        string? title = null;
        string? artist = null;

        stream.Position = 0;
        byte[] magic12 = ReadUpTo(stream, 12);
        long contentOffset = 0;

        // 1. Leading ID3v2 tag (stream-seeks cleanly past arbitrarily large APIC cover art frames!)
        if (magic12.Length >= 10 && magic12[0] == (byte)'I' && magic12[1] == (byte)'D' && magic12[2] == (byte)'3')
        {
            if (TryReadSynchsafeInt32(magic12, 6, out int id3PayloadSize))
            {
                contentOffset = Math.Min(totalLength, 10L + id3PayloadSize);
                var id3v2 = ParseId3v2Stream(stream, magic12, id3PayloadSize, totalLength);
                title ??= id3v2.Title;
                artist ??= id3v2.Artist;
            }
        }

        // 2. Container magic at contentOffset (FLAC / Ogg / WAV)
        if (contentOffset + 4 <= totalLength)
        {
            stream.Position = contentOffset;
            byte[] containerMagic = ReadUpTo(stream, 12);

            if (HasAsciiAt(containerMagic, 0, "fLaC"))
            {
                var flac = ParseFlacStream(stream, contentOffset, totalLength);
                title ??= flac.Title;
                artist ??= flac.Artist;
            }
            else if (HasAsciiAt(containerMagic, 0, "OggS"))
            {
                var ogg = ParseOggStream(stream, contentOffset, totalLength);
                title ??= ogg.Title;
                artist ??= ogg.Artist;
            }
            else if (containerMagic.Length >= 12
                     && HasAsciiAt(containerMagic, 0, "RIFF")
                     && HasAsciiAt(containerMagic, 8, "WAVE"))
            {
                var wav = ParseWavStream(stream, contentOffset, totalLength);
                title ??= wav.Title;
                artist ??= wav.Artist;
            }
        }

        // 3. Fallback to trailing ID3v1 (last 128 bytes)
        if ((string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
            && totalLength >= 128
            && (string.IsNullOrEmpty(extensionHint) || extensionHint == ".mp3"))
        {
            stream.Position = totalLength - 128;
            byte[] tail = ReadUpTo(stream, 128);
            if (tail.Length == 128 && tail[0] == (byte)'T' && tail[1] == (byte)'A' && tail[2] == (byte)'G')
            {
                var id3v1 = ParseId3v1(tail);
                if (string.IsNullOrWhiteSpace(title)) title = id3v1.Title;
                if (string.IsNullOrWhiteSpace(artist)) artist = id3v1.Artist;
            }
        }

        return new AudioTagMetadata(CleanTagValue(title), CleanTagValue(artist));
    }

    private static AudioTagMetadata ParseId3v2Stream(Stream stream, byte[] header10, int tagPayloadSize, long totalLength)
    {
        byte versionMajor = header10[3];
        if (versionMajor is < 2 or > 4 || tagPayloadSize <= 0)
            return AudioTagMetadata.Empty;

        byte flags = header10[5];
        bool unsyncGlobal = (flags & 0x80) != 0;

        // In ID3v2.2, bit 0x40 means compression (not extended header); cannot decode raw compressed v2.2 body.
        if (versionMajor == 2 && (flags & 0x40) != 0)
            return AudioTagMetadata.Empty;

        bool hasExtendedHeader = versionMajor >= 3 && (flags & 0x40) != 0;
        long tagEnd = Math.Min(totalLength, 10L + tagPayloadSize);

        // Pre-v2.4 global unsync alters frame boundaries across the whole tag body -> bounded in-memory de-unsync.
        if (unsyncGlobal && versionMajor < 4)
        {
            int readLen = (int)Math.Min(tagEnd - 10L, MaxSingleBlockBytes);
            if (readLen <= 0) return AudioTagMetadata.Empty;
            stream.Position = 10;
            byte[] rawBody = ReadUpTo(stream, readLen);
            byte[] deunsynced = DeUnsynchronize(rawBody, 0, rawBody.Length);
            using var ms = new MemoryStream(deunsynced, writable: false);
            return ParseId3v2Frames(ms, versionMajor, unsyncGlobal: false, hasExtendedHeader, 0, deunsynced.Length);
        }

        return ParseId3v2Frames(stream, versionMajor, unsyncGlobal, hasExtendedHeader, 10L, tagEnd);
    }

    private static AudioTagMetadata ParseId3v2Frames(
        Stream stream,
        byte versionMajor,
        bool unsyncGlobal,
        bool hasExtendedHeader,
        long startPos,
        long tagEnd)
    {
        stream.Position = startPos;

        if (hasExtendedHeader && tagEnd - stream.Position >= 4)
        {
            byte[] extLenBuf = ReadUpTo(stream, 4);
            if (extLenBuf.Length < 4)
                return AudioTagMetadata.Empty;

            long extTotalBytes;
            if (versionMajor == 4)
            {
                if (!TryReadSynchsafeInt32(extLenBuf, 0, out int v4ExtSize) || v4ExtSize < 6)
                    return AudioTagMetadata.Empty;
                extTotalBytes = v4ExtSize; // v2.4 size includes the 4-byte size field
            }
            else
            {
                // Use long arithmetic to prevent uint.MaxValue + 4 signed int overflow
                extTotalBytes = BinaryPrimitives.ReadUInt32BigEndian(extLenBuf) + 4L;
            }

            long nextPos = startPos + extTotalBytes;
            if (nextPos > tagEnd || nextPos < startPos)
                return AudioTagMetadata.Empty;
            stream.Position = nextPos;
        }

        string? title = null;
        string? artist = null;

        int headerSize = versionMajor == 2 ? 6 : 10;
        byte[] hdr = new byte[headerSize];

        while (stream.Position + headerSize <= tagEnd)
        {
            if (ReadExact(stream, hdr, headerSize) < headerSize)
                break;

            if (hdr[0] == 0)
                break; // zero padding

            string frameId;
            long frameSize;
            ushort frameFlags = 0;

            if (versionMajor == 2)
            {
                frameId = Encoding.ASCII.GetString(hdr, 0, 3);
                frameSize = (hdr[3] << 16) | (hdr[4] << 8) | hdr[5];
            }
            else
            {
                frameId = Encoding.ASCII.GetString(hdr, 0, 4);
                if (versionMajor == 4)
                {
                    if (!TryReadSynchsafeInt32(hdr, 4, out int v4FrameSize))
                        break;
                    frameSize = v4FrameSize;
                }
                else
                {
                    frameSize = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(4, 4));
                }
                frameFlags = BinaryPrimitives.ReadUInt16BigEndian(hdr.AsSpan(8, 2));
            }

            long payloadStart = stream.Position;
            if (frameSize <= 0 || frameSize > tagEnd - payloadStart)
                break;

            long nextFramePos = payloadStart + frameSize;
            bool isTitle = frameId is "TIT2" or "TT2";
            bool isArtist = frameId is "TPE1" or "TP1";

            if ((isTitle || isArtist) && frameSize <= MaxSingleFieldBytes)
            {
                bool skipFrame = false;
                int extraPrefixBytes = 0;
                bool frameUnsync = false;

                if (versionMajor == 3)
                {
                    bool compressed = (frameFlags & 0x0080) != 0;
                    bool encrypted = (frameFlags & 0x0040) != 0;
                    bool grouped = (frameFlags & 0x0020) != 0;
                    if (compressed || encrypted) skipFrame = true;
                    if (grouped) extraPrefixBytes += 1;
                }
                else if (versionMajor == 4)
                {
                    bool grouped = (frameFlags & 0x0040) != 0;
                    bool compressed = (frameFlags & 0x0008) != 0;
                    bool encrypted = (frameFlags & 0x0004) != 0;
                    bool hasDataLen = (frameFlags & 0x0001) != 0;
                    frameUnsync = unsyncGlobal || (frameFlags & 0x0002) != 0;

                    if (compressed || encrypted) skipFrame = true;
                    if (grouped) extraPrefixBytes += 1;
                    if (hasDataLen) extraPrefixBytes += 4;
                }

                if (!skipFrame && frameSize > extraPrefixBytes)
                {
                    byte[] rawFrame = ReadUpTo(stream, (int)frameSize);
                    if (rawFrame.Length > extraPrefixBytes)
                    {
                        byte[] payload;
                        if (frameUnsync)
                        {
                            payload = DeUnsynchronize(rawFrame, extraPrefixBytes, rawFrame.Length - extraPrefixBytes);
                        }
                        else
                        {
                            payload = new byte[rawFrame.Length - extraPrefixBytes];
                            Buffer.BlockCopy(rawFrame, extraPrefixBytes, payload, 0, payload.Length);
                        }

                        string? decoded = DecodeId3TextFrame(payload);
                        if (!string.IsNullOrWhiteSpace(decoded))
                        {
                            if (isTitle && string.IsNullOrWhiteSpace(title)) title = decoded;
                            if (isArtist && string.IsNullOrWhiteSpace(artist)) artist = decoded;
                        }
                    }
                }

                if (title != null && artist != null)
                    break;
            }

            // Stream-seek directly to next frame (skips multi-MB APIC cover art with zero memory allocation!)
            stream.Position = nextFramePos;
        }

        return new AudioTagMetadata(CleanTagValue(title), CleanTagValue(artist));
    }

    private static string? DecodeId3TextFrame(byte[] frame)
    {
        if (frame.Length < 2)
            return null;

        byte encodingByte = frame[0];
        ReadOnlySpan<byte> textBytes = frame.AsSpan(1);

        try
        {
            string raw = encodingByte switch
            {
                0 => DecodeLegacyText(textBytes),
                1 => DecodeUtf16WithBom(textBytes),
                2 => DecodeUtf16Safe(textBytes, bigEndian: true),
                3 => Encoding.UTF8.GetString(textBytes),
                _ => DecodeLegacyText(textBytes)
            };
            return CleanTagValue(raw);
        }
        catch
        {
            return null;
        }
    }

    private static string DecodeUtf16WithBom(ReadOnlySpan<byte> span)
    {
        if (span.Length >= 2)
        {
            if (span[0] == 0xFF && span[1] == 0xFE)
                return DecodeUtf16Safe(span.Slice(2), bigEndian: false);
            if (span[0] == 0xFE && span[1] == 0xFF)
                return DecodeUtf16Safe(span.Slice(2), bigEndian: true);
        }
        return DecodeUtf16Safe(span, bigEndian: false);
    }

    private static string DecodeUtf16Safe(ReadOnlySpan<byte> span, bool bigEndian)
    {
        int evenLen = span.Length & ~1;
        if (evenLen <= 0)
            return string.Empty;

        ReadOnlySpan<byte> aligned = span.Slice(0, evenLen);
        return bigEndian
            ? Encoding.BigEndianUnicode.GetString(aligned)
            : Encoding.Unicode.GetString(aligned);
    }

    private static AudioTagMetadata ParseId3v1(byte[] tail)
    {
        if (tail.Length < 128)
            return AudioTagMetadata.Empty;

        string? title = DecodeId3v1Field(tail, 3, 30);
        string? artist = DecodeId3v1Field(tail, 33, 30);
        return new AudioTagMetadata(title, artist);
    }

    private static string? DecodeId3v1Field(byte[] buf, int offset, int count)
    {
        int actualLen = count;
        for (int i = 0; i < count; i++)
        {
            if (buf[offset + i] == 0)
            {
                actualLen = i;
                break;
            }
        }
        if (actualLen <= 0)
            return null;

        return CleanTagValue(DecodeLegacyText(buf.AsSpan(offset, actualLen)));
    }

    /// <summary>
    /// Decodes legacy/unmarked single-byte/MBCS tags with strict priority:
    ///   1. Strict UTF-8 (handles modern UTF-8 tags accurately)
    ///   2. Windows GBK (CP936) via zero-dependency kernel32 MultiByteToWideChar(936, MB_ERR_INVALID_CHARS)
    ///   3. ISO-8859-1 (Latin1) fallback
    /// </summary>
    internal static string DecodeLegacyText(ReadOnlySpan<byte> span)
    {
        if (span.Length == 0)
            return string.Empty;

        // Trim trailing NULs before validation
        int len = span.Length;
        for (int i = 0; i < len; i++)
        {
            if (span[i] == 0)
            {
                len = i;
                break;
            }
        }
        if (len == 0)
            return string.Empty;

        ReadOnlySpan<byte> trimmed = span.Slice(0, len);

        bool allAscii = true;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] >= 0x80)
            {
                allAscii = false;
                break;
            }
        }
        if (allAscii)
            return Encoding.ASCII.GetString(trimmed);

        try
        {
            return StrictUtf8.GetString(trimmed);
        }
        catch
        {
            // Not valid UTF-8; try GBK on Windows
        }

        if (OperatingSystem.IsWindows() && TryDecodeWindowsGbk(trimmed, out string gbkText))
        {
            return gbkText;
        }

        return Encoding.Latin1.GetString(trimmed);
    }

    private static bool TryDecodeWindowsGbk(ReadOnlySpan<byte> bytes, out string result)
    {
        result = string.Empty;
        try
        {
            byte[] arr = bytes.ToArray();
            int needed = MultiByteToWideChar(CodePageGbk, MbErrInvalidChars, arr, arr.Length, null, 0);
            if (needed <= 0)
                return false;

            char[] chars = new char[needed];
            int written = MultiByteToWideChar(CodePageGbk, MbErrInvalidChars, arr, arr.Length, chars, needed);
            if (written <= 0)
                return false;

            result = new string(chars, 0, written);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AudioTagMetadata ParseFlacStream(Stream stream, long startOffset, long totalLength)
    {
        stream.Position = startOffset + 4; // skip "fLaC"
        byte[] hdr = new byte[4];

        while (stream.Position + 4 <= totalLength)
        {
            if (ReadExact(stream, hdr, 4) < 4)
                break;

            bool isLast = (hdr[0] & 0x80) != 0;
            int blockType = hdr[0] & 0x7F;
            int blockLen = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];

            if (blockLen < 0 || blockLen > totalLength - stream.Position)
                break;

            if (blockType == 4) // VORBIS_COMMENT
            {
                if (blockLen <= MaxSingleBlockBytes)
                {
                    byte[] vcBlock = ReadUpTo(stream, blockLen);
                    return ParseVorbisCommentBlock(vcBlock);
                }
                // Oversized VORBIS_COMMENT (e.g. embedded pictures): read bounded prefix and salvage comments
                byte[] partial = ReadUpTo(stream, MaxSingleBlockBytes);
                return ParseVorbisCommentBlock(partial);
            }

            // Stream-seek directly past STREAMINFO / large PICTURE / SEEKTABLE blocks!
            stream.Seek(blockLen, SeekOrigin.Current);
            if (isLast)
                break;
        }

        return AudioTagMetadata.Empty;
    }

    private static AudioTagMetadata ParseOggStream(Stream stream, long startOffset, long totalLength)
    {
        stream.Position = startOffset;
        int scanLen = (int)Math.Min(totalLength - startOffset, MaxOggScanBytes);
        if (scanLen < 27)
            return AudioTagMetadata.Empty;

        byte[] buf = ReadUpTo(stream, scanLen);
        return ParseOggVorbisComment(buf, 0);
    }

    private static AudioTagMetadata ParseOggVorbisComment(byte[] buf, int startOffset)
    {
        int pos = startOffset;
        using var packetBuffer = new MemoryStream();
        int pagesRead = 0;

        while (pos + 27 <= buf.Length && pagesRead < 64)
        {
            if (!HasAsciiAt(buf, pos, "OggS"))
                break;

            byte headerType = buf[pos + 5];
            bool continued = (headerType & 0x01) != 0;
            int pageSegments = buf[pos + 26];
            int segTableStart = pos + 27;
            int bodyStart = segTableStart + pageSegments;
            if (bodyStart > buf.Length)
                break;

            int bodyPos = bodyStart;
            if (!continued)
            {
                packetBuffer.SetLength(0);
            }

            bool truncatedPage = false;
            for (int s = 0; s < pageSegments; s++)
            {
                int segLen = buf[segTableStart + s];
                if (bodyPos + segLen > buf.Length)
                {
                    truncatedPage = true;
                    break;
                }

                if (packetBuffer.Length + segLen <= MaxOggScanBytes)
                {
                    packetBuffer.Write(buf, bodyPos, segLen);
                }
                bodyPos += segLen;

                // Segment < 255 terminates the current logical packet
                if (segLen < 255)
                {
                    if (TryParseOggPacket(packetBuffer.GetBuffer(), (int)packetBuffer.Length, out var meta))
                        return meta;
                    packetBuffer.SetLength(0);
                }
            }

            if (truncatedPage)
                break;

            pos = bodyPos;
            pagesRead++;
        }

        // Salvage partially accumulated comment packet if stream truncated mid-page
        if (packetBuffer.Length > 7 && TryParseOggPacket(packetBuffer.GetBuffer(), (int)packetBuffer.Length, out var partialMeta))
            return partialMeta;

        return AudioTagMetadata.Empty;
    }

    private static bool TryParseOggPacket(byte[] packet, int length, out AudioTagMetadata meta)
    {
        meta = AudioTagMetadata.Empty;
        if (length >= 15 && packet[0] == 0x03 && HasAsciiAt(packet, 1, "vorbis"))
        {
            meta = ParseVorbisCommentBlock(packet.AsSpan(7, length - 7));
            return true;
        }
        if (length >= 16 && HasAsciiAt(packet, 0, "OpusTags"))
        {
            meta = ParseVorbisCommentBlock(packet.AsSpan(8, length - 8));
            return true;
        }
        return false;
    }

    private static AudioTagMetadata ParseVorbisCommentBlock(ReadOnlySpan<byte> block)
    {
        if (block.Length < 8)
            return AudioTagMetadata.Empty;

        int pos = 0;
        uint vendorLen = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(pos, 4));
        pos += 4;
        if (vendorLen > (uint)(block.Length - pos))
            return AudioTagMetadata.Empty;
        pos += (int)vendorLen;

        if (block.Length - pos < 4)
            return AudioTagMetadata.Empty;
        uint commentCount = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(pos, 4));
        pos += 4;

        uint cappedCount = Math.Min(commentCount, MaxVorbisComments);
        string? title = null;
        string? artist = null;
        string? albumArtist = null;

        for (uint i = 0; i < cappedCount; i++)
        {
            if (block.Length - pos < 4)
                break;
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(pos, 4));
            pos += 4;

            if (len > (uint)(block.Length - pos))
                break; // truly truncated

            // Skip oversized fields (e.g. Base64 METADATA_BLOCK_PICTURE > 64KB) and keep scanning subsequent TITLE/ARTIST!
            if (len > MaxSingleFieldBytes)
            {
                pos += (int)len;
                continue;
            }

            string entry = Encoding.UTF8.GetString(block.Slice(pos, (int)len));
            pos += (int)len;

            int eq = entry.IndexOf('=');
            if (eq <= 0 || eq >= entry.Length - 1)
                continue;

            string key = entry.Substring(0, eq).Trim();
            string val = entry.Substring(eq + 1).Trim();
            if (string.IsNullOrWhiteSpace(val))
                continue;

            if (key.Equals("TITLE", StringComparison.OrdinalIgnoreCase) && title == null)
                title = val;
            else if (key.Equals("ARTIST", StringComparison.OrdinalIgnoreCase) && artist == null)
                artist = val;
            else if (key.Equals("ALBUMARTIST", StringComparison.OrdinalIgnoreCase) && albumArtist == null)
                albumArtist = val;
        }

        return new AudioTagMetadata(CleanTagValue(title), CleanTagValue(artist ?? albumArtist));
    }

    private static AudioTagMetadata ParseWavStream(Stream stream, long startOffset, long totalLength)
    {
        stream.Position = startOffset + 12; // skip RIFF + size + WAVE
        byte[] chunkHdr = new byte[8];
        string? title = null;
        string? artist = null;

        while (stream.Position + 8 <= totalLength)
        {
            if (ReadExact(stream, chunkHdr, 8) < 8)
                break;

            string chunkId = Encoding.ASCII.GetString(chunkHdr, 0, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHdr.AsSpan(4, 4));
            long dataStart = stream.Position;
            long remaining = totalLength - dataStart;
            if (chunkSize > (ulong)remaining)
                break;

            long paddedSize = (long)chunkSize + (chunkSize & 1);
            long nextChunkPos = Math.Min(totalLength, dataStart + paddedSize);

            if (chunkId == "LIST" && chunkSize >= 4 && chunkSize <= MaxSingleBlockBytes)
            {
                byte[] listBuf = ReadUpTo(stream, (int)chunkSize);
                if (listBuf.Length >= 4 && HasAsciiAt(listBuf, 0, "INFO"))
                {
                    int subPos = 4;
                    while (subPos + 8 <= listBuf.Length)
                    {
                        string subId = Encoding.ASCII.GetString(listBuf, subPos, 4);
                        uint subSize = BinaryPrimitives.ReadUInt32LittleEndian(listBuf.AsSpan(subPos + 4, 4));
                        subPos += 8;
                        if (subSize > (uint)(listBuf.Length - subPos))
                            break;

                        if (subSize <= MaxSingleFieldBytes && (subId is "INAM" or "IART"))
                        {
                            string val = DecodeLegacyText(listBuf.AsSpan(subPos, (int)subSize));
                            if (subId == "INAM" && title == null) title = CleanTagValue(val);
                            if (subId == "IART" && artist == null) artist = CleanTagValue(val);
                        }
                        subPos += (int)subSize + ((int)subSize & 1);
                    }

                    if (title != null && artist != null)
                        break;
                }
            }

            // Stream-seek directly past huge PCM "data" chunks to reach trailing LIST/INFO!
            stream.Position = nextChunkPos;
        }

        return new AudioTagMetadata(title, artist);
    }

    private static bool TryReadSynchsafeInt32(byte[] buf, int offset, out int value)
    {
        value = 0;
        if (offset + 4 > buf.Length)
            return false;

        byte b0 = buf[offset];
        byte b1 = buf[offset + 1];
        byte b2 = buf[offset + 2];
        byte b3 = buf[offset + 3];
        if (((b0 | b1 | b2 | b3) & 0x80) != 0)
            return false;

        value = (b0 << 21) | (b1 << 14) | (b2 << 7) | b3;
        return true;
    }

    private static byte[] DeUnsynchronize(byte[] src, int offset, int length)
    {
        var output = new byte[length];
        int dst = 0;
        int end = offset + length;
        for (int i = offset; i < end; i++)
        {
            byte b = src[i];
            output[dst++] = b;
            if (b == 0xFF && i + 1 < end && src[i + 1] == 0x00)
            {
                i++;
            }
        }
        if (dst == output.Length)
            return output;
        Array.Resize(ref output, dst);
        return output;
    }

    private static int ReadExact(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n <= 0)
                break;
            total += n;
        }
        return total;
    }

    private static byte[] ReadUpTo(Stream stream, int maxBytes)
    {
        byte[] buffer = new byte[maxBytes];
        int totalRead = ReadExact(stream, buffer, maxBytes);
        if (totalRead == maxBytes)
            return buffer;
        Array.Resize(ref buffer, totalRead);
        return buffer;
    }

    private static bool HasAsciiAt(byte[] buf, int offset, string ascii)
    {
        if (offset < 0 || offset + ascii.Length > buf.Length)
            return false;
        for (int i = 0; i < ascii.Length; i++)
        {
            if (buf[offset + i] != (byte)ascii[i])
                return false;
        }
        return true;
    }

    private static string? CleanTagValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c == '\0')
                break;
            if (c == '\uFEFF')
                continue;
            if (!char.IsControl(c) || c == ' ')
                sb.Append(c);
        }

        string trimmed = sb.ToString().Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
