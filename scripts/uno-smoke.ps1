param([ValidateRange(500,100000)][int]$CollectionSize = 500, [string]$Executable, [switch]$CheckPicker, [switch]$CheckVirtualization, [ValidateSet('Light', 'Dark')][string]$ExpectedTheme)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("photosorter-smoke-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$marker = Join-Path $root "loaded.txt"
$pickerMarker = Join-Path $root "picker.txt"
$selection = Join-Path $root "selected"
$virtualizationMarker = Join-Path $root "virtualization.txt"
$themeMarker = Join-Path $root "theme.txt"
$layoutMarker = Join-Path $root "layout.txt"
New-Item -ItemType Directory -Path $selection | Out-Null
$env:PHOTOSORTER_SMOKE_MARKER = $marker
$env:PHOTOSORTER_SMOKE_SETTINGS_PATH = Join-Path $root "settings.json"
if ($CheckPicker) { $env:PHOTOSORTER_SMOKE_PICKER_MARKER = $pickerMarker }
if ($ExpectedTheme) { $env:PHOTOSORTER_SMOKE_THEME_MARKER = $themeMarker }
if ($IsMacOS) { $env:PHOTOSORTER_SMOKE_LAYOUT_MARKER = $layoutMarker }
if ($CheckVirtualization) {
    $source = Join-Path $root 'media'
    New-Item -ItemType Directory -Path $source | Out-Null
    $fixture = 'PhotoSorterEngineTests/TestData/Canon/Canon_40D.jpg'
    $env:PHOTOSORTER_SMOKE_COLLECTION_SIZE = "$CollectionSize"
    1..$CollectionSize | ForEach-Object { Copy-Item $fixture (Join-Path $source "$_.jpg") }
    @{ Source = $source; Destination = $selection } | ConvertTo-Json | Set-Content -Encoding utf8 $env:PHOTOSORTER_SMOKE_SETTINGS_PATH
    $env:PHOTOSORTER_SMOKE_VIRTUALIZATION_MARKER = $virtualizationMarker
}
$project = "PhotoSorter.UI.Uno/PhotoSorter.UI.Uno.csproj"
$arguments = @("run", "--project", $project, "-f", "net10.0-desktop", "-c", "Release", "--no-build", "--no-restore")
$env:PHOTOSORTER_SMOKE_VIDEO = (Resolve-Path 'PhotoSorterEngineTests/TestData/smoke.mp4').Path
$process = if ($Executable) {
    Start-Process -FilePath (Resolve-Path $Executable).Path -WorkingDirectory $root -PassThru
} else { Start-Process dotnet -ArgumentList $arguments -PassThru }
$appId = $null
function Wait-Marker([string]$path, [int]$seconds) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    while (!(Test-Path $path) -and [DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "Uno exited before marker: $($process.ExitCode)" }
        Start-Sleep -Milliseconds 250
    }
    if (!(Test-Path $path)) { throw "Uno did not produce marker within timeout: $path" }
    Get-Content -Raw $path
}
try {
    $appId = [int](Wait-Marker $marker 60)
    if (!(Get-Process -Id $appId -ErrorAction SilentlyContinue)) { throw "Uno process stopped after loading" }
    Write-Host "Workbench loaded; app PID $appId"
    if ($ExpectedTheme) {
        $actualTheme = (Wait-Marker $themeMarker 30).Trim()
        if ($actualTheme -ne $ExpectedTheme) { throw "Expected system theme $ExpectedTheme, got $actualTheme" }
        Write-Host "Workbench uses the $actualTheme system theme."
    }
    if ($CheckVirtualization) {
        $result = (Wait-Marker $virtualizationMarker 300).Trim() -split ' '
        if ($result.Count -ne 5 -or [int]$result[0] -ne $CollectionSize -or [int]$result[1] -lt 1 -or [int]$result[1] -ge 100 -or $result[2] -ne 'Ready' -or $result[3] -ne 'True' -or [int]$result[4] -lt 1 -or [int]$result[4] -ge 100) {
            throw "File list did not virtualize $CollectionSize planned items: $result"
        }
        Write-Host "Both views virtualized $CollectionSize items (table $($result[1]), grid $($result[4]) realized containers); thumbnail, details, selection and viewer checks passed."
        $metrics = (Wait-Marker "$virtualizationMarker.metrics" 10).Trim()
        Write-Host $metrics
        New-Item -ItemType Directory -Force TestResults | Out-Null
        $metrics | Set-Content "TestResults/ui-benchmark-$CollectionSize.txt"
        try {
            $importResult = (Wait-Marker "$virtualizationMarker.import" 90).Trim()
            if ($importResult -ne "Copy Move Results OK") { throw "Uno import smoke failed: $importResult" }
        } finally {
            if (Test-Path "$virtualizationMarker.import.trace") { Get-Content "$virtualizationMarker.import.trace" | Write-Host }
        }
        Write-Host "Uno Copy, Move, result details and moved photo decoding passed."
    }
    if ($IsLinux) {
        $window = $null
        for ($i=0; $i -lt 20 -and !$window; $i++) {
            $window = & xdotool search --onlyvisible --name "PhotoSorter" 2>$null | Select-Object -First 1
            if (!$window) { Start-Sleep -Milliseconds 250 }
        }
        if (!$window) { throw "No visible X11 PhotoSorter window" }
        Write-Host "Visible X11 window: $window"
        New-Item -ItemType Directory -Force TestResults | Out-Null
        $geometry = (& xdotool getwindowgeometry --shell $window | Out-String) | ConvertFrom-StringData
        if ($LASTEXITCODE -or [int]$geometry.WIDTH -lt 100 -or [int]$geometry.HEIGHT -lt 100) { throw "Invalid X11 window geometry" }
        $capture = 'TestResults/uno-screen.png'
        $image = 'TestResults/uno-window.png'
        $deadline = [DateTime]::UtcNow.AddSeconds(40)
        $rendered = $false
        do {
            & scrot --overwrite $capture
            if ($LASTEXITCODE) { throw "Failed to capture X11 screen" }
            & convert $capture -crop "$($geometry.WIDTH)x$($geometry.HEIGHT)+$($geometry.X)+$($geometry.Y)" +repage $image
            if ($LASTEXITCODE) { throw "Failed to crop X11 window" }
            $colors = & identify -format '%k' $image
            if ($LASTEXITCODE) { throw "Failed to inspect X11 window screenshot" }
            $rendered = [int]$colors -ge 20
            if (!$rendered) { Start-Sleep -Milliseconds 500 }
        } while (!$rendered -and [DateTime]::UtcNow -lt $deadline)
        if (!$rendered) { throw "X11 window did not render visible interface content" }
        Write-Host "Rendered X11 window captured ($colors colors)."
    }
    if ($IsMacOS) {
        New-Item -ItemType Directory -Force TestResults | Out-Null
        $layout = Wait-Marker $layoutMarker 30
        Write-Host "Workbench layout: $layout"
        Write-Host "Native window: $(Wait-Marker "$layoutMarker.window" 30)"
        if ($layout -notmatch 'page=([0-9.]+)x') { throw "Missing XAML width in layout marker: $layout" }
        & swift scripts/uno-window-smoke.macos.swift $appId TestResults/uno-window-macos.png $Matches[1]
        if ($LASTEXITCODE) { throw "macOS window rendering check failed ($LASTEXITCODE)" }
    }
    if ($CheckPicker) {
        if (!$IsWindows) { throw "Picker automation requires Windows" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/uno-picker-smoke.windows.ps1 -AppId $appId -Selection $selection
        if ($LASTEXITCODE) { throw "Windows native folder dialog automation failed ($LASTEXITCODE)" }
        $source = Wait-Marker "$pickerMarker.source" 30
        if ($source -ne $selection) { throw "Source picker returned '$source', expected '$selection'" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/uno-picker-smoke.windows.ps1 -AppId $appId -Selection $selection
        if ($LASTEXITCODE) { throw "Windows destination picker automation failed ($LASTEXITCODE)" }
        $destination = Wait-Marker "$pickerMarker.destination" 30
        if ($destination -ne $selection) { throw "Destination picker returned '$destination', expected '$selection'" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/uno-picker-smoke.windows.ps1 -AppId $appId -Cancel
        if ($LASTEXITCODE) { throw "Windows picker cancellation automation failed ($LASTEXITCODE)" }
        $selected = Wait-Marker $pickerMarker 30
        if ($selected -ne $selection) { throw "Cancelling picker changed source to '$selected', expected '$selection'" }
        $settings = Get-Content -Raw $env:PHOTOSORTER_SMOKE_SETTINGS_PATH | ConvertFrom-Json
        if ($settings.Source -ne $selection -or $settings.Destination -ne $selection) { throw "Selected folders were not applied to workbench settings" }
        Write-Host "Native folder pickers selected the same directory and cancellation preserved the source."
    }
} finally {
    if ($IsWindows -and !$process.HasExited) { taskkill /PID $process.Id /T /F | Out-Null }
    if ($appId) { Stop-Process -Id $appId -Force -ErrorAction SilentlyContinue }
    if (!$process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:PHOTOSORTER_SMOKE_MARKER,Env:PHOTOSORTER_SMOKE_PICKER_MARKER,Env:PHOTOSORTER_SMOKE_VIRTUALIZATION_MARKER,Env:PHOTOSORTER_SMOKE_THEME_MARKER,Env:PHOTOSORTER_SMOKE_LAYOUT_MARKER,Env:PHOTOSORTER_SMOKE_SETTINGS_PATH,Env:PHOTOSORTER_SMOKE_VIDEO -ErrorAction SilentlyContinue
}
