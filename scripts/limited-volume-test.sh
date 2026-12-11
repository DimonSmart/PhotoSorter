#!/usr/bin/env bash
# Only mount a fresh, disposable filesystem; never fill a host volume.
set -euo pipefail
mountpoint="$(mktemp -d)"
cleanup() {
  if mountpoint -q "$mountpoint"; then sudo umount "$mountpoint"; fi
  rmdir "$mountpoint"
}
trap cleanup EXIT
sudo mount -t tmpfs -o "size=1m,uid=$(id -u),gid=$(id -g),mode=0700" tmpfs "$mountpoint"
PHOTOSORTER_TEST_LIMITED_VOLUME="$mountpoint" dotnet test PhotoSorterEngineTests/PhotoSorterEngineTests.csproj -c Release --no-build --filter FullyQualifiedName~RealLimitedVolumeAndCrossVolumeMove --logger 'console;verbosity=detailed'
