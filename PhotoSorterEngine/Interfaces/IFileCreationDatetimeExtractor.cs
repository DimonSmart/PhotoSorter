namespace PhotoSorterEngine.Interfaces;

public interface IFileCreationDatetimeExtractor
{
    MediaDateAnalysis Extract(string fileName, bool UseFileCreationDateIfNoExif);
}
