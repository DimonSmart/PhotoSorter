using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PhotoSorter.Workbench;
using PhotoSorterEngine;
using SkiaSharp;
using System.Runtime.InteropServices;

namespace PhotoSorter.UI.Uno;

internal sealed record ImageRequest(string Path, FileSnapshot Snapshot, bool Photo, int MaxPixels);

internal static class PreviewImages
{
    private static readonly ThumbnailCache<ImageRequest, byte[]> cache = new(Decode, 192, 3, 64L * 1024 * 1024, data => data.LongLength);
    private const int ViewerLimit = 4096;
    private const long MaximumDecodedPixels = 20_000_000;

    public static async Task<BitmapImage?> LoadAsync(FileRow row, int limit, CancellationToken token)
    {
        if (row.Item.SourceSnapshot is not { } snapshot || row.Item.Reason == ImportReason.InvalidPath) return null;
        var data = await cache.LoadAsync(new(row.ImagePath, snapshot, row.IsPhoto, limit > 0 ? Math.Min(limit, ViewerLimit) : ViewerLimit), token, limit > 0);
        token.ThrowIfCancellationRequested();
        if (data is null) return null;
        using var memory = new MemoryStream(data, writable: false);
        using var stream = memory.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        token.ThrowIfCancellationRequested();
        return bitmap;
    }

    private static byte[]? Decode(ImageRequest request)
    {
        // Never open paths rejected by the plan. Check the planned snapshot again before reading.
        var info = new FileInfo(request.Path);
        if (!info.Exists || info.Length != request.Snapshot.Length ||
            info.LastWriteTimeUtc != request.Snapshot.LastWriteUtc ||
            info.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint)) return null;
        using var source = request.Photo ? DecodePhoto(request) : DecodeVideo(request.Path, request.MaxPixels);
        if (source is null) return null;
        if (request.MaxPixels <= 0 || Math.Max(source.Width, source.Height) <= request.MaxPixels)
        {
            using var encoded = source.Encode(SKEncodedImageFormat.Png, 100);
            return encoded?.ToArray();
        }
        var scale = (double)request.MaxPixels / Math.Max(source.Width, source.Height);
        using var resized = new SKBitmap(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, new SKRect(0, 0, resized.Width, resized.Height), new SKSamplingOptions(SKFilterMode.Linear));
        }
        using var result = resized.Encode(SKEncodedImageFormat.Png, 100);
        return result?.ToArray();
    }

    private static SKBitmap? DecodePhoto(ImageRequest request)
    {
        using var stream = File.OpenRead(request.Path);
        using var codec = SKCodec.Create(stream);
        if (codec is not null)
        {
            var decoded = DecodeCodec(codec, request.MaxPixels);
            if (decoded is not null) return decoded;
        }
        if (Path.GetExtension(request.Path).Equals(".dng", StringComparison.OrdinalIgnoreCase))
        {
            using var raw = File.OpenRead(request.Path);
            var jpeg = EmbeddedPhotoPreview.ReadTiffJpeg(raw);
            if (jpeg is not null)
            {
                using var preview = new MemoryStream(jpeg, writable: false);
                using var previewCodec = SKCodec.Create(preview);
                if (previewCodec is not null) return DecodeCodec(previewCodec, request.MaxPixels);
            }
        }
        if (Path.GetExtension(request.Path).Equals(".heic", StringComparison.OrdinalIgnoreCase))
            return DecodeVideo(request.Path, request.MaxPixels);
        return null;
    }

    private static SKBitmap? DecodeCodec(SKCodec codec, int maxPixels)
    {
        var info = codec.Info;
        if (maxPixels > 0 && Math.Max(info.Width, info.Height) > maxPixels)
        {
            var size = codec.GetScaledDimensions((float)maxPixels / Math.Max(info.Width, info.Height));
            info = new SKImageInfo(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        }
        if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > MaximumDecodedPixels) return null;
        var decoded = SKBitmap.Decode(codec, info);
        if (decoded is null || codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return decoded;
        using (decoded)
        {
            var origin = codec.EncodedOrigin;
            bool swapped = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
                SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            var oriented = new SKBitmap(swapped ? decoded.Height : decoded.Width, swapped ? decoded.Width : decoded.Height);
            using var canvas = new SKCanvas(oriented);
            canvas.Clear(SKColors.Transparent);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: canvas.Translate(decoded.Width, 0); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: canvas.Translate(decoded.Width, decoded.Height); canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: canvas.Translate(0, decoded.Height); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: canvas.Translate(decoded.Height, 0); canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: canvas.Translate(decoded.Height, decoded.Width); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
                case SKEncodedOrigin.LeftBottom: canvas.Translate(0, decoded.Width); canvas.RotateDegrees(-90); break;
            }
            canvas.DrawBitmap(decoded, new SKRect(0, 0, decoded.Width, decoded.Height), new SKSamplingOptions(SKFilterMode.Linear));
            return oriented;
        }
    }

    private static SKBitmap? DecodeVideo(string path, int maxPixels)
    {
        var frame = VideoPreview.ReadFirstFrame(path, maxPixels);
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Rgba.LongLength != (long)frame.Width * frame.Height * 4) return null;
        var bitmap = new SKBitmap(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        Marshal.Copy(frame.Rgba, 0, bitmap.GetPixels(), frame.Rgba.Length);
        return bitmap;
    }
}

public sealed class PreviewThumbnail : UserControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(FileRow), typeof(PreviewThumbnail), new PropertyMetadata(null, OnRowChanged));
    public FileRow? Row { get => (FileRow?)GetValue(RowProperty); set => SetValue(RowProperty, value); }
    public int PixelLimit { get; set; } = 256;
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock placeholder = new() { Text = "—", HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private CancellationTokenSource? active;
    private bool loaded;

    public PreviewThumbnail()
    {
        var grid = new Grid();
        grid.Children.Add(placeholder);
        grid.Children.Add(image);
        Content = grid;
        Loaded += (_, _) => { loaded = true; Refresh(); };
        Unloaded += (_, _) => { loaded = false; Refresh(); };
    }

    private static void OnRowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((PreviewThumbnail)sender).Refresh();

    private async void Refresh()
    {
        active?.Cancel();
        active = null;
        image.Source = null;
        placeholder.Visibility = Visibility.Visible;
        if (!loaded || Row is not { } row) { placeholder.Text = "—"; return; }
        placeholder.Text = row.IsPhoto ? "Loading photo…" : "Loading video…";
        using var cts = new CancellationTokenSource();
        active = cts;
        try
        {
            var bitmap = await PreviewImages.LoadAsync(row, PixelLimit, cts.Token);
            if (!ReferenceEquals(active, cts) || cts.IsCancellationRequested) return;
            if (bitmap is null) { placeholder.Text = row.IsPhoto ? "Photo unavailable" : "Video"; return; }
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (ReferenceEquals(active, cts)) placeholder.Text = row.IsPhoto ? "Photo unavailable" : "Video";
        }
        finally { if (ReferenceEquals(active, cts)) active = null; }
    }
}
