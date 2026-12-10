$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'PhotoSorter.CLI/PhotoSorter.CLI.csproj'
$temp = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString())
$oldFfmpeg = $env:PHOTOSORTER_FFMPEG_PATH
function Invoke-DotnetChecked {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $LASTEXITCODE" }
}
try {
    New-Item -ItemType Directory -Path "$temp/source", "$temp/destination" -Force | Out-Null
    $source = Join-Path $temp 'source'
    $destination = Join-Path $temp 'destination'
    $photo = Join-Path $source 'photo.jpg'
    Copy-Item (Join-Path $root 'PhotoSorterEngineTests/TestData/Canon/Canon_40D.jpg') $photo
    $hash = (Get-FileHash $photo).Hash
    Push-Location (Split-Path -Parent $project)
    try { Invoke-DotnetChecked run --no-build -c Release -- --PhotoSorter:Action=Help }
    finally { Pop-Location }
    $built = Join-Path $root 'PhotoSorter.CLI/bin/Release/net10.0/PhotoSorter.CLI.dll'
    Push-Location (Split-Path -Parent $built)
    try { Invoke-DotnetChecked $built --PhotoSorter:Action=Help }
    finally { Pop-Location }
    Invoke-DotnetChecked publish $project -c Release --no-restore -o "$temp/publish"
    $published = Join-Path $temp 'publish/PhotoSorter.CLI.dll'
    $env:PHOTOSORTER_FFMPEG_PATH = Join-Path $temp 'missing-ffmpeg'
    Push-Location $temp
    try {
        Invoke-DotnetChecked $published --PhotoSorter:Action=Help
        $parameters = @("--PhotoSorter:SourceDirectory=$source", "--PhotoSorter:DestinationDirectory=$destination", '--PhotoSorter:NamePattern=%YYYY%/%MM%', '--PhotoSorter:UseFileCreationDateIfNoExif=false')
        $preview = & dotnet $published @parameters --PhotoSorter:Action=TestOnly --PhotoSorter:DateDiagnostics=true
        if ($LASTEXITCODE -ne 0) { throw "Preview failed: $LASTEXITCODE" }
        $preview | Write-Output
        $previewText = $preview -join "`n"
        foreach ($expected in @('2008-05-30', 'Exif/DateTimeOriginal', 'DigitizationNotAllowed', 'ModificationNotAllowed', 'FileSystemFallbackDisabled')) {
            if (!$previewText.Contains($expected)) { throw "Date diagnostics missing: $expected" }
        }
        if ((Get-FileHash $photo).Hash -ne $hash -or @(Get-ChildItem $destination -Recurse -File).Count -ne 0) { throw 'TestOnly modified files' }
        Invoke-DotnetChecked $published @parameters --PhotoSorter:Action=Sort --PhotoSorter:UseCopyInsteadOfMove=true
        $copied = Join-Path $destination '2008/05/photo.jpg'
        if (!(Test-Path $photo) -or (Get-FileHash $copied).Hash -ne $hash) { throw 'Copy smoke failed' }
        Remove-Item $copied
        Invoke-DotnetChecked $published @parameters --PhotoSorter:Action=Sort --PhotoSorter:UseCopyInsteadOfMove=false
        if ((Test-Path $photo) -or (Get-FileHash $copied).Hash -ne $hash) { throw 'Move smoke failed' }
    } finally { Pop-Location }
} finally {
    $env:PHOTOSORTER_FFMPEG_PATH = $oldFfmpeg
    if (Test-Path $temp) { Remove-Item $temp -Recurse -Force }
}
