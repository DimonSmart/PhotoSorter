#!/usr/bin/env bash
# Build the same pinned, read-only media tools on each native runner. No optional GPL or external codecs.
set -euo pipefail
version=9.1
sha256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
zlib_version=1.4
zlib_sha256=02dd159783677a749c04adbdd02b55b8a2bcc7e054f51b76b549199a916ad584
root="$(cd "$(dirname "$0")/.." && pwd)"
case "$(uname -s):$(uname -m)" in
  Linux:x86_64) rid=linux-x64; suffix="" ;;
  Darwin:arm64) rid=osx-arm64; suffix="" ;;
  Darwin:x86_64) echo "Intel macOS is not a supported PhotoSorter target" >&2; exit 1 ;;
  MINGW*:x86_64|MSYS*:x86_64) rid=win-x64; suffix=".exe" ;;
  *) echo "Unsupported native FFmpeg build host" >&2; exit 1 ;;
esac
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"
# PNG decoding requires zlib. Explicitly build the pinned dependency as a
# static archive; --disable-autodetect would otherwise omit the PNG decoder.
zlib_archive="zlib-$zlib_version.tar.gz"
# The project's release asset and its current/fossil download URLs carry
# the identical upstream archive. A retired or unavailable URL can return an
# HTML page with HTTP 200, so validate the bytes before accepting any mirror.
zlib_url=""
for candidate in "https://github.com/madler/zlib/releases/download/v$zlib_version/$zlib_archive" \
    "https://zlib.net/$zlib_archive" "https://zlib.net/fossils/$zlib_archive"; do
  if curl --fail --location --retry 3 "$candidate" -o "$zlib_archive"; then
    actual="$(openssl dgst -sha256 "$zlib_archive" | awk '{print $NF}')"
    if [[ "$actual" == "$zlib_sha256" ]]; then
      zlib_url="$candidate"
      break
    fi
    echo "zlib archive checksum mismatch from $candidate" >&2
  fi
  rm -f "$zlib_archive"
done
[[ -n "$zlib_url" ]] || { echo "No verified zlib source archive available" >&2; exit 1; }
tar -xf "$zlib_archive"
zlib_dir="$work/zlib-install"
cd "zlib-$zlib_version"
if [[ "$rid" == win-x64 ]]; then
  make -f win32/Makefile.gcc -j "${FFMPEG_JOBS:-4}" libz.a
  mkdir -p "$zlib_dir/include" "$zlib_dir/lib"
  cp zlib.h zconf.h "$zlib_dir/include/"
  cp libz.a "$zlib_dir/lib/"
else
  ./configure --static --prefix="$zlib_dir"
  make -j "${FFMPEG_JOBS:-4}"
  make install
fi
cd "$work"
archive="ffmpeg-$version.tar.xz"
url="https://ffmpeg.org/releases/$archive"
curl --fail --location --retry 3 "$url" -o "$archive"
actual="$(openssl dgst -sha256 "$archive" | awk '{print $NF}')"
[[ "$actual" == "$sha256" ]] || { echo "FFmpeg source checksum mismatch" >&2; exit 1; }
tar -xf "$archive"
cd "ffmpeg-$version"
# Apply the upstream fix for the hflip filter selected by the ffmpeg CLI
# (CVE-2026-151033). Verify the patch itself and require an exact apply.
hflip_patch="$root/scripts/ffmpeg-patches/24f8e5d-hflip.patch"
hflip_patch_sha256=e13fad42029999911ecbbf1cce2cc4eb64dff7515f3b5ec62f7a3aebf99cbd72
actual="$(tr -d '\r' < "$hflip_patch" | openssl dgst -sha256 | awk '{print $NF}')"
[[ "$actual" == "$hflip_patch_sha256" ]] || { echo "FFmpeg hflip patch checksum mismatch" >&2; exit 1; }
tr -d '\r' < "$hflip_patch" | patch -p1 -F0 -t
grep -Fq 's->bayer_plus1    = (pix_desc->flags & AV_PIX_FMT_FLAG_BAYER && !(inlink->w & 1)) + 1;' libavfilter/vf_hflip.c
# MOV includes MP4, INSV and HEIF; AVI is the other supported video container.
# No networking, capture devices, players or arbitrary output formats.
options=(--enable-static --disable-shared --disable-autodetect --enable-zlib
  "--extra-cflags=-I$zlib_dir/include" "--extra-ldflags=-L$zlib_dir/lib"
  --disable-ffplay --disable-doc --disable-debug
  --disable-network --disable-avdevice --disable-encoders --enable-encoder=rawvideo
  --disable-muxers --enable-muxer=rawvideo --disable-demuxers --enable-demuxer=mov,avi,image2,image2pipe
  --disable-protocols --enable-protocol=file,pipe --disable-filters
  --enable-filter=scale,format,null,buffer,buffersink,abuffer,abuffersink,anull,aresample,trim,atrim,setpts,asetpts
  --disable-x86asm)
if [[ "$rid" == win-x64 ]]; then
  options+=(--disable-pthreads --enable-w32threads --extra-ldflags=-static-libgcc)
fi
./configure --prefix="$work/install" "${options[@]}"
# NVD flags the general FFmpeg distribution, including filters we don't ship.
# Assert the actual generated configuration, not just configure arguments.
while read -r cve filters; do
  [[ -z "$cve" || "$cve" == \#* ]] && continue
  for filter in $filters; do
    grep -qx "#define CONFIG_${filter}_FILTER 0" config_components.h ||
      { echo "$cve: affected filter $filter is not disabled" >&2; exit 1; }
  done
done < <(tr -d '\r' < "$root/scripts/ffmpeg-disabled-filter-cves.txt")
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
  "$target/$tool$suffix" -version
done
# Fail at native build time, rather than silently treating a missing PNG
# decoder as a non-match in the import planner.
fixture="$root/PhotoSorterEngineTests/TestData/Comparison/original.png"
"$target/ffprobe$suffix" -v error -select_streams v:0 -show_entries stream=width,height -of json -i "$fixture"
"$target/ffmpeg$suffix" -v error -nostdin -noautorotate -i "$fixture" -map 0:v:0 -frames:v 1 -c:v rawvideo -pix_fmt rgba -threads 1 -f rawvideo pipe:1 > "$work/png-smoke.rgba"
[[ $(wc -c < "$work/png-smoke.rgba") -eq 393216 ]] || { echo "PNG decode returned wrong byte count" >&2; exit 1; }
cp "$work/$archive" "$work/$zlib_archive" COPYING.LGPLv2.1 LICENSE.md config.h config_components.h "$target/"
cp "$hflip_patch" "$target/"
cp "$root/scripts/ffmpeg-disabled-filter-cves.txt" "$target/"
cp "$work/zlib-$zlib_version/LICENSE" "$target/zlib-LICENSE.txt"
cp "$root/scripts/build-ffmpeg.sh" "$target/build-ffmpeg.sh"
{
  printf 'Source: %s\nSHA256: %s\nRID: %s\n' "$url" "$sha256" "$rid"
  printf 'zlib source: %s\nzlib SHA256: %s\n' "$zlib_url" "$zlib_sha256"
  printf 'Applied FFmpeg patch: %s\nPatch SHA256: %s\n' '24f8e5dc69c12bb0eb8bcf471ff00fbb0c9ac49d' "$hflip_patch_sha256"
  printf 'Configure: '; printf '%q ' "${options[@]}"; printf '\n'
} > "$target/distribution-source.txt"
echo "Built FFmpeg $version tools for $rid in $target"
