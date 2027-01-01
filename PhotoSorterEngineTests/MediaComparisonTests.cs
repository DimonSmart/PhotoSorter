using System.IO.Abstractions;
using PhotoSorterEngine;

namespace PhotoSorterEngineTests;

public sealed class MediaComparisonTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("photosorter-media-comparison-");
    private readonly FileSystem fs = new();
    private string Source => Directory.CreateDirectory(Path.Combine(root.FullName, "source")).FullName;
    private string Destination => Directory.CreateDirectory(Path.Combine(root.FullName, "library")).FullName;
    private string Put(string fixture, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Comparison", fixture), path);
        return path;
    }
    private ImportPlan Plan(ImportMode mode = ImportMode.Copy, string pattern = "%YYYY%/%MM%/%dd%", bool fallback = false) =>
        new ImportPlanner(fs, new FileCreationDatetimeExtractor(fs), new Renamer())
            .Plan(new(Source, Destination, mode, pattern, fallback));

    [Theory]
    [InlineData("original.jpg", ImportReason.IdenticalContent, ImportAction.SkipIdentical, MediaMatchKind.IdenticalFile)]
    [InlineData("metadata.jpg", ImportReason.SameImage, ImportAction.SkipVisualDuplicate, MediaMatchKind.SamePixels)]
    [InlineData("orientation.jpg", ImportReason.RotatedImage, ImportAction.SkipVisualDuplicate, MediaMatchKind.RotatedPixels)]
    [InlineData("reencoded.jpg", ImportReason.ReencodedImage, ImportAction.SkipVisualDuplicate, MediaMatchKind.Reencoded)]
    [InlineData("rotated-reencoded.jpg", ImportReason.RotatedImage, ImportAction.SkipVisualDuplicate, MediaMatchKind.Reencoded)]
    public void ReimportFindsRenamedOriginalInCommentFolder(string fixture, ImportReason reason, ImportAction action, MediaMatchKind matchKind)
    {
        var input = Put("original.jpg", Source, "IMG_1234.jpg");
        var existing = Put(fixture, Path.Combine(Destination, "2024", "03", "10_Trip"), "IMG_1234_comment.jpg");
        var plan = Plan(pattern: "%YYYY%/%MM%/%dd%%Comment%");
        var item = Assert.Single(plan.Items);
        Assert.Equal(action, item.Action);
        Assert.Equal(reason, item.Reason);
        Assert.Equal(matchKind, item.Match!.Kind);
        Assert.Equal(existing, item.Destination);
        Assert.Equal(existing, item.Match.Path);
        var result = Assert.Single(new ImportExecutor(fs).Execute(plan).Items);
        Assert.Equal(action == ImportAction.SkipIdentical ? ImportStatus.SkippedIdentical : ImportStatus.SkippedVisualDuplicate, result.Status);
        Assert.True(File.Exists(input)); Assert.True(File.Exists(existing));
        Assert.Single(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(ImportMode.Copy)]
    [InlineData(ImportMode.Move)]
    public void LosslessQuarterTurnSkipsAndNeverDeletesNonIdenticalSource(ImportMode mode)
    {
        string input = Put("original.png", Source, "IMG_1234.png");
        string target = Put("rotated.png", Destination, "IMG_1234.png");
        var plan = Plan(mode, "", fallback: true);
        var item = Assert.Single(plan.Items);
        Assert.Equal(ImportAction.SkipVisualDuplicate, item.Action);
        Assert.Equal(MediaMatchKind.RotatedPixels, item.Match!.Kind);
        Assert.Equal(90, item.Match.RotationDegrees);
        Assert.Equal(target, item.Destination);
        var result = Assert.Single(new ImportExecutor(fs).Execute(plan).Items);
        Assert.Equal(ImportStatus.SkippedVisualDuplicate, result.Status);
        Assert.False(result.SourceRemoved);
        Assert.True(File.Exists(input)); Assert.True(File.Exists(target));
    }

    [Fact]
    public void SimilarWithoutCaptureMetadataIsNotSkipped()
    {
        Put("original.jpg", Source, "IMG_1234.jpg");
        var existing = Put("no-metadata.jpg", Destination, "IMG_1234.jpg");
        var original = File.ReadAllBytes(existing);
        var item = Assert.Single(Plan(pattern: "").Items);
        Assert.Equal(ImportAction.Copy, item.Action);
        Assert.Equal(MediaMatchKind.PossibleMatch, item.Match!.Kind);
        Assert.Contains(item.Diagnostics, d => d.Code == ImportDiagnosticCode.PossibleDuplicate && !d.IsError);
        Assert.NotEqual(existing, item.Destination);
        Assert.Equal(original, File.ReadAllBytes(existing));
    }

    [Fact]
    public void LocalEditAndUnrelatedPrefixAreNotSkipped()
    {
        Put("original.jpg", Source, "IMG_1234.jpg");
        var different = Put("different.jpg", Destination, "IMG_1234.jpg");
        Put("original.jpg", Destination, "IMG_12345.jpg");
        var plan = Plan(pattern: "");
        var item = Assert.Single(plan.Items);
        Assert.Equal(ImportAction.Copy, item.Action);
        Assert.True(item.NameConflictResolved);
        Assert.Null(item.Match);
        Assert.NotEqual(different, item.Destination);
        Assert.Equal(ImportStatus.Copied, Assert.Single(new ImportExecutor(fs).Execute(plan).Items).Status);
        Assert.Equal(3, Directory.GetFiles(Destination).Length);
    }

    [Fact]
    public void ModifiedVisualMatchRequiresReplanningAndPreservesSourceEvenInMoveMode()
    {
        var input = Put("original.jpg", Source, "IMG_1234.jpg");
        var target = Put("orientation.jpg", Destination, "IMG_1234.jpg");
        var plan = Plan(ImportMode.Move, "");
        Assert.Equal(ImportAction.SkipVisualDuplicate, Assert.Single(plan.Items).Action);
        File.AppendAllText(target, "changed");
        var result = Assert.Single(new ImportExecutor(fs).Execute(plan).Items);
        Assert.Equal(ImportStatus.RequiresReplanning, result.Status);
        Assert.True(File.Exists(input));
    }

    public void Dispose() => root.Delete(true);
}
