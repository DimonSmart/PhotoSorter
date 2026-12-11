#!/usr/bin/env bash
# Build the same LGPL shared FFmpeg ABI on each native runner. No optional GPL or external codecs.
set -euo pipefail
version=6.1.7
sha256=bda602e66efa78163a8c6d3280b984f75e680d6fe4d521761fa8d72c816e2e08
root="$(cd "$(dirname "$0")/.." && pwd)"
case "$(uname -s):$(uname -m)" in
  Linux:x86_64) rid=linux-x64; extra=() ;;
  Darwin:arm64) rid=osx-arm64; extra=(--install-name-dir=@loader_path) ;;
  Darwin:x86_64) rid=osx-x64; extra=(--install-name-dir=@loader_path) ;;
  MINGW*:x86_64|MSYS*:x86_64) rid=win-x64; extra=(--disable-pthreads --enable-w32threads --extra-ldflags=-static-libgcc) ;;
  *) echo "Unsupported native FFmpeg build host" >&2; exit 1 ;;
esac
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"
archive="ffmpeg-$version.tar.xz"
url="https://ffmpeg.org/releases/$archive"
curl --fail --location --retry 3 "$url" -o "$archive"
actual="$(openssl dgst -sha256 "$archive" | awk '{print $NF}')"
[[ "$actual" == "$sha256" ]] || { echo "FFmpeg source checksum mismatch" >&2; exit 1; }
tar -xf "$archive"
cd "ffmpeg-$version"
# Source and exact configure invocation are retained for LGPL redistribution.
options=(--enable-shared --disable-static --disable-autodetect --disable-programs --disable-doc --disable-debug
  --disable-network --disable-avdevice --disable-avfilter --disable-postproc --disable-encoders --disable-muxers
  --disable-x86asm)
./configure --prefix="$work/install" "${options[@]}" "${extra[@]}"
make -j "${FFMPEG_JOBS:-4}"
make install
target="$root/PhotoSorterEngine/FFmpeg/$rid"
mkdir -p "$target"
# Copy only expected shared libraries, resolving symlinks so ZIPs work on any host.
for pair in avcodec:60 avformat:60 avutil:58 swresample:4 swscale:7; do
  lib="${pair%:*}"; major="${pair#*:}"
  case "$rid" in
    win-*) name="$lib-$major.dll"; from="$work/install/bin/$name" ;;
    osx-*) name="lib$lib.$major.dylib"; from="$work/install/lib/$name" ;;
    linux-*) name="lib$lib.so.$major"; from="$work/install/lib/$name" ;;
  esac
  cp -L "$from" "$target/$name"
  if [[ "$rid" == linux-* ]]; then patchelf --set-rpath '$ORIGIN' "$target/$name"; fi
done
cp "$work/$archive" COPYING.LGPLv2.1 LICENSE.md config.h "$target/"
cp "$root/scripts/build-ffmpeg.sh" "$target/build-ffmpeg.sh"
{
  printf 'Source: %s\nSHA256: %s\nRID: %s\n' "$url" "$sha256" "$rid"
  printf 'Configure: '; printf '%q ' "${options[@]}" "${extra[@]}"; printf '\n'
} > "$target/distribution-source.txt"
echo "Built FFmpeg $version for $rid in $target"
