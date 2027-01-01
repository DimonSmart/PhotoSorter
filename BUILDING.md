# Building and verification

Install a stable .NET 10 SDK (see global.json), PowerShell 7, Git and the native build prerequisites below.

- Windows x64: MSYS2 UCRT64, mingw-w64-ucrt-x86_64-gcc, make, curl, openssl, tar, xz, patch.
- Linux x64 (Ubuntu 24.04 CI baseline): C compiler, make, curl, openssl, tar, xz. Desktop smoke additionally uses xvfb, libx11-6, libxext6, libxi6, libxrandr2, libxcursor1, libgl1, libfontconfig1, dbus-x11, xdotool, scrot and imagemagick.
- macOS arm64 (Apple Silicon only): Xcode command line tools, make, curl, openssl, tar, xz, patch and a graphical login session for desktop verification. Build natively for the intended architecture.

From the repository root, use Bash (UCRT64 on Windows):

```sh
bash scripts/build-ffmpeg.sh
```

The script verifies the pinned FFmpeg and zlib source archive SHA-256 values, builds LGPL native tools with statically linked zlib for PNG decoding, verifies a real PNG decode and writes a distribution-source manifest. The same source/version is used on every target. The build checksum-verifies and applies the upstream hflip fix for CVE-2026-151033; its patch is included with the corresponding source. Other reviewed FFmpeg filter CVEs are accepted only if the generated configuration proves the affected filters are disabled on every target. The release NVD audit checks all three configurations and fails on unknown advisories. FFMediaToolkit 4.5.1 required FFmpeg 6; the latest FFMediaToolkit 4.8.1 requires FFmpeg 7. To avoid the obsolete native ABI and contain decoder crashes, the engine uses separate FFmpeg 9.1 and ffprobe processes with bounded output and time limits. The tools are not a security sandbox. To override them, set PHOTOSORTER_FFMPEG_PATH to an absolute directory containing compatible ffmpeg and ffprobe executables.

```sh
dotnet restore PhotoSorter.sln
dotnet build PhotoSorter.sln -c Release --no-restore
dotnet test PhotoSorterEngineTests/PhotoSorterEngineTests.csproj -c Release --no-build
dotnet test PhotoSorter.UI.Tests/PhotoSorter.UI.Tests.csproj -c Release --no-build
dotnet run --project PhotoSorter.UI.Uno -f net10.0-desktop -c Release
dotnet run --project PhotoSorter.CLI -- --PhotoSorter:Action=Help
```

Run `pwsh -File scripts/cli-smoke.ps1` and `pwsh -File scripts/uno-smoke.ps1 -CheckVirtualization` in the repository root. On headless Linux prefix the latter with `xvfb-run -a dbus-run-session --`. Windows additionally supports -CheckPicker and -ExpectedTheme. The Linux limited-volume test requires a disposable tmpfs and sudo: `bash scripts/limited-volume-test.sh`.

For a native release candidate use `pwsh -File scripts/package-release.ps1 -Rid <win-x64|osx-arm64|linux-x64> -Version 0.0.0-test`. It publishes self-contained archives, extracts and tests them outside the build output, and generates checksums and dependency inventory in artifacts/release and TestResults. Each self-contained publish forces NuGet vulnerability audit of the actual RID dependency graph, including transitive packages and all severity levels; vulnerability or audit-source errors fail publication. CI covers all three supported targets; a manual Release workflow dispatch builds test packages without publishing. A v* version tag triggers publication only if the release gates pass. No signing or notarization is configured; do not claim signed distribution.

See the Release readiness PR and CI artifacts for measured performance and verification results. Actual camera RAW/HEIC samples, removable devices, interruption and clean-machine verification require appropriate test environments.
