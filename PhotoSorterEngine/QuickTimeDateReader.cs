using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PhotoSorterEngine;

// Read the original atom values instead of relying on DateTime conversions in a metadata library.
public static class QuickTimeDateReader
{
    private readonly record struct Atom(string Type, long Start, long End);
    private static readonly DateTime Epoch = new(1904, 1, 1);

    public static bool IsQuickTime(Stream stream)
    {
        if (stream.Length < 8) return false;
        stream.Position = 4;
        Span<byte> type = stackalloc byte[4];
        stream.ReadExactly(type);
        return type.SequenceEqual("ftyp"u8) || type.SequenceEqual("moov"u8)
            || type.SequenceEqual("mdat"u8) || type.SequenceEqual("free"u8) || type.SequenceEqual("wide"u8)
            || type.SequenceEqual("skip"u8) || type.SequenceEqual("uuid"u8) || type.SequenceEqual("styp"u8)
            || type.SequenceEqual("pdin"u8) || type.SequenceEqual("pnot"u8);
    }

    public static void Read(Stream stream, ICollection<MediaDateCandidate> candidates,
        ICollection<MediaDateDiagnostic> diagnostics)
    {
        Walk(0, stream.Length, 0);
        void Walk(long start, long end, int depth)
        {
            if (depth > 8) throw new InvalidDataException("QuickTime atom nesting limit exceeded.");
            foreach (var atom in Atoms(stream, start, end))
            {
                try
                {
                    switch (atom.Type)
                    {
                        case "moov": case "trak": case "mdia": case "udta":
                            Walk(atom.Start, atom.End, depth + 1);
                            break;
                        case "mvhd": case "mdhd": case "tkhd":
                            ReadHeader(atom);
                            break;
                        case "meta":
                            ReadMeta(atom);
                            break;
                        case "©day": case "@day":
                            ReadLegacyDate(atom);
                            break;
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException)
                {
                    diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, $"QuickTime {atom.Type}: {ex.Message}"));
                }
            }
        }

        void ReadHeader(Atom atom)
        {
            stream.Position = atom.Start;
            var version = stream.ReadByte();
            if (version is not (0 or 1)) throw new InvalidDataException("Unsupported header version.");
            int width = version == 0 ? 4 : 8;
            if (atom.End - atom.Start < 4 + 2 * width) throw new InvalidDataException("Truncated header.");
            stream.Position = atom.Start + 4;
            Span<byte> values = stackalloc byte[16];
            stream.ReadExactly(values[..(2 * width)]);
            for (int i = 0; i < 2; i++)
            {
                var value = width == 4 ? BinaryPrimitives.ReadUInt32BigEndian(values[(i * width)..])
                    : BinaryPrimitives.ReadUInt64BigEndian(values[(i * width)..]);
                var raw = value.ToString(CultureInfo.InvariantCulture);
                var tag = atom.Type + (i == 0 ? ".creation_time" : ".modification_time");
                var kind = i == 0 ? MediaDateKind.Recording : MediaDateKind.Modification;
                // Zero is commonly an unset timestamp, not a recording on 1904-01-01.
                if (value == 0 || value > (ulong)((DateTime.MaxValue.Ticks - Epoch.Ticks) / TimeSpan.TicksPerSecond))
                    candidates.Add(new(0, MediaDateSource.QuickTime, tag, raw, null, null, null, kind,
                        TimeZoneCertainty.Unknown, DateSelectionStatus.Invalid, DateSelectionReason.InvalidValue));
                else
                    candidates.Add(MediaDateParser.FromUtc(MediaDateSource.QuickTime, tag, raw,
                        Epoch.AddTicks((long)value * TimeSpan.TicksPerSecond), kind, TimeZoneCertainty.FormatConventionUtc));
            }
        }

        void ReadMeta(Atom meta)
        {
            if (meta.End - meta.Start < 8) return;
            stream.Position = meta.Start;
            Span<byte> first = stackalloc byte[4];
            stream.ReadExactly(first);
            long start = BinaryPrimitives.ReadUInt32BigEndian(first) < 8 ? meta.Start + 4 : meta.Start;
            var children = Atoms(stream, start, meta.End).ToArray();
            var keys = new List<string>();
            foreach (var keyBox in children.Where(a => a.Type == "keys"))
            {
                if (keyBox.End - keyBox.Start < 8) continue;
                stream.Position = keyBox.Start + 4;
                uint count = ReadUInt32(stream);
                if (count > (keyBox.End - stream.Position) / 8) throw new InvalidDataException("Invalid key count.");
                for (uint i = 0; i < count; i++)
                {
                    uint size = ReadUInt32(stream);
                    if (size < 8 || size - 4 > keyBox.End - stream.Position)
                        throw new InvalidDataException("Invalid metadata key.");
                    stream.Position += 4;
                    keys.Add(ReadText(stream, (long)size - 8));
                }
            }
            foreach (var list in children.Where(a => a.Type == "ilst"))
            foreach (var item in Atoms(stream, list.Start, list.End))
            {
                var code = BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(item.Type));
                bool isDate = item.Type is "©day" or "@day" ||
                    code > 0 && code <= keys.Count && keys[(int)code - 1] == "com.apple.quicktime.creationdate";
                if (!isDate) continue;
                foreach (var data in Atoms(stream, item.Start, item.End).Where(a => a.Type == "data"))
                {
                    if (data.End - data.Start < 8) continue;
                    stream.Position = data.Start + 8;
                    AddText(ReadText(stream, data.End - stream.Position));
                }
            }
        }

        void ReadLegacyDate(Atom atom)
        {
            if (atom.End - atom.Start < 4) return;
            stream.Position = atom.Start;
            Span<byte> header = stackalloc byte[4];
            stream.ReadExactly(header);
            int length = BinaryPrimitives.ReadUInt16BigEndian(header);
            if (length <= atom.End - stream.Position) AddText(ReadText(stream, length));
        }

        void AddText(string raw) => candidates.Add(MediaDateParser.Parse(MediaDateSource.QuickTime,
            "CreationDate", raw, MediaDateKind.Recording));
    }

    private static IEnumerable<Atom> Atoms(Stream stream, long start, long end)
    {
        long position = start;
        while (position <= end - 8)
        {
            stream.Position = position;
            var size = ReadUInt32(stream);
            byte[] type = new byte[4];
            stream.ReadExactly(type);
            long header = 8;
            ulong length = size;
            if (size == 1)
            {
                if (end - position < 16) throw new InvalidDataException("Truncated extended atom.");
                byte[] extended = new byte[8];
                stream.ReadExactly(extended);
                length = BinaryPrimitives.ReadUInt64BigEndian(extended);
                header = 16;
            }
            else if (size == 0) length = (ulong)(end - position);
            if (length < (ulong)header || length > (ulong)(end - position))
                throw new InvalidDataException("Invalid QuickTime atom size.");
            yield return new(Encoding.Latin1.GetString(type), position + header, position + (long)length);
            position += (long)length;
        }
    }

    private static uint ReadUInt32(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[4];
        stream.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static string ReadText(Stream stream, long length)
    {
        if (length is < 0 or > 1024 * 1024) throw new InvalidDataException("Invalid metadata string length.");
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }
}
