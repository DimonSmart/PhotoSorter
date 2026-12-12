# Stage 7 release acceptance
Verify the exact commit/tag; passing results from earlier revisions are not a substitute. Keep CI artifacts, timings, screenshots and manual evidence with the release.
 
| # | Acceptance check | Evidence required |
|---|---|---|
| 1 | Clean solution build on Windows x64, Linux x64 and macOS arm64 | CI matrix |
| 2 | Engine and Workbench tests | TRX results |
| 3 | Native folder pickers | Windows automated smoke; macOS/Linux interactive check |
| 4 | Preview does not modify data | Engine and CLI tests |
| 5 | Copy/Move with preview | Engine and Workbench tests |
| 6 | Copy/Move without preview | Engine/CLI tests |
| 7 | Duplicates and conflicts | Tests with identical/different contents |
| 8 | Cancellation and partial completion | Tests and interrupted import check |
| 9 | Multiple sequential removable drives | Real USB device session |
| 10 | Responsive 10,000-file collection | UI heartbeat and timing artifact |
| 11 | 100,000-file stress | Engine synthetic and real-fixture benchmarks |
| 12 | Correct date evidence | Engine and Workbench tests |
| 13 | Photo/video thumbnails | Fixture tests plus real HEIC/DNG/INSP/INSV samples |
| 14 | Light/dark themes | Windows smoke; visual review on all desktops |
| 15 | Legacy UI removed | Solution and repository inventory |
| 16 | Clean system binaries | Extracted package smoke and clean OS without .NET SDK |
| 17 | Documentation and licenses | README, building guide, notices, owner-selected LICENSE |
| 18 | Release assets | Three GUI + three CLI archives, SHA-256, audit, generated notes |

## Manual verification (do not mark passed without evidence)
- Back up disposable media. Import from USB in Copy and Move modes; disconnect during a sufficiently large copy, reconnect and inspect source, destination and incomplete files. Repeat with another drive without restarting the application.
- On a disposable dataset terminate the application during a large transfer. Confirm that at least one original or a fully verified copy remains, that partial files are not treated as final output, and that unrelated temporary files are preserved. Reanalyze before continuing.
- Test native folder selection, keyboard navigation, focus, scaling and resizing at 100%, 150% and 200% where supported. Compare the Dates workbench with the approved visual reference; capture actual screenshots.
- Use real camera samples for each documented extension, including embedded JPEG DNG and HEIC. If preview is unavailable, verify that the import/date decision remains independent and the UI shows the placeholder.
- Extract the exact release archive onto clean OS installations, without installing .NET; install only the documented OS dependencies. Launch GUI and CLI from an unrelated working directory. Record platform, architecture, version, archive hash and result.
- Review resolved dependency notices and any advisory results; select the application's license before creating the first public release. Signing/notarization require owner credentials.

## FFmpeg native audit
FFmpeg 9.1 source is pinned by SHA-256 in scripts/build-ffmpeg.sh. NVD currently lists CVE-2025-25468 and CVE-2025-25469 for this version due to broad matching ranges. Both describe memory leaks in git-master before upstream fix d5873be583ada9e1fb887e2fe8dcfd4b12e0efcd. The n9.1 tag is 10,199 commits ahead of that fix with no divergence, as verified by [upstream comparison](https://github.com/FFmpeg/FFmpeg/compare/d5873be583ada9e1fb887e2fe8dcfd4b12e0efcd...n9.1). Only these two IDs are recognized as fixed for that exact pinned source; all other matches block publication. This does not certify absence of unknown vulnerabilities.
