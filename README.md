# PhotoSorter

![PhotoSorter banner](assets/photosorter-banner.webp)

PhotoSorter organizes photographs and videos into a date-based library. One Uno desktop interface and a standalone CLI share the same import engine.

## Download

See [GitHub Releases](https://github.com/DimonSmart/PhotoSorter/releases) for verified versions when available. Choose the GUI or CLI package for your platform:

| OS | Architecture | Archive |
| --- | --- | --- |
| Windows | x64 | ZIP |
| macOS | Apple Silicon (arm64) | ZIP; GUI contains an app bundle |
| Linux | x64 | tar.gz |

Intel-based Macs are not supported.

Packages are designed to include .NET and FFmpeg; the Linux GUI needs a graphical desktop and system libraries listed in [BUILDING.md](BUILDING.md). Extract the entire archive, not just the executable. Verify the SHA-256 using the accompanying checksum file. Release readiness is tracked by CI; the presence of a target in the table does not certify a successful build. Packages are unsigned unless a release explicitly says otherwise; follow your OS's normal security prompts and policies.

## Desktop workflow

1. Select the source and destination directories.
2. Select Copy (preserves originals) or Move (removes an original only after a successful verified transfer).
3. Set a folder pattern, for example `%YYYY%/%MM%`, choose media types and optionally allow file-creation-date fallback.
4. Select **Analyze** to review the plan. Inspect destination folders, conflicts, warnings, thumbnails and the Dates panel.
5. Select **Execute** to apply the current plan; analysis does not modify the source or destination. Changing options invalidates the plan. After execution, inspect the actual result, including errors and partial completion.

The Preview Workbench supports grid and table views, search, filters, sorting, date evidence and image viewing. If a thumbnail decoder is unavailable or a file is malformed, a placeholder is shown. Date extraction and import can still work independently.

[Actual desktop screenshot from the Stage 6 Linux CI run](https://github.com/DimonSmart/PhotoSorter/actions/runs/48853744118/artifacts/16557949114) (download the test-results artifact and open uno-window.png; CI artifacts expire). Verified releases also include a current Linux desktop screenshot as the asset `uno-window-linux.png`. The [approved design reference](assets/photosorter-dates-reference.png) is not a screenshot of the current application.

## Media and dates

Supported import extensions: JPG, JPEG, PNG, HEIC, DNG, AVI, MP4, INSP and INSV. Metadata and embedded preview availability depend on the file and codec. RAW/DNG and HEIC thumbnails are best effort; PhotoSorter is not a general RAW editor or converter.

The Dates panel shows the actual candidates and reasons supplied by the engine, rather than a second date-selection algorithm. Original capture metadata is preferred; digitization and modification dates are not silently treated as capture dates. File-system creation dates are used only when the corresponding fallback is enabled. Missing/invalid dates are reported.

## Safety

Use Copy for the first import or keep an independent backup. Preview is a plan, not a transaction or a reservation. Conflicting files are never silently overwritten; identical content and conflicts are represented in the plan. Execution rechecks source and destination state, uses temporary files and verifies transfers before deleting originals. Cancellation preserves completed operations and reports unfinished or partially successful items. A device failure, insufficient disk space or changed source may require a new analysis. After an interruption inspect the results and any temporary files; do not assume that an interrupted move can be rolled back. Unknown temporary files are not automatically deleted.

## CLI

Run the extracted CLI executable (on Windows, `PhotoSorter.CLI.exe`; on macOS/Linux, `PhotoSorter.CLI`) with `--PhotoSorter:Action=Help`.

```sh
./PhotoSorter.CLI --PhotoSorter:Action=TestOnly --PhotoSorter:SourceDirectory="/path/to/source" --PhotoSorter:DestinationDirectory="/path/to/destination" --PhotoSorter:NamePattern="%YYYY%/%MM%" --PhotoSorter:UseFileCreationDateIfNoExif=false
```

To execute, select `Sort` and explicitly set `--PhotoSorter:UseCopyInsteadOfMove=true` (copy) or `false` (move). `--PhotoSorter:DateDiagnostics=true` includes date evidence. Both slash styles work in folder patterns. Relative source/destination paths resolve against the working directory. CLI configuration and bundled native tools resolve against the application directory. Desktop preferences are stored in the user's local application-data directory under PhotoSorter/workbench.json.

## Development

See [BUILDING.md](BUILDING.md), [third-party notices](THIRD-PARTY-NOTICES.md), [product intent](.idd/intent/INDEX.md) and [CI](https://github.com/DimonSmart/PhotoSorter/actions). Public binary release is gated on successful verification and an owner-selected project license.
