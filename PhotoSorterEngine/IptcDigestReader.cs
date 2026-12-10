using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using System.Globalization;

namespace PhotoSorterEngine;

/// <summary>MWG checksum over the original IIM resource bytes, excluding IRB padding.</summary>
public static class IptcDigestReader
{
    public static IptcChecksumState Compare(byte[]? iim, byte[]? digest) =>
        digest is null ? IptcChecksumState.Absent :
        iim is null || digest.Length != 16 ? IptcChecksumState.Unavailable :
        MD5.HashData(iim).AsSpan().SequenceEqual(digest) ? IptcChecksumState.Matches : IptcChecksumState.Mismatch;

    public static IptcChecksumState Read(Stream stream, byte[]? knownDigest)
    {
        byte[]? iim = null;
        byte[]? digest = knownDigest;
        stream.Position = 0;
        if (stream.Length < 8) return Compare(null, digest);
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        if (header[0] == 0xff && header[1] == 0xd8)
        {
            stream.Position = 2;
            using var resources = new MemoryStream();
            while (stream.Position < stream.Length)
            {
                if (stream.ReadByte() != 0xff) break;
                int marker;
                do { marker = stream.ReadByte(); } while (marker == 0xff);
                if (marker is 0xda or 0xd9 or -1) break;
                if (marker == 0x01 || marker is >= 0xd0 and <= 0xd7) continue;
                stream.ReadExactly(header[..2]);
                int length = BinaryPrimitives.ReadUInt16BigEndian(header) - 2;
                if (length < 0 || length > stream.Length - stream.Position) throw new InvalidDataException("Invalid JPEG segment size.");
                if (marker == 0xed)
                {
                    var bytes = new byte[length];
                    stream.ReadExactly(bytes);
                    if (bytes.AsSpan().StartsWith("Photoshop 3.0\0"u8))
                        resources.Write(bytes.AsSpan(14));
                }
                else stream.Position += length;
            }
            ReadResources(resources.ToArray());
        }
        else if (header[..2].SequenceEqual("II"u8) || header[..2].SequenceEqual("MM"u8))
        {
            bool little = header[0] == 'I';
            ushort U16(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
            uint U32(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
            if (U16(header[2..]) != 42) return Compare(null, digest);
            byte[]? primaryIim = null;
            uint offset = U32(header[4..]);
            if (offset > stream.Length - 2) throw new InvalidDataException("Invalid TIFF IFD offset.");
            stream.Position = offset;
            stream.ReadExactly(header[..2]);
            int count = U16(header);
            Span<byte> entry = stackalloc byte[12];
            for (int i = 0; i < count; i++)
            {
                stream.ReadExactly(entry);
                var tag = U16(entry);
                if (tag is not (33723 or 34377)) continue;
                var type = U16(entry[2..]);
                ulong length = (ulong)U32(entry[4..]) * (uint)(type == 4 ? 4 : 1);
                if (length > 32 * 1024 * 1024) throw new InvalidDataException("TIFF metadata block too large.");
                byte[] bytes;
                if (length <= 4) bytes = entry.Slice(8, (int)length).ToArray();
                else
                {
                    long next = stream.Position;
                    uint dataOffset = U32(entry[8..]);
                    if ((ulong)dataOffset + length > (ulong)stream.Length) throw new InvalidDataException("Invalid TIFF metadata offset.");
                    stream.Position = dataOffset;
                    bytes = new byte[(int)length];
                    stream.ReadExactly(bytes);
                    stream.Position = next;
                }
                if (tag == 33723) primaryIim = bytes;
                else ReadResources(bytes);
            }
            // MWG 4.2.3.4: IFD0 IPTC is authoritative; PSIR supplies the digest.
            // Only use PSIR IPTC when the primary IIM block is absent.
            iim = primaryIim ?? iim;
        }
        else if (header.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            while (stream.Position <= stream.Length - 12)
            {
                stream.ReadExactly(header);
                uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
                string type = Encoding.ASCII.GetString(header[4..]);
                if (length > stream.Length - stream.Position - 4) throw new InvalidDataException("Invalid PNG chunk size.");
                if (type == "IEND") break;
                if (type is not ("tEXt" or "zTXt" or "iTXt") || length > 32 * 1024 * 1024)
                {
                    stream.Position += length + 4L;
                    continue;
                }
                var chunk = new byte[(int)length];
                stream.ReadExactly(chunk);
                stream.Position += 4; // CRC
                int zero = Array.IndexOf(chunk, (byte)0);
                if (zero < 0 || Encoding.Latin1.GetString(chunk, 0, zero) != "Raw profile type iptc") continue;
                var start = zero + 1;
                bool compressed = type == "zTXt";
                if (type == "zTXt")
                {
                    if (start >= chunk.Length || chunk[start++] != 0) continue;
                }
                else if (type == "iTXt")
                {
                    if (chunk.Length - start < 2) continue;
                    compressed = chunk[start++] == 1;
                    if (chunk[start++] != 0) continue;
                    int lang = Array.IndexOf(chunk, (byte)0, start);
                    if (lang < 0) continue;
                    int translated = Array.IndexOf(chunk, (byte)0, lang + 1);
                    if (translated < 0) continue;
                    start = translated + 1;
                }
                var profile = compressed ? Inflate(chunk.AsSpan(start).ToArray()) : chunk.AsSpan(start).ToArray();
                var parts = Encoding.ASCII.GetString(profile).Split('\n', 4);
                if (parts.Length != 4 || !int.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int size) ||
                    size < 0 || size > 16 * 1024 * 1024) continue;
                var hex = string.Concat(parts[3].Where(c => !char.IsWhiteSpace(c)));
                if (hex.Length != size * 2) continue;
                var bytes = Convert.FromHexString(hex);
                if (bytes.Length > 0 && bytes[0] == 0x1c) iim = bytes;
                else ReadResources(bytes);
            }
        }
        return Compare(iim, digest);

        void ReadResources(ReadOnlySpan<byte> bytes)
        {
            int p = 0;
            while (bytes.Length - p >= 12)
            {
                if (!bytes.Slice(p, 4).SequenceEqual("8BIM"u8)) break;
                int id = BinaryPrimitives.ReadUInt16BigEndian(bytes[(p + 4)..]);
                int nameLength = 1 + bytes[p + 6];
                p += 6 + nameLength + (nameLength & 1);
                if (bytes.Length - p < 4) throw new InvalidDataException("Truncated Photoshop resource.");
                uint size = BinaryPrimitives.ReadUInt32BigEndian(bytes[p..]);
                p += 4;
                if (size > bytes.Length - p) throw new InvalidDataException("Invalid Photoshop resource size.");
                if (id == 1028) iim = bytes.Slice(p, (int)size).ToArray();
                if (id == 1061) digest = bytes.Slice(p, (int)size).ToArray();
                p += (int)size + (int)(size & 1);
            }
        }
    }

    private static byte[] Inflate(byte[] input)
    {
        using var source = new MemoryStream(input);
        using var zlib = new ZLibStream(source, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = zlib.Read(buffer)) > 0)
        {
            if (output.Length + read > 32 * 1024 * 1024) throw new InvalidDataException("PNG raw profile too large.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
