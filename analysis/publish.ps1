# Publishes occt-cli from analysis\occt-cli into dist\.
#   .\publish.ps1 [-OcctDir <folder with your OCCT.exe>]
#     dist\occt-cli                 local working copy (OCCT.exe copied in when -OcctDir is given)
#     dist\release\occt-cli          the public release, self-contained (allowlist only)
#     dist\release\occt-cli-slim     the public release, framework-dependent (needs the .NET Desktop Runtime)
#     dist\release\occt-cli-<version>[-slim].zip
param([string]$OcctDir = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot                      # <project>\analysis -> <project>
$cliSrc = Join-Path $root 'analysis\occt-cli'
$dist = Join-Path $root 'dist'
$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:DebugType=none')

function Publish($name, $project, $out, $extra) {
    Write-Host "== publishing $name -> $out"
    Push-Location (Split-Path $project)
    try {
        & dotnet publish $project @common @extra -o $out 2>&1 | Select-String -Pattern ' error ' | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $name (exit $LASTEXITCODE)" }
    } finally { Pop-Location }
}

$out = Join-Path $dist 'occt-cli'
Publish 'occt-cli' (Join-Path $cliSrc 'occt-cli.csproj') $out @()
if ($OcctDir -ne '') {
    # local use only: the OCCT launcher and the user's own licence next to the tool
    $exe = Join-Path $OcctDir 'OCCT.exe'; $lic = Join-Path $OcctDir 'license.okl'
    if ((Resolve-Path $OcctDir).Path -ne (Resolve-Path $out).Path) {
        if (-not (Test-Path $exe)) { throw "OCCT.exe not found in $OcctDir" }
        if (Test-Path $lic) { Copy-Item $lic (Join-Path $out 'license.okl') -Force }   # a paid edition's licence file, when present
        Copy-Item $exe (Join-Path $out 'OCCT.exe') -Force
    }
}
Copy-Item (Join-Path $cliSrc 'README.txt') (Join-Path $out 'README.txt') -Force

# ---- public release, self-contained: allowlist only -------------------------------------------
$rel = Join-Path $dist 'release\occt-cli'
if (Test-Path $rel) { Remove-Item $rel -Recurse -Force }
New-Item -ItemType Directory -Path $rel | Out-Null
foreach ($f in 'occt-cli.exe', 'DirectWriteForwarder.dll', 'ijwhost.dll', 'vcruntime140_cor3.dll', 'PresentationNative_cor3.dll', 'wpfgfx_cor3.dll', 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll') { Copy-Item (Join-Path $out $f) (Join-Path $rel $f) }
Copy-Item (Join-Path $cliSrc 'README.txt') (Join-Path $rel 'README.txt')
Copy-Item (Join-Path $cliSrc 'LICENSE.txt') (Join-Path $rel 'LICENSE.txt')
Copy-Item (Join-Path $cliSrc 'NOTICES.txt') (Join-Path $rel 'NOTICES.txt')

# the licence texts of everything bundled into the self-contained executable, from the
# NuGet cache (runtime packs and packages the build actually resolved)
$assets = Get-Content (Join-Path $cliSrc 'obj\project.assets.json') -Raw
$licDir = Join-Path $rel 'licenses'
New-Item -ItemType Directory -Path $licDir | Out-Null
function Add-Licences($packId, $prefix) {
    $m = [regex]::Match($assets, [regex]::Escape($packId) + '/([0-9]+\.[0-9]+\.[0-9]+)')
    $packRoot = Join-Path $env:USERPROFILE ".nuget\packages\$($packId.ToLower())"
    $ver = if ($m.Success) { $m.Groups[1].Value } else { (Get-ChildItem $packRoot -Directory | Sort-Object Name | Select-Object -Last 1).Name }
    $pack = Join-Path $packRoot $ver
    foreach ($f in 'LICENSE.TXT', 'LICENSE', 'THIRD-PARTY-NOTICES.TXT') {
        $src = Get-ChildItem $pack -Recurse -File -Filter $f -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($src) { $name = if ($f -eq 'LICENSE') { 'LICENSE.txt' } else { $f }; Copy-Item $src.FullName (Join-Path $licDir "$prefix-$name") }
    }
    Write-Host "   licences: $packId $ver"
}
Add-Licences 'Microsoft.NETCore.App.Runtime.win-x64' 'dotnet-runtime'
Add-Licences 'Microsoft.WindowsDesktop.App.Runtime.win-x64' 'dotnet-desktop-runtime'
Add-Licences 'System.Drawing.Common' 'system.drawing.common'
$version = (Get-Item (Join-Path $out 'occt-cli.exe')).VersionInfo.ProductVersion
$zip = Join-Path $dist "release\occt-cli-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $rel '*') -DestinationPath $zip
Write-Host "== release staged: $rel"
Get-ChildItem $rel | ForEach-Object { Write-Host ("   {0,-28} {1,10}" -f $_.Name, $_.Length) }
Write-Host "== zip: $zip"

# ---- public release, framework-dependent: needs the .NET Desktop Runtime 11 ----------------
$slim = Join-Path $dist 'release\occt-cli-slim'
if (Test-Path $slim) { Remove-Item $slim -Recurse -Force }
Push-Location $cliSrc
try {
    & dotnet publish (Join-Path $cliSrc 'occt-cli.csproj') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o $slim 2>&1 | Select-String -Pattern ' error ' | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for occt-cli slim (exit $LASTEXITCODE)" }
} finally { Pop-Location }
Copy-Item (Join-Path $cliSrc 'README.txt') (Join-Path $slim 'README.txt')
Copy-Item (Join-Path $cliSrc 'LICENSE.txt') (Join-Path $slim 'LICENSE.txt')
Copy-Item (Join-Path $cliSrc 'NOTICES.txt') (Join-Path $slim 'NOTICES.txt')
Copy-Item $licDir (Join-Path $slim 'licenses') -Recurse
$zipSlim = Join-Path $dist "release\occt-cli-$version-slim.zip"
if (Test-Path $zipSlim) { Remove-Item $zipSlim -Force }
Compress-Archive -Path (Join-Path $slim '*') -DestinationPath $zipSlim
Write-Host "== slim staged: $slim"
Get-ChildItem $slim -File | ForEach-Object { Write-Host ("   {0,-28} {1,10}" -f $_.Name, $_.Length) }
Write-Host "== zip: $zipSlim"
