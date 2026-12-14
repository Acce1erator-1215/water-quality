param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [string]$DotNet = 'dotnet',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '2.5.8',
    [switch]$GitHubAssets
)

$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$projectFile = Join-Path $projectRoot 'WaterQuality/WaterQuality.csproj'
$usageOrigin = (Get-Content -LiteralPath (Join-Path $projectRoot 'Usage/production-origin.txt') -Raw).Trim()
$stage = Join-Path ([IO.Path]::GetTempPath()) ('water-release-' + [guid]::NewGuid())
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }

function Run-DotNet {
    & $DotNet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet exited with code $LASTEXITCODE" }
}

function New-Archive($root, $name) {
    $archive = Join-Path $stage $name
    [IO.Compression.ZipFile]::CreateFromDirectory($root, $archive, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
    $archive
}

function Copy-Notices($publish, $selfContained) {
    $notices = Join-Path $publish 'ThirdParty'
    New-Item -ItemType Directory -Path $notices | Out-Null
    foreach ($crate in $metadata.packages) {
        if (!$crate.source) { continue }
        $folder = Split-Path -Parent $crate.manifest_path
        $legal = Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(LICENSE|COPYING|NOTICE|COPYRIGHT)'
        if (!$legal) { throw "Missing license for $($crate.name)" }
        $destination = Join-Path $notices "Rust/$($crate.name)-$($crate.version)"
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        foreach ($file in $legal) { Copy-Item -LiteralPath $file.FullName -Destination $destination }
    }
    $locks = Get-Content -LiteralPath (Join-Path $projectRoot 'WaterQuality/packages.win-x64.lock.json') -Raw | ConvertFrom-Json -AsHashtable
    $versions = [ordered]@{}
    foreach ($framework in $locks.dependencies.Values) {
        foreach ($package in $framework.GetEnumerator()) {
            if ($package.Value.resolved) { $versions[$package.Key] = $package.Value.resolved }
        }
    }
    if ($selfContained) {
        $assets = Get-Content -LiteralPath (Join-Path $projectRoot 'WaterQuality/obj/project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
        foreach ($framework in $assets.project.frameworks.Values) {
            foreach ($package in $framework.downloadDependencies) {
                if ($package.name -match '^Microsoft\.(NETCore|WindowsDesktop|AspNetCore)\.App\.Runtime\.win-x64$') {
                    $versions[$package.name] = ($package.version.Trim('[', ']') -split ',')[0].Trim()
                }
            }
        }
    }
    foreach ($name in $versions.Keys) {
        $version = $versions[$name]
        "$name $version https://www.nuget.org/packages/$name/$version" | Add-Content -LiteralPath (Join-Path $notices 'dependencies.txt')
        $packageDir = Join-Path $nuget ($name.ToLowerInvariant() + '/' + $version)
        if (!(Test-Path -LiteralPath $packageDir)) { continue }
        $legal = Get-ChildItem -LiteralPath $packageDir -File | Where-Object { $_.Name -match '^(license|licence|copyright|third.?party.?notice|notice)' }
        if ($legal) {
            $destination = Join-Path $notices $name
            New-Item -ItemType Directory -Path $destination | Out-Null
            foreach ($file in $legal) { Copy-Item -LiteralPath $file.FullName -Destination $destination }
        }
    }

}

New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$manifest = Join-Path $projectRoot 'ReplayCore/Cargo.toml'
$env:CARGO_TARGET_DIR = Join-Path $projectRoot 'ReplayCore/target'
$env:RUSTFLAGS = '-C target-feature=+crt-static'
if ((rustc -vV) -notcontains 'host: x86_64-pc-windows-msvc') { throw 'Use x64 MSVC Rust for Windows releases.' }
cargo test --release --locked --manifest-path $manifest
if ($LASTEXITCODE) { throw 'Rust tests failed' }
cargo build --release --locked --manifest-path $manifest
if ($LASTEXITCODE) { throw 'Rust build failed' }
$metadata = cargo metadata --locked --manifest-path $manifest --format-version 1 | ConvertFrom-Json
if ($LASTEXITCODE -or !$metadata.packages) { throw 'Rust metadata failed' }
$nativeHash = (Get-FileHash (Join-Path $env:CARGO_TARGET_DIR 'release/water_replay.dll')).Hash
Run-DotNet run --project (Join-Path $projectRoot 'Regression/WaterQuality.Regression.csproj') -c Release

Run-DotNet run --project (Join-Path $projectRoot 'Regression/WaterQuality.Regression.csproj') -c Release --no-build -- --languages

$lightName = if ($GitHubAssets) { 'water-quality-windows-x64-lite.zip' } else { '水質檢測器-Windows-x64_lite.zip' }
$fullName = if ($GitHubAssets) { 'water-quality-windows-x64.zip' } else { '水質檢測器-Windows-x64.zip' }
$sourceName = if ($GitHubAssets) { 'water-quality-source.zip' } else { '水質檢測器-原始碼.zip' }
$jobs = @(
    @{ Style = 'light'; Name = $lightName; SelfContained = 'false' },
    @{ Style = 'full'; Name = $fullName; SelfContained = 'true' }
)
$archives = foreach ($job in $jobs) {
    $container = Join-Path $stage $job.Style
    $publish = Join-Path $container '水質檢測器'
    Run-DotNet publish $projectFile -c Release -r win-x64 --self-contained $job.SelfContained '-p:RestoreLockedMode=true' '-p:NuGetLockFilePath=packages.win-x64.lock.json' '-p:NuGetAudit=true' '-p:NuGetAuditMode=all' '-p:TreatWarningsAsErrors=true' '-p:PublishSingleFile=true' '-p:PublishReadyToRun=true' "-p:Version=$Version" "-p:WATER_QUALITY_USAGE_URL=$usageOrigin" -o $publish | Out-Host
    Get-ChildItem -LiteralPath $publish -Recurse -File -Filter '*.pdb' |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    if ($job.Style -eq 'light') { New-Item -ItemType File -Path (Join-Path $publish 'edition-lite') | Out-Null }
    if ((Get-FileHash (Join-Path $publish 'water_replay.dll')).Hash -ne $nativeHash) { throw 'Replay DLL mismatch' }
    Copy-Notices $publish ($job.SelfContained -eq 'true')
    New-Archive $container $job.Name
}

$sourceRoot = Join-Path $stage 'source/水質檢測器'
New-Item -ItemType Directory -Path $sourceRoot -Force | Out-Null
foreach ($path in 'WaterQuality', 'ReplayCore', 'Regression', 'Usage', 'ThirdParty', 'docs', 'WaterQuality.sln', 'LICENSE.txt', 'README.md', 'Publish.ps1', '.github', '.gitignore') {
    $original = Join-Path $projectRoot $path
    if (Test-Path -LiteralPath $original -PathType Leaf) {
        Copy-Item -LiteralPath $original -Destination $sourceRoot
    }
    else {
        Get-ChildItem -LiteralPath $original -File -Recurse | ForEach-Object {
            $relative = [IO.Path]::GetRelativePath($projectRoot, $_.FullName)
            if ($relative -notmatch '(^|[\\/])(obj|bin|target|\.vs|Log|Screenshot|node_modules|\.wrangler)([\\/]|$)' -and
                $_.Name -notmatch '^(\.env|\.dev\.vars)(\.|$)' -and $_.Name -notin @('user.config','matches.db','placement.config')) {
                $destination = Join-Path $sourceRoot $relative
                New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
                Copy-Item -LiteralPath $_.FullName -Destination $destination
            }
        }
    }
}
$archives += New-Archive (Join-Path $stage 'source') $sourceName
$updateAssets = foreach ($archive in $archives) {
    $name = Split-Path -Leaf $archive
    $destination = Join-Path $OutputDirectory $name
    Copy-Item -LiteralPath $archive -Destination $destination
    $sha = Get-FileHash -LiteralPath $destination -Algorithm SHA256
    $sha | Out-Host
    if ($GitHubAssets -and $name -ne $sourceName) {
        @{
            name = $name
            size = (Get-Item -LiteralPath $destination).Length
            digest = 'sha256:' + $sha.Hash.ToLowerInvariant()
            browser_download_url = "https://github.com/Acce1erator-1215/water-quality/releases/download/v$Version/$name"
        }
    }
}
if ($GitHubAssets) {
    @{ tag_name = "v$Version"; assets = @($updateAssets) } | ConvertTo-Json -Depth 4 |
        Set-Content -LiteralPath (Join-Path $OutputDirectory 'water-quality-update.json') -Encoding utf8
}
Write-Host "Publish staging: $stage"
