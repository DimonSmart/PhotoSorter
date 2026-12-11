using PhotoSorterEngine;
using System.IO.Abstractions;

namespace PhotoSorterEngineTests;

public class FFmpegSmokeTests
{
    [Fact]
    public void VideoMetadataAndThumbnail()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "smoke.mp4");
        var result = new FileCreationDatetimeExtractor(new FileSystem()).Extract(fixture, false);
        Assert.NotNull(result.Selected);
        Assert.Contains(result.Candidates, c => c.Source == MediaDateSource.FFmpeg && c.Date.HasValue);
        var frame = VideoPreview.ReadFirstFrame(fixture);
        Assert.True(frame.Width > 0 && frame.Height > 0);
        Assert.Equal((long)frame.Width * frame.Height * 4, frame.Rgba.LongLength);
    }
}
