using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.IO.Abstractions;
using System.Text;
using PhotoSorterEngine;
using PhotoSorterEngine.Interfaces;
using Xunit;

namespace PhotoSorterEngineTests;

public sealed class ImportPlanTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("photosorter-plan-");
    private readonly FileSystem fs = new();
    private readonly Dates dates = new();
    private string Source => Directory.CreateDirectory(Path.Combine(root.FullName, "source")).FullName;
    private string Destination => Directory.CreateDirectory(Path.Combine(root.FullName, "destination")).FullName;
    private string Put(string dir, string relative, string data = "original")
    {
        var path = Path.GetFullPath(Path.Combine(dir, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, data);
        return path;
    }
    private ImportOptions Options(ImportMode mode = ImportMode.Move, string pattern = "%YYYY%/%MM%/%dd%",
        string[]? sidecars = null, string? source = null, string? destination = null) =>
        new(source ?? Source, destination ?? Destination, mode, pattern, false, sidecars);
    private ImportPlan Plan(ImportOptions? options = null, CancellationToken token = default, IProgress<ImportProgress>? progress = null) =>
        new ImportPlanner(fs, dates, new Renamer()).Plan(options ?? Options(), progress, token);
    private ImportResult Execute(ImportPlan plan, CancellationToken token = default, IProgress<ImportProgress>? progress = null) =>
        new ImportExecutor(fs).Execute(plan, progress, token);
    private string Target(string name) => Path.Combine(Destination, "2024", "03", "10", name);
    private sealed class Dates : IFileCreationDatetimeExtractor
    {
        public int Count;
        public MediaDateAnalysis Extract(string path, bool fallback)
        {
            Count++;
            if (Path.GetFileName(path).StartsWith("nodate")) return new(null, [], [new(MediaDateDiagnosticCode.NoSuitableDate, "No date")]);
            if (Path.GetFileName(path).StartsWith("bad")) return new(null, [], [new(MediaDateDiagnosticCode.FileReadFailed, "Read failed")]);
            var c = new MediaDateCandidate(1, MediaDateSource.Exif, "DateTimeOriginal", "2024:03:10", new DateOnly(2024, 3, 10),
                new TimeOnly(23, 50), TimeSpan.FromHours(-8), MediaDateKind.OriginalCapture, TimeZoneCertainty.ExplicitOffset,
                DateSelectionStatus.Selected, DateSelectionReason.PreferredCaptureSource);
            var other = c with { Id = 2, TagName = "Other", SelectionStatus = DateSelectionStatus.Excluded, ReasonCode = DateSelectionReason.ModificationNotAllowed };
            return new(c, [c, other], []);
        }
    }

    private sealed class InlineProgress(Action<ImportProgress> report) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress p) => report(p);
    }

    [Theory]
    [InlineData(ImportMode.Copy, ImportStatus.Copied)]
    [InlineData(ImportMode.Move, ImportStatus.Moved)]
    public void ReadOnlyPreviewAndExactExecution(ImportMode mode, ImportStatus expected)
    {
        var input = Put(Source, "sub/PHOTO.JPG");
        var plan = Plan(Options(mode));
        var item = Assert.Single(plan.Items);
        Assert.Equal(Target("PHOTO.JPG"), item.Destination);
        Assert.Equal("original", File.ReadAllText(input));
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
        Assert.Equal(2, item.DateAnalysis!.Candidates.Count);
        Assert.Equal(TimeSpan.FromHours(-8), item.DateAnalysis.Selected!.UtcOffset);
        Assert.Equal(expected, Assert.Single(Execute(plan).Items).Status);
        Assert.Equal("original", File.ReadAllText(item.Destination!));
        Assert.Equal(mode == ImportMode.Copy, File.Exists(input));
        Assert.Equal(1, dates.Count);
    }

    [Fact]
    public void ExistingCommentAndOneDayToleranceArePreserved()
    {
        var input = Put(Source, "2024/Trip 09 evening/photo.jpg");
        var plan = Plan(Options(pattern: "%YYYY%/%comment%%dd%%COMMENT%", destination: Source));
        Assert.Equal(ImportAction.AlreadyInPlace, Assert.Single(plan.Items).Action);
        Assert.Equal(ImportStatus.AlreadyInPlace, Assert.Single(Execute(plan).Items).Status);
        Assert.True(File.Exists(input));
        Assert.Single(Directory.GetFiles(Source, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void CommentCannotMatchAcrossFolderBoundaries()
    {
        var input = Put(Source, "2024/trip/10/photo.jpg");
        var plan = Plan(Options(pattern: "%YYYY%/%Comment%%dd%", destination: Source));
        Assert.Equal(ImportAction.Move, Assert.Single(plan.Items).Action);
        Assert.Equal(ImportStatus.Moved, Assert.Single(Execute(plan).Items).Status);
        Assert.False(File.Exists(input));
    }

    [Theory]
    [InlineData(ImportMode.Copy, ImportAction.SkipIdentical, ImportStatus.SkippedIdentical)]
    [InlineData(ImportMode.Move, ImportAction.RemoveDuplicateSource, ImportStatus.DuplicateRemoved)]
    public void IdenticalDestinationPreservesOrRemovesSource(ImportMode mode, ImportAction action, ImportStatus status)
    {
        var input = Put(Source, "photo.jpg");
        var sidecar = Put(Source, "photo.xmp");
        var target = Put(Destination, "2024/03/10/photo.jpg");
        var plan = Plan(Options(mode, sidecars: ["xmp"]));
        Assert.Equal(action, Assert.Single(plan.Items).Action);
        Assert.Equal(status, Assert.Single(Execute(plan).Items).Status);
        Assert.Equal(mode == ImportMode.Copy, File.Exists(input));
        Assert.Equal("original", File.ReadAllText(target));
        Assert.True(File.Exists(sidecar));
    }

    [Fact]
    public void DeterministicConflictWithExistingFileDirectoryAndOtherPlanItems()
    {
        Put(Source, "a/photo.jpg", "a");
        Put(Source, "b/photo.jpg", "b");
        Put(Destination, "2024/03/10/photo.jpg", "existing");
        Directory.CreateDirectory(Target("photo_1.jpg"));
        var plan = Plan();
        Assert.Equal(new[] { Target("photo_2.jpg"), Target("photo_3.jpg") }, plan.Items.Select(i => i.Destination));
        Assert.All(plan.Items, i => Assert.True(i.NameConflictResolved));
        Assert.Equal(plan.Items.Select(i => i.Destination), Plan().Items.Select(i => i.Destination));
        Assert.All(Execute(plan).Items, i => Assert.Equal(ImportStatus.Moved, i.Status));
        Assert.Equal("existing", File.ReadAllText(Target("photo.jpg")));
        Assert.Equal("a", File.ReadAllText(Target("photo_2.jpg")));
        Assert.Equal("b", File.ReadAllText(Target("photo_3.jpg")));
    }

    [Fact]
    public void AlreadyInPlaceIsNotRenamedDuringReorganization()
    {
        var existing = Put(Source, "2024/03/10/photo.jpg", "existing");
        Put(Source, "a/photo.jpg", "other");
        var plan = Plan(Options(destination: Source));
        Assert.Contains(plan.Items, i => i.Action == ImportAction.AlreadyInPlace && i.Source == existing);
        Assert.Contains(plan.Items, i => i.NameConflictResolved && i.Destination!.EndsWith("photo_1.jpg"));
        Execute(plan);
        Assert.Equal("existing", File.ReadAllText(existing));
    }

    [Theory]
    [InlineData(ImportMode.Copy)]
    [InlineData(ImportMode.Move)]
    public void SidecarsOnlyRemovedAfterMove(ImportMode mode)
    {
        Put(Source, "photo.jpg");
        var sidecar = Put(Source, "photo.XMP");
        var other = Put(Source, "other.xmp");
        var plan = Plan(Options(mode, sidecars: [".xmp"]));
        Assert.Equal(mode == ImportMode.Move ? 1 : 0, Assert.Single(plan.Items).Sidecars.Length);
        Execute(plan);
        Assert.Equal(mode == ImportMode.Copy, File.Exists(sidecar));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void SourceMediaCannotBeADeletedSidecar()
    {
        Put(Source, "photo.jpg");
        Put(Source, "photo.png");
        var sidecar = Put(Source, "photo.xmp");
        var plan = Plan(Options(sidecars: ["png", "jpg", "xmp"]));
        Assert.Single(plan.Items.SelectMany(i => i.Sidecars));
        Assert.All(Execute(plan).Items, i => Assert.Equal(ImportStatus.Moved, i.Status));
        Assert.False(File.Exists(sidecar));
        Assert.True(File.Exists(Target("photo.png")));
    }

    [Fact]
    public void MissingDateAndReadFailureDoNotDisappear()
    {
        Put(Source, "nodate.jpg");
        Put(Source, "bad.jpg");
        Put(Source, "good.jpg");
        var plan = Plan();
        Assert.Equal(3, plan.Items.Length);
        Assert.Contains(plan.Items, i => i.Action == ImportAction.Skip && i.Reason == ImportReason.NoDate);
        Assert.Contains(plan.Items, i => i.Action == ImportAction.Error && i.Reason == ImportReason.FileReadFailed);
        var result = Execute(plan);
        Assert.Equal(3, result.Items.Length);
        Assert.Equal(3, result.Statistics.Values.Sum());
        Assert.Contains(result.Items, i => i.Status == ImportStatus.Moved);
    }

    [Fact]
    public void ChangedSourceAndOccupiedDestinationNeverOverwriteOrRename()
    {
        var a = Put(Source, "a.jpg");
        var b = Put(Source, "b.jpg");
        var sidecar = Put(Source, "b.xmp");
        Put(Source, "c.jpg");
        var plan = Plan(Options(sidecars: ["xmp"]));
        File.AppendAllText(a, "changed");
        var target = Put(Destination, "2024/03/10/b.jpg", "new");
        var result = Execute(plan);
        Assert.Equal(2, result.Items.Count(i => i.Status == ImportStatus.RequiresReplanning));
        Assert.Equal("new", File.ReadAllText(target));
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
        Assert.True(File.Exists(sidecar));
        Assert.False(File.Exists(Target("b_1.jpg")));
        Assert.True(File.Exists(Target("c.jpg")));
    }

    [Fact]
    public void ChangedDuplicateAndFailedDependencyPreserveSource()
    {
        var a = Put(Source, "a/photo.jpg");
        var b = Put(Source, "b/photo.jpg");
        var c = Put(Source, "c.jpg");
        var target = Put(Destination, "2024/03/10/c.jpg");
        var plan = Plan();
        Assert.NotNull(plan.Items.Single(i => i.Source == b).DependsOn);
        File.AppendAllText(a, "changed");
        File.AppendAllText(target, "different");
        var result = Execute(plan);
        Assert.All(result.Items, i => Assert.Equal(ImportStatus.RequiresReplanning, i.Status));
        Assert.All(new[] { a, b, c }, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public void IdenticalInPlanDependsOnSuccessfulPublication()
    {
        var a = Put(Source, "a/photo.jpg");
        var b = Put(Source, "b/photo.jpg");
        var plan = Plan();
        Assert.Equal(ImportAction.RemoveDuplicateSource, plan.Items[1].Action);
        var result = Execute(plan);
        Assert.Equal(ImportStatus.Moved, result.Items[0].Status);
        Assert.Equal(ImportStatus.DuplicateRemoved, result.Items[1].Status);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.Equal("original", File.ReadAllText(Target("photo.jpg")));
    }

    [Fact]
    public void ConfigurationIsAnImmutableSnapshot()
    {
        string[] extensions = ["xmp"];
        var options = Options(sidecars: extensions);
        var plan = Plan(options);
        extensions[0] = "txt";
        Assert.Equal(".xmp", Assert.Single(plan.Options.SidecarExtensions));
        Assert.True(plan.IsCurrent(Options(sidecars: ["xmp"])));
        Assert.False(plan.IsCurrent(Options(ImportMode.Copy, sidecars: ["xmp"])));
        Assert.False(plan.IsCurrent(Options(pattern: "other", sidecars: ["xmp"])));
    }

    [Fact]
    public void CancellationStopsPlanningAndExecutionWithCompleteResults()
    {
        var a = Put(Source, "a.jpg");
        var b = Put(Source, "b.jpg");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => Plan(token: cts.Token));
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
        var plan = Plan();
        using var stop = new CancellationTokenSource();
        var result = Execute(plan, stop.Token, new InlineProgress(p => { if (p.Processed == 1) stop.Cancel(); }));
        Assert.True(result.Cancelled);
        Assert.Equal(ImportStatus.Moved, result.Items[0].Status);
        Assert.Equal(ImportStatus.Cancelled, result.Items[1].Status);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/../../outside")]
    [InlineData("/absolute")]
    [InlineData("C:/absolute")]
    public void InvalidPatternsNeverWrite(string pattern)
    {
        Put(Source, "photo.jpg");
        Assert.Throws<ArgumentException>(() => Plan(Options(pattern: pattern)));
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
    }

    [Fact]
    public void DestinationInsideSourceIsNotDiscovered()
    {
        var nested = Directory.CreateDirectory(Path.Combine(Source, "library")).FullName;
        Put(nested, "existing.jpg");
        Put(Source, "new.jpg");
        Assert.Single(Plan(Options(destination: nested)).Items);
    }

    [Fact]
    public void SymlinkCannotRedirectDestinationOrCauseRecursion()
    {
        var input = Put(Source, "photo.jpg");
        var outside = Directory.CreateDirectory(Path.Combine(root.FullName, "outside")).FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(Source, "loop"), Source);
            Directory.CreateSymbolicLink(Path.Combine(Destination, "2024"), outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Windows without symlink privileges: explicitly exercise this test on Unix CI.
            if (OperatingSystem.IsWindows()) return;
            throw;
        }
        var plan = Plan();
        Assert.Single(plan.Items);
        Assert.Equal(ImportAction.Error, plan.Items[0].Action);
        Execute(plan);
        Assert.True(File.Exists(input));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void ChangedSidecarRequiresReplanningBeforeMove()
    {
        var input = Put(Source, "photo.jpg");
        var sidecar = Put(Source, "photo.xmp");
        var plan = Plan(Options(sidecars: ["xmp"]));
        File.AppendAllText(sidecar, "new");
        Assert.Equal(ImportStatus.RequiresReplanning, Assert.Single(Execute(plan).Items).Status);
        Assert.True(File.Exists(input));
        Assert.True(File.Exists(sidecar));
    }

    [Fact]
    public void OriginalConflictDisappearingRequiresReplanning()
    {
        var source = Put(Source, "photo.jpg");
        var occupied = Put(Destination, "2024/03/10/photo.jpg", "different");
        var plan = Plan();
        Assert.True(Assert.Single(plan.Items).NameConflictResolved);
        File.Delete(occupied);
        Assert.Equal(ImportStatus.RequiresReplanning, Assert.Single(Execute(plan).Items).Status);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Target("photo_1.jpg")));
    }

    [Fact]
    public void HardLinkedSourceAndDestinationAreNotDeleted()
    {
        var source = Put(Source, "photo.jpg");
        var target = Target("photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (OperatingSystem.IsWindows())
            Assert.True(CreateHardLinkWindows(target, source, IntPtr.Zero));
        else
            Assert.Equal(0, LinkUnix(source, target));
        var plan = Plan();
        Assert.Equal(ImportAction.AlreadyInPlace, Assert.Single(plan.Items).Action);
        Assert.Equal(ImportReason.SameFile, Assert.Single(plan.Items).Reason);
        Assert.Equal(ImportStatus.AlreadyInPlace, Assert.Single(Execute(plan).Items).Status);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(target));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateHardLinkW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkWindows(string newPath, string existingPath, IntPtr reserved);
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int LinkUnix([MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);

    [Fact]
    public void CaseBehaviorFollowsDestinationFilesystem()
    {
        Put(Source, "a/photo.jpg", "a");
        Put(Source, "b/PHOTO.JPG", "b");
        var probe = Put(Destination, "case-probe");
        var insensitive = File.Exists(Path.Combine(Destination, "CASE-PROBE"));
        File.Delete(probe);
        var plan = Plan();
        Assert.Equal(2, plan.Items.Length);
        Assert.Equal(insensitive ? 1 : 0, plan.Items.Count(i => i.NameConflictResolved));
        Assert.All(Execute(plan).Items, i => Assert.Equal(ImportStatus.Moved, i.Status));
        Assert.Equal(2, Directory.GetFiles(Destination, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void RootReplacementDoesNotExecuteOldPlan()
    {
        var source = Put(Source, "photo.jpg");
        var destination = Destination;
        var plan = Plan();
        Directory.Move(destination, Path.Combine(root.FullName, "old-destination"));
        Directory.CreateDirectory(destination);
        Assert.Equal(ImportStatus.RequiresReplanning, Assert.Single(Execute(plan).Items).Status);
        Assert.True(File.Exists(source));
        Assert.Empty(Directory.GetFileSystemEntries(destination));
    }

    [Fact]
    public void SharedSidecarIsPreservedIfOneAssociatedMediaMoveFails()
    {
        var jpg = Put(Source, "photo.jpg");
        Put(Source, "photo.png");
        var sidecar = Put(Source, "photo.xmp");
        var plan = Plan(Options(sidecars: ["xmp"]));
        Assert.Single(plan.Items.SelectMany(i => i.Sidecars));
        File.AppendAllText(jpg, "changed");
        var result = Execute(plan);
        Assert.Equal(ImportStatus.RequiresReplanning, result.Items[0].Status);
        Assert.Equal(ImportStatus.PartialSuccess, result.Items[1].Status);
        Assert.True(File.Exists(sidecar));
        Assert.True(File.Exists(Target("photo.png")));
    }

    [Fact]
    public void SidecarDeleteErrorIsPartialSuccessAndOtherFilesContinue()
    {
        Put(Source, "a.jpg");
        var sidecar = Put(Source, "a.xmp");
        Put(Source, "b.jpg");
        var plan = Plan(Options(sidecars: ["xmp"]));
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Delete" && Equals(args?[0], sidecar)) throw new IOException("Injected cleanup failure");
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var result = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan);
        Assert.Equal(ImportStatus.PartialSuccess, result.Items[0].Status);
        Assert.Equal(ImportStatus.Moved, result.Items[1].Status);
        Assert.True(File.Exists(sidecar));
        Assert.True(File.Exists(Target("a.jpg")));
        Assert.False(result.Items[0].Sidecars[0].Deleted);
        Assert.Equal(ImportDiagnosticCode.SidecarFailed, result.Items[0].Sidecars[0].Diagnostic!.Code);
    }

    [Fact]
    public void FailedPublicationPreservesMediaAndSidecars()
    {
        var source = Put(Source, "a.jpg");
        var sidecar = Put(Source, "a.xmp");
        Put(Source, "b.jpg");
        var plan = Plan(Options(sidecars: ["xmp"]));
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Move" && Equals(args?[1], Target("a.jpg"))) throw new IOException("Injected write failure");
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var result = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan);
        Assert.Equal(ImportStatus.Error, result.Items[0].Status);
        Assert.Equal(ImportStatus.Moved, result.Items[1].Status);
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(sidecar));
        Assert.False(File.Exists(Target("a.jpg")));
        Assert.Single(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    public class ForwardingProxy<T> : DispatchProxy where T : class
    {
        private T inner = null!;
        private Func<MethodInfo, object?[]?, (bool Handled, object? Value)> intercept = null!;
        public static T Wrap(T inner, Func<MethodInfo, object?[]?, (bool Handled, object? Value)> intercept)
        {
            var proxy = Create<T, ForwardingProxy<T>>();
            var state = (ForwardingProxy<T>)(object)proxy;
            state.inner = inner; state.intercept = intercept;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var (handled, value) = intercept(targetMethod!, args);
            if (handled) return value;
            try { return targetMethod!.Invoke(inner, args); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    [Fact]
    public void ContentChangeWithRestoredLastWriteTimeRequiresReplanning()
    {
        var input = Put(Source, "photo.jpg", "original");
        var plan = Plan();
        var lastWrite = File.GetLastWriteTimeUtc(input);
        // Some filesystems expose coarse timestamp precision. Ensure the change stamp advances.
        System.Threading.Thread.Sleep(1100);
        File.WriteAllText(input, "modified");
        File.SetLastWriteTimeUtc(input, lastWrite);
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(input));
        Assert.Equal(ImportStatus.RequiresReplanning, Assert.Single(Execute(plan).Items).Status);
        Assert.Equal("modified", File.ReadAllText(input));
        Assert.False(File.Exists(Target("photo.jpg")));
    }

    [Fact]
    public void DestinationCreatedDuringPublicationIsNotOverwritten()
    {
        var source = Put(Source, "a.jpg");
        var sidecar = Put(Source, "a.xmp");
        var plan = Plan(Options(sidecars: ["xmp"]));
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Move" && Equals(args?[1], Target("a.jpg")))
                File.WriteAllText(Target("a.jpg"), "arrived after check");
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var result = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan);
        Assert.Equal(ImportStatus.RequiresReplanning, Assert.Single(result.Items).Status);
        Assert.Equal("arrived after check", File.ReadAllText(Target("a.jpg")));
        Assert.True(File.Exists(source));
        Assert.True(File.Exists(sidecar));
        Assert.Single(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void CommentTokenDoesNotAlterDestinationRootOrFileName()
    {
        var input = Put(Source, "photo%Comment%.jpg");
        var destination = Directory.CreateDirectory(Path.Combine(root.FullName, "%Comment%-library")).FullName;
        var plan = Plan(Options(pattern: "%Comment%/%YYYY%", destination: destination));
        Assert.Equal(Path.Combine(destination, "2024", Path.GetFileName(input)), Assert.Single(plan.Items).Destination);
        Assert.Equal(ImportStatus.Moved, Assert.Single(Execute(plan).Items).Status);
    }

    [Fact]
    public void CultureIsSnapshottedForLocalizedMonthMarkers()
    {
        Put(Source, "photo.jpg");
        var options = new ImportOptions(Source, Destination, ImportMode.Copy, "%MMMM%", false, cultureName: "es-ES");
        var plan = Plan(options);
        Assert.Equal(Path.Combine(Destination, "marzo", "photo.jpg"), Assert.Single(plan.Items).Destination);
        Assert.False(plan.IsCurrent(new ImportOptions(Source, Destination, ImportMode.Copy, "%MMMM%", false, cultureName: "en-US")));
    }

    [Fact]
    public void ManyNameConflictsHaveUniqueDeterministicDestinations()
    {
        const int count = 1000;
        var source = Source;
        var target = Target("photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "000000");
        for (int i = 1; i <= count; i++) Put(source, $"{i:D4}/photo.jpg", i.ToString("D6"));
        var sw = Stopwatch.StartNew();
        var plan = Plan(Options(ImportMode.Copy));
        sw.Stop();
        Assert.Equal(count, plan.Items.Length);
        Assert.Equal(count, plan.Items.Count(i => i.NameConflictResolved));
        Assert.Equal(count, plan.Items.Select(i => i.Destination).Distinct().Count());
        Assert.Equal(Target("photo_1.jpg"), plan.Items[0].Destination);
        Assert.Equal(Target($"photo_{count}.jpg"), plan.Items[^1].Destination);
        output.WriteLine($"CONFLICT BENCHMARK files={count} elapsed_ms={sw.Elapsed.TotalMilliseconds:F1}");
        Assert.Single(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public void SyntheticCollectionBenchmark(int count)
    {
        var source = Source;
        // A minimal JPEG with an XMP capture date, independent of external binaries and fixtures.
        var xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:photoshop='http://ns.adobe.com/photoshop/1.0/' photoshop:DateCreated='2024-03-10'/></rdf:RDF></x:xmpmeta>";
        var app1 = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray().Concat(Encoding.UTF8.GetBytes(xmp)).ToArray();
        byte[] prefix = [0xff, 0xd8, 0xff, 0xe1, (byte)((app1.Length + 2) >> 8), (byte)(app1.Length + 2)];
        var bytes = prefix.Concat(app1).Concat(new byte[] { 0xff, 0xd9 }).ToArray();
        for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(source, $"photo-{i:D5}.jpg"), bytes);
        var options = Options(ImportMode.Copy);
        var beforeMemory = GC.GetTotalMemory(true);
        var sw = Stopwatch.StartNew();
        var fake = Plan(options);
        sw.Stop();
        var withoutMetadata = sw.Elapsed.TotalMilliseconds;
        var measured = new MeasuredDates(new FileCreationDatetimeExtractor(fs));
        sw.Restart();
        var real = new ImportPlanner(fs, measured, new Renamer()).Plan(options);
        sw.Stop();
        output.WriteLine($"BENCHMARK files={count} fake_ms={withoutMetadata:F1} real_ms={sw.Elapsed.TotalMilliseconds:F1} metadata_ms={measured.Elapsed.TotalMilliseconds:F1} retained_bytes={GC.GetTotalMemory(false) - beforeMemory} peak_working_set_bytes={Process.GetCurrentProcess().PeakWorkingSet64}");
        Assert.Equal(count, fake.Items.Length);
        Assert.Equal(count, real.Items.Length);
        Assert.Equal(count, real.Statistics[ImportAction.Copy]);
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public void RealFixtureCollectionBenchmark(int count)
    {
        var source = Source;
        var fixture = Path.Combine(AppContext.BaseDirectory, "TestData", "Canon", "Canon_40D.jpg");
        for (int i = 0; i < count; i++) File.Copy(fixture, Path.Combine(source, $"photo-{i:D6}.jpg"));
        var memory = GC.GetTotalMemory(true);
        var measured = new MeasuredDates(new FileCreationDatetimeExtractor(fs));
        var sw = Stopwatch.StartNew();
        var result = new ImportPlanner(fs, measured, new Renamer()).Plan(Options(ImportMode.Copy));
        sw.Stop();
        output.WriteLine($"REAL BENCHMARK files={count} planning_ms={sw.Elapsed.TotalMilliseconds:F1} metadata_ms={measured.Elapsed.TotalMilliseconds:F1} retained_bytes={GC.GetTotalMemory(false) - memory} peak_working_set_bytes={Process.GetCurrentProcess().PeakWorkingSet64}");
        Assert.Equal(count, result.Items.Length);
        Assert.Equal(count, result.Statistics[ImportAction.Copy]);
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
    }

    private sealed class MeasuredDates(IFileCreationDatetimeExtractor inner) : IFileCreationDatetimeExtractor
    {
        public TimeSpan Elapsed { get; private set; }
        public MediaDateAnalysis Extract(string path, bool fallback)
        {
            var start = Stopwatch.GetTimestamp();
            try { return inner.Extract(path, fallback); }
            finally { Elapsed += Stopwatch.GetElapsedTime(start); }
        }
    }

    public void Dispose() => root.Delete(true);
    [Theory]
    [InlineData("No space left on device")]
    [InlineData("Device disconnected")]
    public void DestinationWriteFailureDoesNotRemoveOriginal(string error)
    {
        var source = Put(Source, "a.jpg");
        var plan = Plan();
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Open" && args?[0] is string name && Path.GetFileName(name).StartsWith(".photosorter-"))
                throw new IOException(error);
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var result = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan);
        Assert.Equal(ImportStatus.Error, Assert.Single(result.Items).Status);
        Assert.Equal("original", File.ReadAllText(source));
        Assert.False(File.Exists(Target("a.jpg")));
    }

    [Fact]
    public void SourceDeleteFailureIsPartialSuccessWithBothCopiesIntact()
    {
        var source = Put(Source, "a.jpg");
        var plan = Plan();
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Delete" && Equals(args?[0], source)) throw new IOException("Source read only");
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var item = Assert.Single(new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan).Items);
        Assert.Equal(ImportStatus.PartialSuccess, item.Status);
        Assert.False(item.SourceRemoved);
        Assert.Equal(File.ReadAllText(source), File.ReadAllText(Target("a.jpg")));
    }

    [Fact]
    public void CancellationWhenTemporaryFileIsOpenedDoesNotPublish()
    {
        var source = Put(Source, "a.jpg");
        var plan = Plan();
        using var cts = new CancellationTokenSource();
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Open" && args?[0] is string name && Path.GetFileName(name).StartsWith(".photosorter-"))
                cts.Cancel();
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var result = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider()).Execute(plan, token: cts.Token);
        Assert.Equal(ImportStatus.Cancelled, Assert.Single(result.Items).Status);
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Empty(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void UnknownTemporaryFilesAreNeverRemoved()
    {
        var unknown = Put(Destination, ".photosorter-previous-crash.tmp", "do not remove");
        Put(Source, "a.jpg");
        var plan = Plan();
        Assert.Equal(ImportStatus.Moved, Assert.Single(Execute(plan).Items).Status);
        Assert.Equal("do not remove", File.ReadAllText(unknown));
    }

    [Fact]
    public void RealLimitedVolumeAndCrossVolumeMove()
    {
        var volume = Environment.GetEnvironmentVariable("PHOTOSORTER_TEST_LIMITED_VOLUME");
        if (string.IsNullOrEmpty(volume)) Assert.Skip("Requires a disposable 1 MiB test filesystem.");
        var destination = Directory.CreateDirectory(Path.Combine(volume!, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var source = Path.Combine(Source, "large.jpg");
            var bytes = new byte[2 * 1024 * 1024];
            new Random(42).NextBytes(bytes);
            File.WriteAllBytes(source, bytes);
            var plan = Plan(Options(destination: destination));
            var failed = Assert.Single(Execute(plan).Items);
            Assert.Equal(ImportStatus.Error, failed.Status);
            Assert.Equal(bytes, File.ReadAllBytes(source));
            Assert.Empty(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
            File.Delete(source);

            var small = Put(Source, "small.jpg");
            var stamp = File.GetLastWriteTimeUtc(small);
            var move = Assert.Single(Execute(Plan(Options(destination: destination))).Items);
            Assert.Equal(ImportStatus.Moved, move.Status);
            Assert.False(File.Exists(small));
            Assert.Equal("original", File.ReadAllText(move.Destination!));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(move.Destination!));
        }
        finally { Directory.Delete(destination, true); }
    }
}
