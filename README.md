![PhotoSorter banner](assets/photosorter-banner.webp)

# PhotoSorter

Organize photographs and videos into a date-based library. The existing engine and CLI are retained while a future Uno Platform desktop interface is planned (see [.idd/intent](.idd/intent/INDEX.md)).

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

## Native FFmpeg

FFMediaToolkit 4.5.1 requires the FFmpeg 6 ABI (avcodec/avformat 60, avutil 58, swresample 4, swscale 7). The original FFmpeg 5 DLLs were incompatible and have been removed from the current source tree. On Windows x64, run `pwsh ./scripts/install-ffmpeg.ps1` before building or publishing to restore the pinned [FFmpeg 6.1.3 LGPL shared build](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2025-08-31-13-00). The script checks the publisher's SHA-256, preserves distribution documentation, and installs the DLLs in `PhotoSorterEngine/FFmpeg/win-x64/`, ignored by Git. CI performs this step automatically. The binaries are copied into the output/publish directory. For redistribution, review the LGPL and bundled dependency notices, corresponding-source obligations and the native FFmpeg security status; NuGet Audit does not cover these binaries.

For a compatible shared build, set the environment variable `PHOTOSORTER_FFMPEG_PATH` to an absolute library directory, or use `FFmpeg/<runtime identifier>` next to the executable. A flat `FFmpeg` directory is also supported on Windows x64 if it contains compatible FFmpeg 6 libraries. Native loading is deferred until a video extraction is attempted; a missing library must not block Help or ordinary photo processing. Native packaging on macOS and Linux is not supplied or certified.

## Platform support

CI targets Windows (all eight projects), macOS and Linux (engine, CLI and tests). Windows legacy graphical interfaces remain in the solution; the planned Uno interface is not yet implemented. Windows x64 video smoke coverage uses a generated tiny MP4 (FFmpeg lavfi color, MPEG-4 codec, creation_time 2020-01-02T03:04:05Z). The other platforms explicitly skip the bundled native video test. See Actions for actual build and test status.

`pwsh ./scripts/cli-smoke.ps1` checks Help, published launch, dry run and file copy/move with disposable data and an intentionally missing FFmpeg directory.
