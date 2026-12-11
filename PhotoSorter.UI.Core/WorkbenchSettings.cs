using System.Globalization;
using System.Text.Json;
using PhotoSorterEngine;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorter.Workbench;

public sealed record WorkbenchSettings
{
    public int Version { get; init; } = 1;
    public string Source { get; init; } = "";
    public string Destination { get; init; } = "";
    public ImportMode Mode { get; init; } = ImportMode.Copy;
    public string Pattern { get; init; } = "%YYYY%/%MM%";
    public string Culture { get; init; } = CultureInfo.CurrentCulture.Name;
    public bool Fallback { get; init; } = true;
    public MediaType Media { get; init; } = MediaType.All;
    public string Sidecars { get; init; } = "";
    public bool Preview { get; init; } = true;
    public double LeftWidth { get; init; } = 0.19;
    public double RightWidth { get; init; } = 0.26;
    public int WindowWidth { get; init; } = 1200;
    public int WindowHeight { get; init; } = 800;

    public (int Width, int Height) WindowSizeForDisplay(uint displayWidth, uint displayHeight)
    {
        static int Fit(int requested, int minimum, int maximum, uint displaySize)
        {
            var size = Math.Clamp(requested, minimum, maximum);
            return displaySize > 0 && size > displaySize ? (int)(displaySize * 0.9) : size;
        }

        return (Fit(WindowWidth, 640, 3840, displayWidth), Fit(WindowHeight, 480, 2160, displayHeight));
    }

    public ImportOptions ToOptions()
    {
        if (string.IsNullOrWhiteSpace(Source) || !Directory.Exists(Source))
            throw new ArgumentException("Source directory is unavailable.");
        if (string.IsNullOrWhiteSpace(Destination) || !Directory.Exists(Destination))
            throw new ArgumentException("Destination directory is unavailable.");
        return new(Source, Destination, Mode, Pattern, Fallback,
            Sidecars.Split([',', ';', ' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries), Media, Culture);
    }
}

public sealed class SettingsStore(string path)
{
    public static SettingsStore Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoSorter", "workbench.json"));
    public WorkbenchSettings Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<WorkbenchSettings>(File.ReadAllText(path));
            return value is { Version: 1, Source: not null, Destination: not null, Pattern: not null, Culture: not null, Sidecars: not null }
                && Enum.IsDefined(value.Mode) && Enum.IsDefined(value.Media)
                && double.IsFinite(value.LeftWidth) && double.IsFinite(value.RightWidth)
                && IsCultureValid(value.Culture) ? value : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    private static bool IsCultureValid(string culture)
    {
        try { _ = CultureInfo.GetCultureInfo(culture); return true; }
        catch (CultureNotFoundException) { return false; }
    }

    public void Save(WorkbenchSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public interface IFolderSelection
{
    Task<string?> PickAsync();
}
