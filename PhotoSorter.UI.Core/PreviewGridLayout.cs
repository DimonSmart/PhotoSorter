namespace PhotoSorter.Workbench;

public static class PreviewGridLayout
{
    public const double CardWidth = 154;
    // Leave room for the vertical scrollbar and list container padding.
    public static int Columns(double width, double cardWidth = CardWidth) => double.IsFinite(width) && cardWidth > 0
        ? Math.Max(1, (int)Math.Floor((width - 24) / cardWidth)) : 1;
}
