# Stage 2 implementation notes

- The engine reports every interpreted candidate, including invalid, modification, digitization and filesystem values. The reorder calculation retains the analysis on both successful and skipped files.
- Filesystem fallback uses the UTC calendar date; this is deterministic and is explicitly identified as FileSystemUtc. It is not a camera capture timestamp.
- EXIF offsets and fractions are separate tags; XMP and IPTC are interpreted without local timezone conversion. TimeOnly retains up to seven fractional digits; the full raw value remains available.
- MWG uses MD5 of the original IPTC IIM bytes (PSIR 1028 / 1061 in JPEG, TIFF IIM and Photoshop resources in DNG/TIFF). MD5 here detects metadata synchronization, not authenticity. A digest that cannot be checked is reported as unavailable; it never establishes that IPTC changed.
- INSP is treated as a still image; INSV uses the video pipeline. QuickTime reads original keyed and legacy creation metadata, movie, media and track header integers (versions 0 and 1), and distinct modification dates. Zero header timestamps are treated as unset. Integer times follow the format's preferred UTC convention, not a verified camera timezone.
- Video ties prefer QuickTime, AVI, EXIF, XMP, IPTC, then FFmpeg within the same certainty category. FFmpeg may synthesize creation_time from a container integer; when the timestamps agree the candidate is classified as convention UTC.
- The existing FFmpegRuntime needs compatible FFmpeg 6 shared libraries. Windows x64 CI installs the pinned distribution; Linux and macOS can supply compatible native libraries through PHOTOSORTER_FFMPEG_PATH. Missing libraries do not prevent metadata-only extraction. Unsupported formats or absent metadata can use the enabled filesystem fallback or be skipped.
- CLI: add `--PhotoSorter:DateDiagnostics=true` to print all candidates, statuses and diagnostic codes. TestOnly prints selected source, date, certainty and reasons per file. Normal Sort logs aggregated source and diagnostic counts. Existing settings and actions remain supported.
- No Uno UI, duplicate handling, Copy/Move, or persistent metadata caching changes are included.

Known limitations: source libraries may not expose every vendor-specific tag or malformed metadata block; the digest reader currently covers conventional JPEG and TIFF/DNG containers. No guess is made from the file name. CI results must be checked on the actual revision.
