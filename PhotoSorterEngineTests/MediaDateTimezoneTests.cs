using System.IO.Abstractions;
using PhotoSorterEngine;

namespace PhotoSorterEngineTests;

[CollectionDefinition("Process timezone", DisableParallelization = true)]
public class ProcessTimezoneCollection { }

[Collection("Process timezone")]
public class MediaDateTimezoneTests
{
    [Fact]
    public void T20_ActualProcessTimezoneDoesNotChangeDates()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("TZ environment controls the process local timezone on Unix; Windows timezone changes are machine-wide.");

        var old = Environment.GetEnvironmentVariable("TZ");
        try
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "Canon", "Canon_40D.jpg");
            var extractor = new FileCreationDatetimeExtractor(new FileSystem());
            MediaDateAnalysis? first = null;
            foreach (var zone in new[] { "Pacific/Honolulu", "Asia/Tokyo" })
            {
                Environment.SetEnvironmentVariable("TZ", zone);
                TimeZoneInfo.ClearCachedData();
                Assert.Equal(zone, TimeZoneInfo.Local.Id);
                var actual = extractor.Extract(fixture, false);
                Assert.Equal(new DateOnly(2008, 5, 30), actual.OrganizationDate);
                Assert.Null(actual.Selected!.UtcOffset);
                var nearMidnight = MediaDateParser.Parse(MediaDateSource.Xmp, "photoshop:DateCreated",
                    "2024-12-31T23:45:00+03:00", MediaDateKind.OriginalCapture);
                Assert.Equal(new DateOnly(2024, 12, 31), nearMidnight.Date);
                Assert.Equal(TimeSpan.FromHours(3), nearMidnight.UtcOffset);
                if (first is not null) Assert.Equal(first.Candidates.ToArray(), actual.Candidates.ToArray());
                first = actual;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", old);
            TimeZoneInfo.ClearCachedData();
        }
    }
}
