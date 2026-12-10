namespace PhotoSorterEngine;

public record FileReorderError(string OriginalFileName, string Error)
{
    public MediaDateAnalysis? DateAnalysis { get; init; }
}
