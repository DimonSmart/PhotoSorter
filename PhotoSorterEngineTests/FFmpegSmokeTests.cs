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
            Assert.Skip("Bundled FFmpeg 5 binaries are provided for Windows x64 only.");

        var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "smoke.mp4");
        var result = new FileCreationDatetimeExtractor(new FileSystem()).Extract(fixture, false);
        Assert.True(result.IsSuccess, result.IsSuccess ? null : result.Error.ToString());
    }
}
