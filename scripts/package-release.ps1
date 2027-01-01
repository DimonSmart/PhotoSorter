param(
    [Parameter(Mandatory)][ValidateSet('win-x64','linux-x64','osx-arm64')][string]$Rid,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$work = Join-Path ([IO.Path]::GetTempPath()) ("photosorter-release-" + [Guid]::NewGuid().ToString("N"))
$dist = Join-Path $root 'artifacts/release'
$report = Join-Path $root "TestResults/release-$Rid"
New-Item -ItemType Directory -Force $work,$dist,$report | Out-Null
function Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Command failed: $LASTEXITCODE" }
}
function AuditedPublish([string]$Project, [string[]]$Arguments) {
    & dotnet @Arguments 2>&1 | Tee-Object -FilePath "$report/$Project-audit.log" | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Audited publish failed for $Project ($LASTEXITCODE)" }
}
function Package([string]$Source, [string]$Name) {
    $file = if ($IsLinux) { Join-Path $dist "$Name.tar.gz" } else { Join-Path $dist "$Name.zip" }
    if ($IsLinux) { Checked tar @('-czf', $file, '-C', $Source, '.') }
    elseif ($IsMacOS) { Checked ditto @('-c','-k','--sequesterRsrc',$Source,$file) }
    else { Compress-Archive -Path "$Source/*" -DestinationPath $file -Force }
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($file))" | Set-Content -Encoding ascii "$file.sha256"
    $unpacked = Join-Path $work "$Name-unpacked"
    New-Item -ItemType Directory $unpacked | Out-Null
    if ($IsLinux) { Checked tar @('-xzf',$file,'-C',$unpacked) }
    elseif ($IsMacOS) { Checked ditto @('-x','-k',$file,$unpacked) }
    else { Expand-Archive -Path $file -DestinationPath $unpacked }
    return $unpacked
}
try {
    $desktop = Join-Path $work 'desktop'
    $cli = Join-Path $work 'cli'
    $native = Join-Path $root "PhotoSorterEngine/FFmpeg/$Rid/distribution-source.txt"
    if (!(Test-Path $native)) { throw "Missing pinned native distribution for $Rid" }
    # Audit the exact self-contained RID restore used for publish. NuGetAudit
    # covers direct + transitive dependencies; every severity and audit-feed
    # failure is an error. Force evaluation rather than reusing a stale restore.
    # This avoids a .NET CLI package-list vulnerability reporting crash on Windows.
    $auditArgs = @('-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:NuGetAuditLevel=low',
        '-p:RestoreForceEvaluate=true','-p:WarningsAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905')
    $versionArgs = @("-p:Version=$Version", "-p:ApplicationDisplayVersion=$($Version.Split('-')[0])", '-p:PublishTrimmed=false') + $auditArgs
    $buildNumber = if ($env:GITHUB_RUN_NUMBER -match '^[1-9][0-9]*$') { $env:GITHUB_RUN_NUMBER } else { '1' }
    $guiArgs = @('publish','PhotoSorter.UI.Uno/PhotoSorter.UI.Uno.csproj','-c','Release','-f','net10.0-desktop','-r',$Rid,'--self-contained','true') + $versionArgs + @("-p:ApplicationVersion=$buildNumber")
    if ($IsMacOS) {
        AuditedPublish 'PhotoSorter.UI.Uno' ($guiArgs + @('-p:PackageFormat=app'))
        $bundle = Get-ChildItem "PhotoSorter.UI.Uno/bin/Release/net10.0-desktop/$Rid/publish" -Directory -Filter '*.app' | Select-Object -First 1
        if (!$bundle) { throw 'Uno did not produce an app bundle' }
        New-Item -ItemType Directory $desktop | Out-Null
        Checked ditto @($bundle.FullName,(Join-Path $desktop $bundle.Name))
    } else { AuditedPublish 'PhotoSorter.UI.Uno' ($guiArgs + @('-o',$desktop)) }
    AuditedPublish 'PhotoSorter.CLI' (@('publish','PhotoSorter.CLI/PhotoSorter.CLI.csproj','-c','Release','-r',$Rid,'--self-contained','true','-o',$cli) + $versionArgs)

    foreach ($project in @('PhotoSorter.UI.Uno','PhotoSorter.CLI')) {
        $path = "$project/$project.csproj"
        # Capture the dependency graph from the audited publish; do not restore
        # again with a different RID/framework graph merely to list packages.
        Copy-Item "$project/obj/project.assets.json" "$report/$project-assets.json"
        dotnet list $path package --include-transitive --no-restore --format json > "$report/$project-packages.json"
        if ($LASTEXITCODE) { throw "Dependency inventory failed for $project" }
    }
    & "$PSScriptRoot/collect-package-notices.ps1" -ReportDirectory $report
    Copy-Item $native "$report/ffmpeg-source.txt"
    Copy-Item (Join-Path (Split-Path -Parent $native) 'config_components.h') "$report/ffmpeg-config-components.h"
    foreach ($target in @($desktop,$cli)) {
        Copy-Item 'THIRD-PARTY-NOTICES.md' $target
        Copy-Item 'README.md' $target
        if (Test-Path 'LICENSE') { Copy-Item 'LICENSE' $target }
        Copy-Item "$report/*" $target -Recurse
        if (!$IsWindows) {
            Get-ChildItem $target -Recurse -File | Where-Object { $_.Name -in @('ffmpeg','ffprobe') } | ForEach-Object {
                Checked chmod @('+x', $_.FullName)
            }
        }
        if (!(Get-ChildItem $target -Recurse -File -Filter 'distribution-source.txt')) { throw "Native media payload missing in $target" }
    }
    $guiExtracted = Package $desktop "PhotoSorter-$Version-$Rid"
    $cliExtracted = Package $cli "PhotoSorter.CLI-$Version-$Rid"
    $suffix = if ($IsWindows) { '.exe' } else { '' }
    $cliExecutable = Join-Path $cliExtracted "PhotoSorter.CLI$suffix"
    if ($IsMacOS) {
        $bundle = Get-ChildItem $guiExtracted -Directory -Filter '*.app' | Select-Object -First 1
        $exeName = & /usr/libexec/PlistBuddy -c 'Print CFBundleExecutable' "$($bundle.FullName)/Contents/Info.plist"
        if ($LASTEXITCODE) { throw 'Missing macOS executable in bundle' }
        $guiExecutable = Join-Path $bundle.FullName "Contents/MacOS/$exeName"
    } else { $guiExecutable = Join-Path $guiExtracted "PhotoSorter.UI.Uno$suffix" }
    if (!(Test-Path $cliExecutable) -or !(Test-Path $guiExecutable)) { throw 'Published executable missing after extraction' }
    & "$PSScriptRoot/cli-smoke.ps1" -PublishedExecutable $cliExecutable
    if ($IsLinux) {
        Checked xvfb-run @('-a','dbus-run-session','--','pwsh','-File',"$PSScriptRoot/uno-smoke.ps1",'-Executable',$guiExecutable,'-CheckVirtualization')
    } else {
        & "$PSScriptRoot/uno-smoke.ps1" -Executable $guiExecutable -CheckVirtualization
    }
    if ($IsLinux) {
        Copy-Item (Join-Path $root 'TestResults/uno-window.png') (Join-Path $dist 'uno-window-linux.png')
    }
    Write-Host "Both $Rid distribution archives passed smoke tests."
} finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
