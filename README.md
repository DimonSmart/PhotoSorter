![PhotoSorter banner](assets/photosorter-banner.webp)

# PhotoSorter

Organize photographs and videos into a date-based library. The shared import engine and CLI are retained while a future Uno Platform desktop interface is planned (see [.idd/intent](.idd/intent/INDEX.md)).

## Build and test

Install a stable .NET 10 SDK (see `global.json`; latest stable .NET 10 feature band and patch allowed). On Windows:

```sh
pwsh ./scripts/install-ffmpeg.ps1
dotnet restore PhotoSorter.sln
dotnet build PhotoSorter.sln -c Release
dotnet test PhotoSorterEngineTests/PhotoSorterEngineTests.csproj -c Release
```

On macOS and Linux:

```sh
dotnet build PhotoSorterEngine/PhotoSorterEngine.csproj -c Release
dotnet build PhotoSorter.CLI/PhotoSorter.CLI.csproj -c Release
dotnet test PhotoSorterEngineTests/PhotoSorterEngineTests.csproj -c Release
```

## CLI

`dotnet run --project PhotoSorter.CLI -- --PhotoSorter:Action=Help` requires no source or destination directory. The supplied configuration defaults to Help, with no machine-specific paths.

For a non-mutating test, create two directories of your choice and run (replace paths):

```sh
dotnet run --project PhotoSorter.CLI -- --PhotoSorter:Action=TestOnly --PhotoSorter:SourceDirectory="/path/to/source" --PhotoSorter:DestinationDirectory="/path/to/destination" --PhotoSorter:NamePattern="%YYYY%/%MM%" --PhotoSorter:UseFileCreationDateIfNoExif=false
```

To execute, explicitly select `Sort` and set `PhotoSorter:UseCopyInsteadOfMove` to true for copy or false for move. Existing configuration keys remain supported. Both slash styles work in folder patterns. Relative source/destination paths are interpreted relative to the process working directory. App settings and bundled native libraries are resolved relative to the application, not the working directory.

Publish using `dotnet publish PhotoSorter.CLI -c Release`. Run the resulting `PhotoSorter.CLI.dll` with dotnet from any working directory.

### Planning and execution (Stage 3)

Both CLI actions build the same immutable `ImportPlan` via `ImportPlanner.Plan(ImportOptions, IProgress<ImportProgress>?, CancellationToken)`. The plan records every discovered media file, complete date analysis, original and final target, explicit action, conflicts, sidecars and diagnostics. `ImportExecutor.Execute(ImportPlan, IProgress<ImportProgress>?, CancellationToken)` uses that snapshot only; it checks source/target state and never chooses another filename.

Example dry-run output (illustrative):
```text
Plan #1 Move/NameConflictResolved: /source/photo.jpg -> /library/2024/03/photo_1.jpg; initial=/library/2024/03/photo.jpg; 2024-03-10; Exif/DateTimeOriginal; Unknown; PreferredCaptureSource
Plan #1: delete sidecar /source/photo.xmp
Plan Move: 1
```

Set `PhotoSorter:DateDiagnostics=true` to print all date candidates. Configure sidecar extensions using indexed configuration keys, for example `--PhotoSorter:ComplimentaryFileExtensionsToDelete:0=.xmp`. Move deletes sidecars only after the media move succeeds, never for identical duplicates. Changing settings invalidates a preview; callers can use `plan.IsCurrent(options)`. Destination directories are created during execution, not preview. The selected destination root must already exist.

Exit codes: 0 success (including rule-based skips), 1 errors or partial success, 2 requires replanning, 130 cancelled. Ctrl+C and SIGTERM cancel via host shutdown. Completed operations are retained. The plan is not a transaction; concurrent changes can require replanning. File snapshots include size, timestamps, physical identity and OS change stamp when available. Physical file identities are checked on Windows, macOS and Linux; if the identity of a destructive operation cannot be established, the source is preserved. Filesystem case rules are queried or inferred without writing probe files. Shared sidecars are removed only when all associated planned media moves succeed. Symbolic links and junctions below the selected roots are rejected. External processes must not actively mutate the selected roots during execution; the portable checks are not a security sandbox against malicious concurrent filesystem changes. Copy/move uses a write-through verified temporary file on the destination volume and publishes without overwriting. Last-write timestamps are preserved; creation timestamps are preserved where supported (Windows/macOS). Abrupt process termination or power loss can leave temporary files; this is not a transactional filesystem journal.

Benchmark: run `dotnet test PhotoSorterEngineTests/PhotoSorterEngineTests.csproj -c Release --filter FullyQualifiedName~SyntheticTenThousandFilesBenchmark --logger "console;verbosity=detailed"`. The benchmark generates 10,000 tiny media files and measures planning with synthetic date results and real metadata extraction separately.

## Native FFmpeg

FFMediaToolkit 4.5.1 requires the FFmpeg 6 ABI (avcodec/avformat 60, avutil 58, swresample 4, swscale 7). The original FFmpeg 5 DLLs were incompatible and have been removed from the current source tree. On Windows x64, run `pwsh ./scripts/install-ffmpeg.ps1` before building or publishing to restore the pinned [FFmpeg 6.1.3 LGPL shared build](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2025-08-31-13-00). The script checks the publisher's SHA-256, preserves distribution documentation, and installs the DLLs in `PhotoSorterEngine/FFmpeg/win-x64/`, ignored by Git. CI performs this step automatically. The binaries are copied into the output/publish directory. For redistribution, review the LGPL and bundled dependency notices, corresponding-source obligations and the native FFmpeg security status; NuGet Audit does not cover these binaries.

For a compatible shared build, set the environment variable `PHOTOSORTER_FFMPEG_PATH` to an absolute library directory, or use `FFmpeg/<runtime identifier>` next to the executable. A flat `FFmpeg` directory is also supported on Windows x64 if it contains compatible FFmpeg 6 libraries. Native loading is deferred until a video extraction is attempted; a missing library must not block Help or ordinary photo processing. Native packaging on macOS and Linux is not supplied or certified.

## Platform support

CI targets Windows (all eight projects), macOS and Linux (engine, CLI and tests). Windows legacy graphical interfaces remain in the solution; the planned Uno interface is not yet implemented. Windows x64 video smoke coverage uses a generated tiny MP4 (FFmpeg lavfi color, MPEG-4 codec, creation_time 2020-01-02T03:04:05Z). The other platforms explicitly skip the bundled native video test. See Actions for actual build and test status.

`pwsh ./scripts/cli-smoke.ps1` checks Help, published launch, dry run and file copy/move with disposable data and an intentionally missing FFmpeg directory.

## Uno Preview Workbench (stage 4)

Install the .NET 10 SDK and the [Uno Skia Desktop prerequisites](https://platform.uno/docs/articles/features/using-skia-desktop.html) for your operating system. From the repository root:

```sh
dotnet run --project PhotoSorter.UI.Uno/PhotoSorter.UI.Uno.csproj -f net10.0-desktop
```

Choose two existing directories (they may be identical), configure import options and select **Analyze**. The workbench displays the actual plan, folder navigation, file properties and date candidates. No source or destination media is modified; Execute is intentionally disabled until stage 6. Preview defaults to enabled. Settings are stored in the user's local application data directory under `PhotoSorter/workbench.json`; plans are never persisted.

Headless tests: `dotnet test PhotoSorter.UI.Tests/PhotoSorter.UI.Tests.csproj`. For a desktop smoke test, build Release and run `pwsh -File scripts/uno-smoke.ps1` in a graphical session (Linux CI uses Xvfb). Windows CI additionally drives the real native picker with UI Automation; locally run `pwsh -File scripts/uno-smoke.ps1 -CheckPicker` in an interactive Windows session. Linux CI checks that a visible X11 window exists and saves a screenshot. macOS CI attempts a runtime smoke test if a graphical login session is present. Also manually check cancellation, panel resizing, light/dark system themes and window restoration on each desktop OS. A successful build alone does not establish that the UI or native picker works.
