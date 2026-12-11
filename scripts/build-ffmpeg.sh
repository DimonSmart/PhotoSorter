#!/usr/bin/env bash
# Build the same pinned, read-only media tools on each native runner. No optional GPL or external codecs.
set -euo pipefail
version=9.1
sha256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
root="$(cd "$(dirname "$0")/.." && pwd)"
case "$(uname -s):$(uname -m)" in
  Linux:x86_64) rid=linux-x64; extra=(); suffix="" ;;
  Darwin:arm64) rid=osx-arm64; extra=(); suffix="" ;;
  Darwin:x86_64) echo "Intel macOS is not a supported PhotoSorter target" >&2; exit 1 ;;
  MINGW*:x86_64|MSYS*:x86_64) rid=win-x64; extra=(--disable-pthreads --enable-w32threads --extra-ldflags=-static-libgcc); suffix=".exe" ;;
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
# MOV includes MP4, INSV and HEIF; AVI is the other supported video container.
# No networking, capture devices, players or arbitrary output formats.
options=(--enable-static --disable-shared --disable-autodetect --disable-ffplay --disable-doc --disable-debug
  --disable-network --disable-avdevice --disable-encoders --enable-encoder=rawvideo
  --disable-muxers --enable-muxer=rawvideo --disable-demuxers --enable-demuxer=mov,avi
  --disable-protocols --enable-protocol=file,pipe --disable-filters
  --enable-filter=scale,format,null,buffer,buffersink,abuffer,abuffersink,anull,aresample,trim,atrim,setpts,asetpts
  --disable-x86asm)
./configure --prefix="$work/install" "${options[@]}" "${extra[@]}"
make -j "${FFMPEG_JOBS:-4}"
make install
target="$root/PhotoSorterEngine/FFmpeg/$rid"
mkdir -p "$target"
# Only replace our own known native outputs; don't remove unrelated files.
for pair in avcodec:60 avformat:60 avutil:58 swresample:4 swscale:7; do
  lib="${pair%:*}"; major="${pair#*:}"
  rm -f "$target/$lib-$major.dll" "$target/lib$lib.$major.dylib" "$target/lib$lib.so.$major"
done
for tool in ffmpeg ffprobe; do
  cp "$work/install/bin/$tool$suffix" "$target/$tool$suffix"
  chmod +x "$target/$tool$suffix"
  "$target/$tool$suffix" -version | head -n 1
done
cp "$work/$archive" COPYING.LGPLv2.1 LICENSE.md config.h "$target/"
cp "$root/scripts/build-ffmpeg.sh" "$target/build-ffmpeg.sh"
{
  printf 'Source: %s\nSHA256: %s\nRID: %s\n' "$url" "$sha256" "$rid"
  printf 'Configure: '; printf '%q ' "${options[@]}" "${extra[@]}"; printf '\n'
} > "$target/distribution-source.txt"
echo "Built FFmpeg $version tools for $rid in $target"
