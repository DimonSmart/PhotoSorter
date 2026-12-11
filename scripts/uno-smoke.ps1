param([switch]$CheckPicker)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ("photosorter-smoke-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$marker = Join-Path $root "loaded.txt"
$pickerMarker = Join-Path $root "picker.txt"
$selection = Join-Path $root "selected"
New-Item -ItemType Directory -Path $selection | Out-Null
$env:PHOTOSORTER_SMOKE_MARKER = $marker
$env:PHOTOSORTER_SMOKE_SETTINGS_PATH = Join-Path $root "settings.json"
if ($CheckPicker) { $env:PHOTOSORTER_SMOKE_PICKER_MARKER = $pickerMarker }
$project = "PhotoSorter.UI.Uno/PhotoSorter.UI.Uno.csproj"
$arguments = @("run", "--project", $project, "-f", "net10.0-desktop", "-c", "Release", "--no-build", "--no-restore")
$process = Start-Process dotnet -ArgumentList $arguments -PassThru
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
    if ($IsLinux) {
        $window = $null
        for ($i=0; $i -lt 20 -and !$window; $i++) {
            $window = & xdotool search --onlyvisible --name "PhotoSorter" 2>$null | Select-Object -First 1
            if (!$window) { Start-Sleep -Milliseconds 250 }
        }
        if (!$window) { throw "No visible X11 PhotoSorter window" }
        Write-Host "Visible X11 window: $window"
        New-Item -ItemType Directory -Force TestResults | Out-Null
        & scrot --overwrite TestResults/uno-window.png
        if ($LASTEXITCODE) { throw "Failed to capture X11 window" }
    }
    if ($CheckPicker) {
        if (!$IsWindows) { throw "Picker automation requires Windows" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/uno-picker-smoke.windows.ps1 -AppId $appId -Selection $selection
        if ($LASTEXITCODE) { throw "Windows native folder dialog automation failed ($LASTEXITCODE)" }
        $selected = Wait-Marker $pickerMarker 30
        if ($selected -ne $selection) { throw "Folder picker returned '$selected', expected '$selection'" }
        Write-Host "Native folder picker returned expected directory."
    }
} finally {
    if ($IsWindows -and !$process.HasExited) { taskkill /PID $process.Id /T /F | Out-Null }
    if ($appId) { Stop-Process -Id $appId -Force -ErrorAction SilentlyContinue }
    if (!$process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:PHOTOSORTER_SMOKE_MARKER,Env:PHOTOSORTER_SMOKE_PICKER_MARKER,Env:PHOTOSORTER_SMOKE_SETTINGS_PATH -ErrorAction SilentlyContinue
}
