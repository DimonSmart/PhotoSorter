# Third-party notices

PhotoSorter uses .NET, Uno Platform, SkiaSharp, CommunityToolkit.Mvvm, MetadataExtractor, Functional.Maybe, ResultMonad, System.IO.Abstractions and Microsoft.Extensions libraries, together with transitive dependencies. Each component remains under its own license; this document does not grant a license to PhotoSorter itself.

## Native FFmpeg

The release pipeline builds FFmpeg 9.1 from the pinned upstream source archive at https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz with GPL/nonfree optional components disabled. FFmpeg is a separate executable tool, with its own statically linked FFmpeg libraries, not linked to the .NET application. The packaged FFmpeg directory contains the corresponding source archive, LGPL v2.1 text, upstream notices, the exact configuration/build manifest and the upstream security patch for CVE-2026-151033 (https://github.com/FFmpeg/FFmpeg/commit/24f8e5dc69c12bb0eb8bcf471ff00fbb0c9ac49d). Users may replace the compatible executables with their own builds. See https://ffmpeg.org/legal.html and https://ffmpeg.org/.

The bundled tools also statically link zlib 1.4 (https://github.com/madler/zlib/releases/tag/v1.4) for PNG decompression. The zlib source archive, license and pinned checksum are included in the FFmpeg directory.

## Managed and other native dependencies

Release packages contain the resolved NuGet dependency inventory and vulnerability report for the shipped GUI and CLI. Preserve the package license and attribution files, including .NET runtime notices. Upstream projects:

- https://github.com/dotnet/runtime
- https://github.com/unoplatform/uno
- https://github.com/mono/SkiaSharp
- https://github.com/CommunityToolkit/dotnet
- https://github.com/drewnoakes/metadata-extractor-dotnet
- https://github.com/TestableIO/System.IO.Abstractions

The generated package inventory and collected license metadata are release-specific. Review their contents and any remaining attribution obligations before distributing a public release. The project's own license must be selected by the repository owner before release.
