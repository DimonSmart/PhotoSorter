namespace PhotoSorter.Workbench;

public static class PreviewGridLayout
{
    public const double CardWidth = 154;
    // Leave room for the vertical scrollbar and list container padding.
    public static int Columns(double width) => double.IsFinite(width)
        ? Math.Max(1, (int)Math.Floor((width - 24) / CardWidth)) : 1;
}
