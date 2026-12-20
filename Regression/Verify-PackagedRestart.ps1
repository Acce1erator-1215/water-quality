param(
    [Parameter(Mandatory = $true)]
    [string]$PreviousZip,
    [string]$DotNet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$previous = (Resolve-Path -LiteralPath $PreviousZip).Path
$root = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('water-packaged-restart-' + [guid]::NewGuid()))).FullName
$runtime = Join-Path $root 'candidate/水質檢測器'
$install = Join-Path $root 'old/水質檢測器'
$executable = '水質檢測器.exe'
$hook = Join-Path $root 'Acceptance.targets'
$source = Join-Path $PSScriptRoot 'PackagedAcceptanceEntry.cs'

$targets = @'
<Project>
  <PropertyGroup>
    <DefineConstants>$(DefineConstants);WATER_QUALITY_PACKAGED_ACCEPTANCE</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="FIXTURE_SOURCE" />
  </ItemGroup>
</Project>
'@
$targets.Replace('FIXTURE_SOURCE',[Security.SecurityElement]::Escape($source)) | Set-Content -LiteralPath $hook -Encoding utf8

$arguments = @('publish',(Join-Path $repo 'WaterQuality/WaterQuality.csproj'),'-c','Release','-r','win-x64','--self-contained','true',
    '-p:RestoreLockedMode=true','-p:NuGetLockFilePath=packages.win-x64.lock.json','-p:TreatWarningsAsErrors=true',
    '-p:PublishSingleFile=true','-p:PublishReadyToRun=false','-p:StartupObject=WaterQuality.PackagedAcceptanceEntry',
    "-p:CustomAfterMicrosoftCommonTargets=$hook",'-o',$runtime)
& $DotNet @arguments
if ($LASTEXITCODE -ne 0) { throw 'The isolated acceptance package did not build.' }

[IO.Compression.ZipFile]::ExtractToDirectory($previous, (Join-Path $root 'old'))
$old = Join-Path $install $executable
$installedVersion = [version](Get-Item -LiteralPath $old).VersionInfo.ProductVersion.Split('+')[0]
$marker = Join-Path $install 'keep-local.txt'
'local settings test marker' | Set-Content -LiteralPath $marker

$candidate = Join-Path $runtime $executable
$candidateVersion = [version](Get-Item -LiteralPath $candidate).VersionInfo.ProductVersion.Split('+')[0]
if ($candidateVersion -le $installedVersion) { throw 'The candidate must be newer than the installed fixture.' }
$candidateHash = (Get-FileHash -LiteralPath $candidate).Hash
$zip = [IO.Compression.ZipFile]::Open((Join-Path $root 'candidate.zip'), 'Create')
try {
    $base = Split-Path -Parent $runtime
    foreach ($file in Get-ChildItem -LiteralPath $runtime -File -Recurse) {
        if ($file.Extension -eq '.pdb') { continue }
        $entry = [IO.Path]::GetRelativePath($base, $file.FullName).Replace('\','/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry, 'SmallestSize') | Out-Null
    }
}
finally { $zip.Dispose() }

$previousRoot = $env:WATER_QUALITY_PACKAGED_TEST_ROOT
$env:WATER_QUALITY_PACKAGED_TEST_ROOT = $root
try {
    $parent = Start-Process -FilePath $candidate -ArgumentList '--prepare-packaged-update' -WindowStyle Hidden -PassThru
    if (!$parent.WaitForExit(120000) -or $parent.ExitCode -ne 0) { throw 'Preparation or installer dispatch failed.' }
    $receipt = Join-Path $root 'window-ready.json'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $receipt -PathType Leaf) -and $clock.Elapsed.TotalSeconds -lt 45) {
        Start-Sleep -Milliseconds 100
    }
    if (!(Test-Path -LiteralPath $receipt -PathType Leaf)) { throw "The restarted main window did not report ready. Fixture: $root" }
    $ready = Get-Content -LiteralPath $receipt -Raw | ConvertFrom-Json
    if ($ready.version -ne $candidateVersion.ToString() -or $ready.argument -ne '--update-installed' -or !$ready.window -or
        $ready.pid -eq $parent.Id -or $ready.path -ne $old -or
        (Get-FileHash -LiteralPath $old).Hash -ne $candidateHash -or
        (Get-Content -LiteralPath $marker) -ne 'local settings test marker') {
        throw 'Packaged restart did not open the installed executable or preserve local files.'
    }
    "Packaged installer replaced v$installedVersion and reopened the WPF main window from the installed v$($ready.version) executable."
    "Isolated fixture: $root"
}
finally { $env:WATER_QUALITY_PACKAGED_TEST_ROOT = $previousRoot }