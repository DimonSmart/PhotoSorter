using System.Buffers.Binary;
using System.Globalization;
using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Iptc;
using PhotoSorterEngine;

namespace PhotoSorterEngineTests;

public class MediaDateAnalysisTests
{
    private static MediaDateCandidate Date(MediaDateSource source, string raw,
        MediaDateKind kind = MediaDateKind.OriginalCapture, string tag = "capture",
        string? offset = null, string? fraction = null) =>
        MediaDateParser.Parse(source, tag, raw, kind, offset, fraction);

    [Fact]
    public void T01_OriginalWinsOverModification()
    {
        var result = MediaDateSelector.Select([
            Date(MediaDateSource.Exif, "2024:02:03 10:11:12"),
            Date(MediaDateSource.Exif, "2025:05:06 11:12:13", MediaDateKind.Modification)], false, false);
        Assert.Equal(new DateOnly(2024, 2, 3), result.OrganizationDate);
        Assert.Contains(result.Candidates, c => c.ReasonCode == DateSelectionReason.ModificationNotAllowed);
    }

    [Theory]
    [InlineData(MediaDateSource.Xmp)] // T02
    [InlineData(MediaDateSource.Iptc)] // T03
    public void CaptureWithoutExif(MediaDateSource source)
    {
        var result = MediaDateSelector.Select([Date(source, "2024-02-03")], false, false);
        Assert.Equal(source, result.Selected!.Source);
    }

    [Fact]
    public void T04_ExifAndXmpAgree()
    {
        var result = MediaDateSelector.Select([Date(MediaDateSource.Exif, "2024:02:03 10:11:12"),
            Date(MediaDateSource.Xmp, "2024-02-03T10:11:12")], false, false);
        Assert.Equal(MediaDateSource.Exif, result.Selected!.Source);
        Assert.Contains(result.Candidates, c => c.ReasonCode == DateSelectionReason.MatchingMetadata);
    }

    [Theory]
    [InlineData(IptcChecksumState.Matches, MediaDateSource.Exif)] // T05
    [InlineData(IptcChecksumState.Absent, MediaDateSource.Exif)] // T06
    [InlineData(IptcChecksumState.Mismatch, MediaDateSource.Iptc)] // T07
    [InlineData(IptcChecksumState.Unavailable, MediaDateSource.Exif)]
    public void ExifIptcConflict(IptcChecksumState checksum, MediaDateSource expected)
    {
        var result = MediaDateSelector.Select([Date(MediaDateSource.Exif, "2024-02-03"),
            Date(MediaDateSource.Iptc, "2025-02-03")], false, false, checksum);
        Assert.Equal(expected, result.Selected!.Source);
        Assert.Contains(result.Diagnostics, d => d.Code == MediaDateDiagnosticCode.ConflictingCaptureDates);
    }

    [Theory]
    [InlineData(IptcChecksumState.Matches, MediaDateSource.Exif)]
    [InlineData(IptcChecksumState.Absent, MediaDateSource.Exif)]
    [InlineData(IptcChecksumState.Mismatch, MediaDateSource.Iptc)]
    public void T08_ThreeWayConflict(IptcChecksumState checksum, MediaDateSource expected)
    {
        var result = MediaDateSelector.Select([Date(MediaDateSource.Xmp, "2023-02-03"),
            Date(MediaDateSource.Exif, "2024-02-03"), Date(MediaDateSource.Iptc, "2025-02-03")],
            false, false, checksum);
        Assert.Equal(expected, result.Selected!.Source);
    }

    [Theory]
    [InlineData("20240203T101112+0300", MediaDateSource.Xmp)]
    [InlineData("20240203T101113+0300", MediaDateSource.Iptc)]
    [InlineData("20240203T101112+0400", MediaDateSource.Iptc)]
    public void XmpIptcPredictedDateAtIimPrecision(string iim, MediaDateSource expected)
    {
        var result = MediaDateSelector.Select([Date(MediaDateSource.Xmp, "2024-02-03T10:11:12.123+03:00"),
            Date(MediaDateSource.Iptc, iim)], false, false, IptcChecksumState.Mismatch);
        Assert.Equal(expected, result.Selected!.Source);
    }

    [Theory]
    [InlineData("+03:00", TimeZoneCertainty.ExplicitOffset, 180)] // T09
    [InlineData(null, TimeZoneCertainty.Unknown, null)] // T10
    public void ExifOffset(string? offset, TimeZoneCertainty certainty, int? minutes)
    {
        var c = Date(MediaDateSource.Exif, "2024:12:31 23:45:00", offset: offset);
        Assert.Equal(certainty, c.TimeZoneCertainty);
        Assert.Equal(minutes.HasValue ? TimeSpan.FromMinutes(minutes.Value) : (TimeSpan?)null, c.UtcOffset);
        Assert.Equal(new DateOnly(2024, 12, 31), c.Date);
    }

    [Fact]
    public void T11_DateOnlyHasNoInventedTime()
    {
        var c = Date(MediaDateSource.Xmp, "2024-05-06");
        Assert.Null(c.Time);
        Assert.Null(c.UtcOffset);
    }

    [Theory]
    [InlineData(MediaDateKind.Modification)] // T12
    [InlineData(MediaDateKind.Digitization)] // T13
    public void NonCaptureIsExcluded(MediaDateKind kind)
    {
        var result = MediaDateSelector.Select([Date(MediaDateSource.Exif, "2024-02-03", kind)], false, false);
        Assert.Null(result.Selected);
        Assert.Equal(DateSelectionStatus.Excluded, Assert.Single(result.Candidates).SelectionStatus);
    }

    [Theory]
    [InlineData(true)] // T14
    [InlineData(false)] // T15
    public void FilesystemFallback(bool enabled)
    {
        var c = MediaDateParser.FromUtc(MediaDateSource.FileSystem, "CreationTime", "2024",
            new DateTime(2024, 1, 2), MediaDateKind.FileCreation, TimeZoneCertainty.FileSystemUtc);
        var result = MediaDateSelector.Select([c], false, enabled);
        Assert.Equal(enabled, result.Selected is not null);
        if (enabled) Assert.Equal(DateSelectionReason.FileSystemFallback, result.Selected!.ReasonCode);
        else Assert.Equal(DateSelectionReason.FileSystemFallbackDisabled, Assert.Single(result.Candidates).ReasonCode);
    }

    [Theory]
    [InlineData(MediaDateSource.QuickTime, "2024-12-31T23:45:00+03:00", TimeZoneCertainty.ExplicitOffset)] // T16
    [InlineData(MediaDateSource.FFmpeg, "2024-12-31T23:45:00+03:00", TimeZoneCertainty.ExplicitOffset)] // T18
    [InlineData(MediaDateSource.FFmpeg, "2024-12-31T23:45:00", TimeZoneCertainty.Unknown)] // T19
    public void VideoTimeZone(MediaDateSource source, string raw, TimeZoneCertainty certainty)
    {
        var result = MediaDateSelector.Select([Date(source, raw, MediaDateKind.Recording)], true, false);
        Assert.Equal(certainty, result.Selected!.TimeZoneCertainty);
        Assert.Equal(new DateOnly(2024, 12, 31), result.OrganizationDate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void T17_QuickTimeHeadersUseConventionAndDistinguishModification(int version)
    {
        var bytes = Movie(version);
        using var stream = new MemoryStream(bytes);
        var candidates = new List<MediaDateCandidate>();
        var diagnostics = new List<MediaDateDiagnostic>();
        QuickTimeDateReader.Read(stream, candidates, diagnostics);
        var result = MediaDateSelector.Select(candidates, true, false);
        Assert.Empty(diagnostics);
        Assert.Equal(TimeZoneCertainty.FormatConventionUtc, result.Selected!.TimeZoneCertainty);
        Assert.Equal(new DateOnly(2024, 12, 31), result.OrganizationDate);
        Assert.Contains(result.Candidates, c => c.SemanticKind == MediaDateKind.Modification && c.SelectionStatus == DateSelectionStatus.Excluded);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("tr-TR")]
    public void T21_CultureIndependentAndT27_Midnight(string culture)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var c = Date(MediaDateSource.Xmp, "2024-12-31T23:45:00-03:00");
            Assert.Equal(new DateOnly(2024, 12, 31), c.Date);
            Assert.Equal(TimeSpan.FromHours(-3), c.UtcOffset);
            var path = new Renamer().Rename("photo.jpg", c.Date!.Value.ToDateTime(TimeOnly.MinValue), "Photos", "%YYYY%/%MM%/%dd%");
            Assert.Equal(Path.Combine("Photos", "2024", "12", "31", "photo.jpg"), path);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void T20_TimezoneIndependent()
    {
        // A separate isolated test also runs under multiple actual local zones.
        var c = Date(MediaDateSource.Exif, "2024:12:31 23:45:00");
        Assert.Equal(new DateOnly(2024, 12, 31), c.Date);
        Assert.Equal(new TimeOnly(23, 45), c.Time);
        Assert.Null(c.UtcOffset);
    }

    [Fact]
    public void T22_InvalidTagDoesNotHideOtherCandidates()
    {
        var exif = new ExifSubIfdDirectory();
        exif.Set(0x9003, "broken");
        exif.Set(0x9004, "2024:01:02 03:04:05");
        var iptc = new IptcDirectory();
        iptc.Set(IptcDirectory.TagDateCreated, "20240203");
        var candidates = new List<MediaDateCandidate>();
        var diagnostics = new List<MediaDateDiagnostic>();
        FileCreationDatetimeExtractor.CollectDirectories([exif, iptc], candidates, diagnostics);
        var result = MediaDateSelector.Select(candidates, false, false);
        Assert.Equal(MediaDateSource.Iptc, result.Selected!.Source);
        Assert.Contains(result.Candidates, c => c.SelectionStatus == DateSelectionStatus.Invalid);
        Assert.Equal(3, result.Candidates.Count);
    }

    [Fact]
    public void T23_CorruptFileDoesNotStopCollection()
    {
        var root = Directory.CreateTempSubdirectory("photosorter-dates-");
        try
        {
            var good = Path.Combine(root.FullName, "good.jpg");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Canon", "Canon_40D.jpg"), good);
            var bad = Path.Combine(root.FullName, "bad.jpg");
            File.WriteAllText(bad, "not a JPEG");
            var fs = new FileSystem();
            var calculator = new ImportPlanner(fs, new FileCreationDatetimeExtractor(fs), new Renamer());
            var destination = root.CreateSubdirectory("destination");
            var plan = calculator.Plan(new ImportOptions(root.FullName, destination.FullName, ImportMode.Copy, "%YYYY%/%MM%", false));
            Assert.NotNull(Assert.Single(plan.Items.Where(i => i.Action == ImportAction.Copy)).DateAnalysis!.Selected);
            var error = Assert.Single(plan.Items.Where(i => i.Action is ImportAction.Skip or ImportAction.Error));
            Assert.NotNull(error.DateAnalysis);
            Assert.Contains(error.DateAnalysis!.Diagnostics, d => d.Code == MediaDateDiagnosticCode.MetadataReadFailed);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void T24_FfmpegFailureDoesNotHideQuickTime()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "smoke.mp4");
        var extractor = new FileCreationDatetimeExtractor(new FileSystem(), _ => throw new DllNotFoundException("test"));
        var result = extractor.Extract(path, false);
        Assert.NotNull(result.Selected);
        Assert.Contains(result.Diagnostics, d => d.Code == MediaDateDiagnosticCode.FFmpegUnavailable);
    }

    [Fact]
    public void T25_T26_OrderIndependentAndAllCandidatesRetained()
    {
        MediaDateCandidate[] candidates = [
            Date(MediaDateSource.Exif, "2024-02-03"), Date(MediaDateSource.Iptc, "2023-02-03"),
            Date(MediaDateSource.Xmp, "2025-02-03"), Date(MediaDateSource.Exif, "broken")];
        var first = MediaDateSelector.Select(candidates, false, false, IptcChecksumState.Mismatch);
        var second = MediaDateSelector.Select(candidates.Reverse(), false, false, IptcChecksumState.Mismatch);
        Assert.Equal(first.Selected, second.Selected);
        Assert.Equal(first.Candidates.ToArray(), second.Candidates.ToArray());
        Assert.Equal(candidates.Length, first.Candidates.Count);
    }

    [Fact]
    public void T28_DayMarkers()
    {
        Assert.Equal(Path.Combine("Photos", "3", "03", "photo.jpg"),
            new Renamer().Rename("photo.jpg", new DateTime(2024, 1, 3), "Photos", "%d%/%dd%"));
    }

    [Fact]
    public void T29_SubsecondsAndT30_IptcOffsetAbsent()
    {
        var exif = new ExifSubIfdDirectory();
        exif.Set(0x9003, "2024:01:02 03:04:05");
        exif.Set(0x9291, "1234567");
        exif.Set(0x9011, "+03:00");
        var iptc = new IptcDirectory();
        iptc.Set(IptcDirectory.TagDateCreated, "20240102");
        iptc.Set(IptcDirectory.TagTimeCreated, "030405");
        var candidates = new List<MediaDateCandidate>();
        FileCreationDatetimeExtractor.CollectDirectories([exif, iptc], candidates, new List<MediaDateDiagnostic>());
        var e = Assert.Single(candidates, c => c.Source == MediaDateSource.Exif);
        var i = Assert.Single(candidates, c => c.Source == MediaDateSource.Iptc);
        Assert.Equal(new TimeOnly(3, 4, 5).Add(TimeSpan.FromTicks(1234567)), e.Time);
        Assert.Equal(TimeSpan.FromHours(3), e.UtcOffset);
        Assert.Null(i.UtcOffset);
        Assert.Equal(TimeZoneCertainty.Unknown, i.TimeZoneCertainty);
    }

    [Fact]
    public void QuickTimeKeyedCreationDatePreservesOriginalTextAndOffset()
    {
        byte[] raw = Encoding.UTF8.GetBytes("2024-12-31T23:45:00.123+03:00");
        var key = Atom("mdta", Encoding.UTF8.GetBytes("com.apple.quicktime.creationdate"));
        var keys = Atom("keys", new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }.Concat(key).ToArray());
        var data = Atom("data", new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 }.Concat(raw).ToArray());
        var ilst = Atom("ilst", Atom("\0\0\0\u0001", data));
        var meta = Atom("meta", new byte[4].Concat(keys).Concat(ilst).ToArray());
        using var stream = new MemoryStream(Atom("moov", meta));
        var candidates = new List<MediaDateCandidate>();
        var diagnostics = new List<MediaDateDiagnostic>();
        QuickTimeDateReader.Read(stream, candidates, diagnostics);
        var c = Assert.Single(candidates);
        Assert.Empty(diagnostics);
        Assert.Equal("2024-12-31T23:45:00.123+03:00", c.RawValue);
        Assert.Equal(TimeSpan.FromHours(3), c.UtcOffset);
        Assert.Equal(new DateOnly(2024, 12, 31), c.Date);
        Assert.Equal(new TimeOnly(23, 45, 0, 123), c.Time);
    }

    [Fact]
    public void DigestUsesOriginalIimResourceBytes()
    {
        byte[] iim = [0x1c, 2, 55, 0, 8, 50, 48, 50, 52, 48, 49, 48, 50];
        var digest = MD5.HashData(iim);
        using var stream = new MemoryStream(JpegWithIim(iim, digest));
        Assert.Equal(IptcChecksumState.Matches, IptcDigestReader.Read(stream, null));
        iim[12] = 51;
        using var modified = new MemoryStream(JpegWithIim(iim, digest));
        Assert.Equal(IptcChecksumState.Mismatch, IptcDigestReader.Read(modified, null));
        Assert.Equal(IptcChecksumState.Unavailable, IptcDigestReader.Compare(null, digest));
    }

    [Fact]
    public void ActualJpegXmpIptcConflictUsesDigestAndKeepsCandidates()
    {
        byte[] iim = [0x1c, 2, 55, 0, 8, 50, 48, 50, 52, 48, 49, 48, 50];
        var digest = MD5.HashData(iim);
        var xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:photoshop='http://ns.adobe.com/photoshop/1.0/' photoshop:DateCreated='2023-01-02'/></rdf:RDF></x:xmpmeta>";
        var app1 = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray().Concat(Encoding.UTF8.GetBytes(xmp)).ToArray();
        byte[] prefix = [0xff, 0xd8, 0xff, 0xe1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2)];
        var root = Directory.CreateTempSubdirectory("photosorter-iim-");
        try
        {
            var path = Path.Combine(root.FullName, "conflict.jpg");
            var extractor = new FileCreationDatetimeExtractor(new FileSystem());
            void Write() => File.WriteAllBytes(path, prefix.Concat(app1).Concat(JpegWithIim(iim, digest).Skip(2)).ToArray());
            Write();
            var original = extractor.Extract(path, false);
            Assert.Equal(MediaDateSource.Xmp, original.Selected!.Source);
            Assert.Contains(original.Candidates, c => c.Source == MediaDateSource.Iptc && c.Date == new DateOnly(2024, 1, 2));
            iim[12] = 51;
            Write();
            var changed = extractor.Extract(path, false);
            Assert.Equal(MediaDateSource.Iptc, changed.Selected!.Source);
            Assert.Equal(new DateOnly(2024, 1, 3), changed.OrganizationDate);
            Assert.Contains(changed.Diagnostics, d => d.Code == MediaDateDiagnosticCode.IptcChecksumMismatch);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void VideoPriorityExplicitThenUnspecifiedThenConvention()
    {
        var convention = MediaDateParser.FromUtc(MediaDateSource.QuickTime, "mvhd.creation_time", "integer",
            new DateTime(2022, 1, 1), MediaDateKind.Recording, TimeZoneCertainty.FormatConventionUtc);
        var unknown = Date(MediaDateSource.Avi, "2023-01-01T10:00:00", MediaDateKind.Recording);
        var explicitOffset = Date(MediaDateSource.FFmpeg, "2024-01-01T10:00:00+01:00", MediaDateKind.Recording);
        Assert.Equal(2024, MediaDateSelector.Select([convention, unknown, explicitOffset], true, false).OrganizationDate!.Value.Year);
        Assert.Equal(2023, MediaDateSelector.Select([convention, unknown], true, false).OrganizationDate!.Value.Year);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TiffDigestUsesPrimaryIimRatherThanDuplicatePhotoshopResource(bool primaryFirst)
    {
        byte[] primary = [0x1c, 2, 55, 0, 8, 50, 48, 50, 52, 48, 49, 48, 50];
        byte[] duplicate = (byte[])primary.Clone();
        duplicate[12] = 51;
        var resources = Resource(1028, duplicate).Concat(Resource(1061, MD5.HashData(primary))).ToArray();
        const int payloadStart = 8 + 2 + 2 * 12 + 4;
        var tiff = new byte[payloadStart + primary.Length + resources.Length];
        "II"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 2);
        WriteEntry(primaryFirst ? 10 : 22, 33723, primary.Length, payloadStart);
        WriteEntry(primaryFirst ? 22 : 10, 34377, resources.Length, payloadStart + primary.Length);
        primary.CopyTo(tiff, payloadStart);
        resources.CopyTo(tiff, payloadStart + primary.Length);
        using var stream = new MemoryStream(tiff);
        Assert.Equal(IptcChecksumState.Matches, IptcDigestReader.Read(stream, null));
        tiff[payloadStart + 12] = 52;
        Assert.Equal(IptcChecksumState.Mismatch, IptcDigestReader.Read(stream, null));

        void WriteEntry(int position, ushort tag, int length, int offset)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position + 2), 7);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(position + 4), (uint)length);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(position + 8), (uint)offset);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TiffSelectionUsesSameIimBlockAsDigest(bool primaryFirst)
    {
        byte[] primary = [0x1c, 2, 55, 0, 8, 50, 48, 50, 52, 48, 49, 48, 52];
        byte[] duplicate = [0x1c, 2, 55, 0, 8, 50, 48, 50, 52, 48, 49, 48, 51];
        byte[] oldPrimary = (byte[])primary.Clone();
        oldPrimary[12] = 50;
        var resources = Resource(1028, duplicate).Concat(Resource(1061, MD5.HashData(oldPrimary))).ToArray();
        const int payloadStart = 8 + 2 + 2 * 12 + 4;
        var tiff = new byte[payloadStart + primary.Length + resources.Length];
        "II"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 2);
        WriteEntry(primaryFirst ? 10 : 22, 33723, primary.Length, payloadStart);
        WriteEntry(primaryFirst ? 22 : 10, 34377, resources.Length, payloadStart + primary.Length);
        primary.CopyTo(tiff, payloadStart);
        resources.CopyTo(tiff, payloadStart + primary.Length);

        using var stream = new MemoryStream(tiff);
        var directories = MetadataExtractor.ImageMetadataReader.ReadMetadata(stream, "test.tiff");
        var candidates = new List<MediaDateCandidate>();
        var diagnostics = new List<MediaDateDiagnostic>();
        FileCreationDatetimeExtractor.CollectDirectories(directories, candidates, diagnostics);
        candidates.Add(MediaDateParser.Parse(MediaDateSource.Exif, "DateTimeOriginal",
            "2024:01:02 12:00:00", MediaDateKind.OriginalCapture));
        var checksum = IptcDigestReader.Read(stream, null);
        Assert.Equal(IptcChecksumState.Mismatch, checksum);
        var analysis = MediaDateSelector.Select(candidates, false, false, checksum, diagnostics);
        Assert.Equal(new DateOnly(2024, 1, 4), analysis.OrganizationDate);
        Assert.Equal(3, analysis.Candidates.Count);
        Assert.Contains(analysis.Candidates, c => c.IsSecondaryRepresentation &&
            c.Date == new DateOnly(2024, 1, 3) && c.SelectionStatus == DateSelectionStatus.Excluded &&
            c.ReasonCode == DateSelectionReason.SecondaryMetadataRepresentation);
        Assert.Contains(analysis.Diagnostics, d => d.Code == MediaDateDiagnosticCode.ConflictingCaptureDates);

        void WriteEntry(int position, ushort tag, int length, int offset)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(position + 2), 7);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(position + 4), (uint)length);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(position + 8), (uint)offset);
        }
    }

    [Theory]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31")]
    public void ExtremeCaptureDatesDoNotAbortReorderCalculation(string date)
    {
        var root = Directory.CreateTempSubdirectory("photosorter-boundary-");
        try
        {
            var path = Path.Combine(root.FullName, "boundary.jpg");
            var xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:photoshop='http://ns.adobe.com/photoshop/1.0/' photoshop:DateCreated='" + date + "'/></rdf:RDF></x:xmpmeta>";
            var app1 = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray().Concat(Encoding.UTF8.GetBytes(xmp)).ToArray();
            byte[] prefix = [0xff, 0xd8, 0xff, 0xe1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2)];
            File.WriteAllBytes(path, prefix.Concat(app1).Concat(new byte[] { 0xff, 0xd9 }).ToArray());
            var fs = new FileSystem();
            var calculator = new ImportPlanner(fs, new FileCreationDatetimeExtractor(fs), new Renamer());
            var destination = root.CreateSubdirectory("destination");
            var plan = calculator.Plan(new ImportOptions(root.FullName, destination.FullName, ImportMode.Copy, "%YYYY%/%MM%/%dd%", false));
            Assert.DoesNotContain(plan.Items, i => i.Action == ImportAction.Error);
            var request = Assert.Single(plan.Items);
            Assert.Equal(DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), request.DateAnalysis!.OrganizationDate);
        }
        finally { root.Delete(true); }
    }

    private static byte[] Movie(int version)
    {
        int width = version == 0 ? 4 : 8;
        var payload = new byte[4 + width * 2];
        payload[0] = (byte)version;
        var seconds = (ulong)(new DateTime(2024, 12, 31, 23, 45, 0) - new DateTime(1904, 1, 1)).TotalSeconds;
        if (width == 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), (uint)seconds);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), (uint)seconds + 86400);
        }
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(4), seconds);
            BinaryPrimitives.WriteUInt64BigEndian(payload.AsSpan(12), seconds + 86400);
        }
        return Atom("moov", Atom("mvhd", payload));
    }

    private static byte[] Atom(string type, byte[] payload)
    {
        var atom = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(atom, (uint)atom.Length);
        Encoding.Latin1.GetBytes(type).CopyTo(atom, 4);
        payload.CopyTo(atom, 8);
        return atom;
    }

    private static byte[] JpegWithIim(byte[] iim, byte[] digest)
    {
        var payload = "Photoshop 3.0\0"u8.ToArray().Concat(Resource(1028, iim)).Concat(Resource(1061, digest)).ToArray();
        return new byte[] { 0xff, 0xd8, 0xff, 0xed, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2) }
            .Concat(payload).Concat(new byte[] { 0xff, 0xd9 }).ToArray();
    }

    private static byte[] Resource(ushort id, byte[] bytes)
    {
        var resource = new byte[12 + bytes.Length + (bytes.Length & 1)];
        "8BIM"u8.CopyTo(resource);
        BinaryPrimitives.WriteUInt16BigEndian(resource.AsSpan(4), id);
        BinaryPrimitives.WriteUInt32BigEndian(resource.AsSpan(8), (uint)bytes.Length);
        bytes.CopyTo(resource, 12);
        return resource;
    }
}
