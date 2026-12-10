using PhotoSorterEngine;
using System.IO.Abstractions;
using System.Runtime.InteropServices;

namespace PhotoSorterEngineTests;

public class FFmpegSmokeTests
{
    [Fact]
    public void WindowsVideoMetadata()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            Assert.Skip("The pinned FFmpeg 6 shared distribution is provided for Windows x64 only.");

        var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "smoke.mp4");
        var result = new FileCreationDatetimeExtractor(new FileSystem()).Extract(fixture, false);
        Assert.NotNull(result.Selected);
        Assert.Contains(result.Candidates, c => c.Source == MediaDateSource.FFmpeg && c.Date.HasValue);
    }
}
