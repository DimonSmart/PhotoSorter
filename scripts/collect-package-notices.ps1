param([Parameter(Mandatory)][string]$ReportDirectory)
$ErrorActionPreference = 'Stop'
$noticeRoot = Join-Path $ReportDirectory 'dependency-notices'
New-Item -ItemType Directory -Force $noticeRoot | Out-Null
$seen = @{}
foreach ($assetsFile in Get-ChildItem $ReportDirectory -Filter '*-assets.json') {
    $assets = Get-Content -Raw $assetsFile.FullName | ConvertFrom-Json
    foreach ($entry in $assets.libraries.PSObject.Properties) {
        if ($entry.Value.type -ne 'package' -or $seen.ContainsKey($entry.Name)) { continue }
        $folder = $null
        foreach ($packageRoot in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path $packageRoot $entry.Value.path
            if (Test-Path -LiteralPath $candidate) { $folder = $candidate; break }
        }
        if (!$folder) { throw "Restored dependency missing: $($entry.Name)" }
        $spec = Get-ChildItem -LiteralPath $folder -Filter '*.nuspec' -File | Select-Object -First 1
        if (!$spec) { throw "Package metadata missing: $($entry.Name)" }
        [xml]$xml = Get-Content -Raw $spec.FullName
        $meta = $xml.package.metadata
        $dest = Join-Path $noticeRoot ($entry.Name -replace '[^a-zA-Z0-9._-]', '_')
        New-Item -ItemType Directory -Force $dest | Out-Null
        Copy-Item -LiteralPath $spec.FullName -Destination $dest
        $license = $meta.license
        $licenseText = if ($license -is [System.Xml.XmlElement]) { $license.InnerText } else { [string]$license }
        $licenseType = if ($license -is [System.Xml.XmlElement]) { $license.GetAttribute('type') } else { '' }
        if ($licenseType -eq 'file') {
            $prefix = [IO.Path]::GetFullPath($folder).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
            $declared = [IO.Path]::GetFullPath((Join-Path $folder $licenseText))
            if (!$declared.StartsWith($prefix, [StringComparison]::Ordinal) -or !(Test-Path -LiteralPath $declared -PathType Leaf)) {
                throw "Invalid declared license file: $($entry.Name)"
            }
            Copy-Item -LiteralPath $declared -Destination $dest
        }
        Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^(LICENSE|NOTICE|COPYING|THIRD[-_ ]?PARTY)' } | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
        }
        $seen[$entry.Name] = [ordered]@{
            package = $entry.Name
            licenseType = $licenseType
            license = $licenseText
            licenseUrl = [string]$meta.licenseUrl
            copyright = [string]$meta.copyright
            noticeFiles = @(Get-ChildItem -LiteralPath $dest -File | Select-Object -ExpandProperty Name)
        }
    }
}
@($seen.Values | Sort-Object { $_.package }) | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $noticeRoot 'inventory.json')
