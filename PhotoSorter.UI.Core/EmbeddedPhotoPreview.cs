using System.Buffers.Binary;

namespace PhotoSorter.Workbench;

/// <summary>Reads bounded JPEG previews embedded in classic TIFF/DNG IFDs without decoding RAW pixels.</summary>
public static class EmbeddedPhotoPreview
{
    private const int MaxBytes = 16 * 1024 * 1024;
    public static byte[]? ReadTiffJpeg(Stream stream)
    {
        if (!stream.CanSeek || stream.Length < 8) return null;
        Span<byte> header = stackalloc byte[8];
        stream.Position = 0;
        stream.ReadExactly(header);
        bool little = header[0] == (byte)'I' && header[1] == (byte)'I';
        if (!little && !(header[0] == (byte)'M' && header[1] == (byte)'M')) return null;
        ushort U16(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
        uint U32(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
        if (U16(header[2..]) != 42) return null;
        var queue = new Queue<uint>();
        var seen = new HashSet<uint>();
        if (queue.Count < 64) queue.Enqueue(U32(header[4..]));
        Span<byte> entry = stackalloc byte[12];
        Span<byte> offsetBytes = stackalloc byte[4];
        while (queue.Count > 0 && seen.Count < 32)
        {
            var ifd = queue.Dequeue();
            if (ifd == 0 || !seen.Add(ifd) || (long)ifd + 2 > stream.Length) continue;
            stream.Position = ifd;
            stream.ReadExactly(offsetBytes[..2]);
            int count = U16(offsetBytes);
            if (count > 4096 || (long)ifd + 2 + count * 12L + 4 > stream.Length) continue;
            uint jpegOffset = 0, jpegLength = 0, stripOffset = 0, stripLength = 0, compression = 0;
            for (int i = 0; i < count; i++)
            {
                stream.ReadExactly(entry);
                var tag = U16(entry);
                var type = U16(entry[2..]);
                var n = U32(entry[4..]);
                if (tag == 330 && type == 4 && n is > 0 and <= 32)
                {
                    if (n == 1) { if (queue.Count < 64) queue.Enqueue(U32(entry[8..])); }
                    else
                    {
                        var at = U32(entry[8..]);
                        var resume = stream.Position;
                        if ((long)at + n * 4L <= stream.Length)
                        {
                            stream.Position = at;
                            for (int j = 0; j < n; j++) { stream.ReadExactly(offsetBytes); if (queue.Count < 64) queue.Enqueue(U32(offsetBytes)); }
                        }
                        stream.Position = resume;
                    }
                }
                if (n != 1 || type is not (3 or 4)) continue;
                uint value = type == 3 ? U16(entry[8..]) : U32(entry[8..]);
                switch (tag)
                {
                    case 259: compression = value; break;
                    case 273: stripOffset = value; break;
                    case 279: stripLength = value; break;
                    case 513: jpegOffset = value; break;
                    case 514: jpegLength = value; break;
                }
            }
            stream.ReadExactly(offsetBytes);
            if (queue.Count < 64) queue.Enqueue(U32(offsetBytes));
            if (jpegLength == 0 && compression is 6 or 7) { jpegOffset = stripOffset; jpegLength = stripLength; }
            if (jpegOffset == 0 || jpegLength < 4 || jpegLength > MaxBytes || (long)jpegOffset + jpegLength > stream.Length) continue;
            stream.Position = jpegOffset;
            stream.ReadExactly(offsetBytes[..2]);
            if (offsetBytes[0] != 0xff || offsetBytes[1] != 0xd8) continue;
            var bytes = new byte[(int)jpegLength];
            stream.Position = jpegOffset;
            stream.ReadExactly(bytes);
            return bytes;
        }
        return null;
    }
}
