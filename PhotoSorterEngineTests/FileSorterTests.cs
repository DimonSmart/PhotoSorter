using DimonSmart.FileByContentComparer;
using PhotoSorterEngine;
using System.IO.Abstractions;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorterEngineTests;

public class FileReorderCalculatorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FileSorterPositiveTest(bool copy)
    {
        var root = Directory.CreateTempSubdirectory("photosorter-");
        try
        {
            var source = root.CreateSubdirectory("source");
            var destination = root.CreateSubdirectory("destination");
            var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "Canon", "Canon_40D.jpg");
            var input = Path.Combine(source.FullName, "photo.jpg");
            File.Copy(fixture, input);
            var original = File.ReadAllBytes(input);
            var fs = new FileSystem();
            var calculator = new FileReorderCalculator(new Renamer(), new FileCreationDatetimeExtractor(fs));
            var plan = calculator.Calculate(new FileEnumerator().EnumerateFiles(source.FullName, MediaType.All),
                new ReorderParameters(destination.FullName, @"%YYYY%\%MM%", false));
            Assert.Empty(plan.Errors);
            var request = Assert.Single(plan.FileReorderRequests);
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Empty(Directory.GetFiles(destination.FullName, "*", SearchOption.AllDirectories));
            var mover = new FileReorderer(new FileByContentComparer(), fs);
            mover.Reorder(new FileReorderParameters { UseCopyInsteadOfMove = copy, ComplimentaryFileExtensionsToDelete = [] }, request);
            Assert.Equal(original, File.ReadAllBytes(request.DestinationFileName));
            Assert.Equal(copy, File.Exists(input));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
