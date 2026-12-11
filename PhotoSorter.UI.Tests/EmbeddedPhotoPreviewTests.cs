using PhotoSorter.Workbench;
using Xunit;

namespace PhotoSorter.UI.Tests;

public class EmbeddedPhotoPreviewTests
{
    [Fact]
    public void ReadsEmbeddedJpegAndRejectsOutOfBoundsLength()
    {
        var jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Canon_40D.jpg"));
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)'I'); writer.Write((byte)'I'); writer.Write((ushort)42); writer.Write(8u);
        writer.Write((ushort)2);
        writer.Write((ushort)513); writer.Write((ushort)4); writer.Write(1u); writer.Write(38u);
        writer.Write((ushort)514); writer.Write((ushort)4); writer.Write(1u); writer.Write((uint)jpeg.Length);
        writer.Write(0u);
        writer.Write(jpeg);
        Assert.Equal(jpeg, EmbeddedPhotoPreview.ReadTiffJpeg(data));
        data.Position = 30;
        writer.Write(uint.MaxValue);
        Assert.Null(EmbeddedPhotoPreview.ReadTiffJpeg(data));
    }

    [Fact]
    public void RejectsNonTiffAndTruncatedHeaders()
    {
        Assert.Null(EmbeddedPhotoPreview.ReadTiffJpeg(new MemoryStream([1, 2, 3])));
        Assert.Null(EmbeddedPhotoPreview.ReadTiffJpeg(new MemoryStream(new byte[8])));
    }
}
