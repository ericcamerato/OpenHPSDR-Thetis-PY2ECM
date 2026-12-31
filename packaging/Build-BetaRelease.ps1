# Added by PY2ECM on 2026-12-31 for the 2.10.4.3 Beta 1 release.
param(
    [Parameter(Mandatory = $true)][string]$BasePortableZip,
    [Parameter(Mandatory = $true)][string]$MsBuildExe,
    [Parameter(Mandatory = $true)][string]$WixBin,
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$baseZip = (Resolve-Path -LiteralPath $BasePortableZip).Path
$msbuild = (Resolve-Path -LiteralPath $MsBuildExe).Path
$wix = (Resolve-Path -LiteralPath $WixBin).Path
$expectedBaseHash = '50ED8EED0AB37B498FC5394AB3052B6598BA157D74428171B75738F458CD4ACF'
if ((Get-FileHash -LiteralPath $baseZip -Algorithm SHA256).Hash -ne $expectedBaseHash) {
    throw 'The base portable ZIP does not match the published v2.10.4.2 asset.'
}
if (Test-Path -LiteralPath $OutputDirectory) {
    throw 'Choose a new output directory. Existing artifacts will not be overwritten.'
}
foreach ($tool in @('heat.exe', 'candle.exe', 'light.exe')) {
    if (!(Test-Path -LiteralPath (Join-Path $wix $tool))) { throw "Missing WiX tool: $tool" }
}
$dirty = & git -C $repo status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Commit the release source before building binary artifacts.' }
$commit = (& git -C $repo rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Could not read the release source commit.' }

$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $output | Out-Null
$extracted = Join-Path $output 'base-extracted'
Expand-Archive -LiteralPath $baseZip -DestinationPath $extracted
$basePayload = Join-Path $extracted 'payload'
if (!(Test-Path -LiteralPath $basePayload)) { throw 'The base ZIP has no payload directory.' }
$payload = Join-Path $output 'payload'
Copy-Item -LiteralPath $basePayload -Destination $payload -Recurse

$project = Join-Path $repo 'Project Files\Source\Console\Thetis.csproj'
& $msbuild $project /p:Configuration=Release /p:Platform=x64 /m /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw 'Thetis x64 Release compilation failed.' }
$exe = Join-Path $repo 'Project Files\bin\x64\Release\Thetis.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Compiled Thetis.exe was not found.' }
Copy-Item -LiteralPath $exe -Destination (Join-Path $payload 'Thetis.exe') -Force
Copy-Item -LiteralPath (Join-Path $repo 'CREDITS.md') -Destination (Join-Path $payload 'CREDITS.md') -Force
Copy-Item -LiteralPath (Join-Path $repo 'THIRD-PARTY-NOTICES.txt') -Destination (Join-Path $payload 'THIRD-PARTY-NOTICES.txt') -Force
Copy-Item -LiteralPath (Join-Path $repo 'third_party\vst3sdk\LICENSE.txt') -Destination (Join-Path $payload 'VST3-SDK-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $repo 'Project Files\Source\Console\THIRD-PARTY-NEURAL-CW.txt') -Destination (Join-Path $payload 'THIRD-PARTY-NEURAL-CW.txt') -Force
@(
    'Thetis PY2ECM v2.10.4.3 Beta 1 revision 1',
    "Corresponding source commit: $commit",
    'Source repository: https://github.com/ericcamerato/OpenHPSDR-Thetis-PY2ECM',
    'Native dependencies are unchanged from the verified v2.10.4.2 portable asset.',
    "Base portable SHA-256: $expectedBaseHash"
) | Set-Content -LiteralPath (Join-Path $payload 'SOURCE-INFO.txt') -Encoding UTF8

$userData = Join-Path $payload 'user-data'
if (!(Test-Path -LiteralPath $userData)) { New-Item -ItemType Directory -Path $userData | Out-Null }
if ((Get-ChildItem -LiteralPath $userData -Recurse -Force | Measure-Object).Count -ne 0) {
    throw 'Refusing to package a nonempty user-data directory.'
}
$privatePaths = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object {
    $_.Name -match '(?i)lextel|rsp_bridge|rtl_bridge|private|\.db$'
})
if ($privatePaths.Count -ne 0) { throw 'Refusing to package private hardware or database files.' }

$portable = Join-Path $output 'Thetis-PY2ECM-v2.10.4.3-beta1-r1-x64-portable.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $portable,
    [IO.Compression.CompressionLevel]::Optimal, $false)

$wixWork = Join-Path $output 'wix'
New-Item -ItemType Directory -Path $wixWork | Out-Null
$harvest = Join-Path $wixWork 'AppFiles.wxs'
$installer = Join-Path $repo 'packaging\FinalInstaller.wxs'
$transform = Join-Path $repo 'packaging\HarvestX64.xslt'
$msi = Join-Path $output 'Thetis-PY2ECM-v2.10.4.3-beta1-r1-x64.msi'
Push-Location $repo
try {
    & (Join-Path $wix 'heat.exe') dir $payload -cg AppFiles -dr INSTALLFOLDER -gg -sfrag -srd -sreg -t $transform -var var.PayloadRoot -out $harvest
    if ($LASTEXITCODE -ne 0) { throw 'WiX harvesting failed.' }
    & (Join-Path $wix 'candle.exe') -arch x64 "-dPayloadRoot=$payload" -ext WixNetFxExtension -ext WixUIExtension -out ($wixWork + '\') $installer $harvest
    if ($LASTEXITCODE -ne 0) { throw 'WiX compilation failed.' }
    & (Join-Path $wix 'light.exe') -ext WixNetFxExtension -ext WixUIExtension -out $msi (Join-Path $wixWork 'FinalInstaller.wixobj') (Join-Path $wixWork 'AppFiles.wixobj')
    if ($LASTEXITCODE -ne 0) { throw 'WiX linking failed.' }
} finally { Pop-Location }

$checksums = @($msi, $portable) | ForEach-Object {
    (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_)
}
$checksums | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding ASCII
Write-Host "Release candidate ready: $output"
