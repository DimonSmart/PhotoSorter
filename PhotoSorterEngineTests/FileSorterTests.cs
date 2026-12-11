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
            var calculator = new ImportPlanner(fs, new FileCreationDatetimeExtractor(fs), new Renamer());
            var plan = calculator.Plan(new ImportOptions(source.FullName, destination.FullName,
                copy ? ImportMode.Copy : ImportMode.Move, @"%YYYY%\%MM%", false));
            Assert.DoesNotContain(plan.Items, i => i.Action == ImportAction.Error);
            var request = Assert.Single(plan.Items);
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Empty(Directory.GetFiles(destination.FullName, "*", SearchOption.AllDirectories));
            var result = new ImportExecutor(fs).Execute(plan);
            Assert.Equal(copy ? ImportStatus.Copied : ImportStatus.Moved, Assert.Single(result.Items).Status);
            Assert.Equal(original, File.ReadAllBytes(request.Destination!));
            Assert.Equal(copy, File.Exists(input));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
