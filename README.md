![PhotoSorter banner](assets/photosorter-banner.webp)

# PhotoSorter

Organize photographs and videos into a date-based library. The existing engine and CLI are retained while a future Uno Platform desktop interface is planned (see [.idd/intent](.idd/intent/INDEX.md)).

## Build and test

Install a stable .NET 10 SDK (see `global.json`; latest stable .NET 10 feature band and patch allowed). On Windows:

```sh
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

FFMediaToolkit 4.5.1 is intentionally retained with the existing FFmpeg 5 ABI (avcodec/avformat 59, avutil 57, swresample 4, swscale 6). The newer FFMediaToolkit 4.8.1 needs FFmpeg 7 ABI and cannot use the existing files. The existing Windows binaries are copied to the output/publish directory on Windows; their provenance/license configuration still needs verification before redistribution.

For a compatible shared build, set the environment variable `PHOTOSORTER_FFMPEG_PATH` to an absolute library directory, or use `FFmpeg/<runtime identifier>` next to the executable. The legacy Windows x64 layout is also supported. Native loading is deferred until a video extraction is attempted; a missing library must not block Help or ordinary photo processing. Native packaging on macOS and Linux is not supplied or certified.

## Platform support

CI targets Windows (all eight projects), macOS and Linux (engine, CLI and tests). Windows legacy graphical interfaces remain in the solution; the planned Uno interface is not yet implemented. Windows video smoke coverage uses a generated tiny MP4 (FFmpeg lavfi color, MPEG-4 codec, creation_time 2020-01-02T03:04:05Z). The other platforms explicitly skip the bundled native video test. See Actions for actual build and test status.

`pwsh ./scripts/cli-smoke.ps1` checks Help, published launch, dry run and file copy/move with disposable data and an intentionally missing FFmpeg directory.
