# Restore the pinned Windows x64 LGPL shared build. No binaries are committed.
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This installer is for Windows x64 only.' }
$url = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2025-08-31-13-00/ffmpeg-n6.1.3-win64-lgpl-shared-6.1.zip'
$sha256 = 'B5AF042081D2F7887C18894801E1D91CCB6D565EBCEA0D32C0070869F5F611CC'
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'PhotoSorterEngine/FFmpeg/win-x64'
$temp = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString())
try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    $archive = Join-Path $temp 'ffmpeg.zip'
    Invoke-WebRequest -Uri $url -OutFile $archive
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $sha256) {
        throw 'FFmpeg archive SHA-256 mismatch.'
    }
    Expand-Archive -Path $archive -DestinationPath $temp
    $dist = Join-Path $temp 'ffmpeg-n6.1.3-win64-lgpl-shared-6.1'
    $bin = Join-Path $dist 'bin'
    foreach ($dll in @('avcodec-60.dll','avformat-60.dll','avutil-58.dll','swresample-4.dll','swscale-7.dll')) {
        if (!(Test-Path (Join-Path $bin $dll) -PathType Leaf)) { throw "Missing $dll in verified FFmpeg archive." }
    }
    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item (Join-Path $bin '*.dll') $target
    Get-ChildItem $dist -Force | Where-Object Name -ne 'bin' | Copy-Item -Destination $target -Recurse
    "Source: $url`nSHA256: $sha256" | Set-Content (Join-Path $target 'distribution-source.txt')
    Write-Host "Restored FFmpeg 6.1.3 LGPL shared libraries to $target"
} finally {
    if (Test-Path $temp) { Remove-Item $temp -Recurse -Force }
}
