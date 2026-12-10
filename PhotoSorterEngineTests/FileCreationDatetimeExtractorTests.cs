using FluentAssertions;
using PhotoSorterEngine;
using PhotoSorterEngine.Interfaces;
using System.Globalization;

namespace PhotoSorterEngineTests
{

    public class FileCreationDatetimeExtractorTests : TestsBase
    {
        private readonly IFileCreationDatetimeExtractor _fileCreationDatetimeExtractor;

        public FileCreationDatetimeExtractorTests(ITestOutputHelper testOutputHelper, IFileCreationDatetimeExtractor fileCreationDatetimeExtractor) : base(testOutputHelper)
        {
            _fileCreationDatetimeExtractor = fileCreationDatetimeExtractor;
        }

        // These are the actual EXIF 0x9003 values. The previous expectations
        // for Canon, Nikon and Sony came from IFD0 0x0132 (modification).
        [Theory]
        [InlineData(@"TestData\Canon\Canon_40D.jpg", @"2008-05-30T15:56:01.0000000")]
        [InlineData(@"TestData\Canon\canon_hdr_YES.jpg", @"2015-02-09T22:48:10.0000000")]
        [InlineData(@"TestData\jolla.jpg", @"2014-09-21T16:00:56.0000000")]
        [InlineData(@"TestData\Nikon_D70.jpg", @"2008-03-15T09:52:01.0000000")]
        [InlineData(@"TestData\Sony\Sony_HDR-HC3.jpg", @"2007-06-15T04:42:32.0000000")]
        [InlineData(@"TestData\IMG_20220903_144139_00_042.insp", @"2022-09-03T14:41:39.0000000")]
        public void ExtractFileDateOkTest(string sourceFileName, string datetime)
        {
            var expectedDateTime = DateTime.Parse(datetime, null, DateTimeStyles.RoundtripKind);
            var fixture = Path.Combine(AppContext.BaseDirectory, sourceFileName.Replace('\\', Path.DirectorySeparatorChar));
            var result = _fileCreationDatetimeExtractor.Extract(fixture, false);
            result.Selected.Should().NotBeNull();
            result.Selected!.Source.Should().Be(MediaDateSource.Exif);
            result.Selected.SemanticKind.Should().Be(MediaDateKind.OriginalCapture);
            result.Selected!.Date.Should().Be(DateOnly.FromDateTime(expectedDateTime));
            result.Selected.Time.Should().NotBeNull();
            // Legacy fixtures assert the original second, but may also contain subsecond metadata.
            (result.Selected.Time!.Value.Ticks / TimeSpan.TicksPerSecond).Should().Be(TimeOnly.FromDateTime(expectedDateTime).Ticks / TimeSpan.TicksPerSecond);
        }

        [Theory]
        [InlineData(@"TestData\Canon\Canon_40D.jpg", "2008:07:31 10:38:11")]
        [InlineData(@"TestData\Canon\canon_hdr_YES.jpg", "2015:02:26 04:20:24")]
        [InlineData(@"TestData\Nikon_D70.jpg", "2008:07:31 10:03:44")]
        [InlineData(@"TestData\Sony\Sony_HDR-HC3.jpg", "2008:07:31 17:20:21")]
        public void LegacyModificationDateRemainsVisible(string file, string raw)
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, file.Replace('\\', Path.DirectorySeparatorChar));
            var analysis = _fileCreationDatetimeExtractor.Extract(fixture, false);
            analysis.Candidates.Should().Contain(c => c.Source == MediaDateSource.Exif &&
                c.TagName == "DateTime" && c.RawValue.StartsWith(raw, StringComparison.Ordinal) &&
                c.SelectionStatus == DateSelectionStatus.Excluded);
        }
    }
}