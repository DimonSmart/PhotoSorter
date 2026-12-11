$ErrorActionPreference = 'Stop'
$marker = Join-Path ([IO.Path]::GetTempPath()) ("photosorter-smoke-" + [Guid]::NewGuid().ToString("N"))
$env:PHOTOSORTER_SMOKE_MARKER = $marker
$project = "PhotoSorter.UI.Uno/PhotoSorter.UI.Uno.csproj"
$arguments = @("run", "--project", $project, "-f", "net10.0-desktop", "-c", "Release", "--no-build", "--no-restore")
$process = Start-Process dotnet -ArgumentList $arguments -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while (!(Test-Path $marker) -and [DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "Uno exited before Workbench loaded: $($process.ExitCode)" }
        Start-Sleep -Milliseconds 250
    }
    if (!(Test-Path $marker)) { throw "Workbench did not load within timeout" }
    Write-Host (Get-Content $marker)
} finally {
    if (!$process.HasExited) {
        if ($IsWindows) { taskkill /PID $process.Id /T /F | Out-Null }
        else { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item $marker -ErrorAction SilentlyContinue
    Remove-Item Env:PHOTOSORTER_SMOKE_MARKER -ErrorAction SilentlyContinue
}
