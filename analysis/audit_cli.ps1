# Audit: shows that the occt-cli build contains no code that patches, attaches to or modifies
# another process. Layers:
#   1. source markers + the complete list of native imports and package references
#   2. a non-compressed publish (the shipped exe is a compressed single file, so the plain dll
#      is what can be scanned) and the dependency manifest
#   3. binary strings of that dll - and, with -ControlProject, of another build of the same
#      runner that must light up (proves the scan can find such code)
#   4. the published single-file bundle's embedded file names
#   5. the release folder against its allowlist
# Read-only apart from the temporary publishes under %TEMP%\occt-cli-audit.
#   .\audit_cli.ps1                       (in the public repository)
#   .\audit_cli.ps1 -ControlProject <csproj> [-ExtraMarkers w1,w2,...]
param([string]$ControlProject = '', [string[]]$ExtraMarkers = @())
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot                                   # <repo>\analysis -> <repo>
$pub = Join-Path $PSScriptRoot 'occt-cli\occt-cli.csproj'
$tmp = Join-Path ([IO.Path]::GetTempPath()) 'occt-cli-audit'
$rel = Join-Path $root 'dist\release\occt-cli'
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $tmp | Out-Null
$hasControl = $ControlProject -ne ''

# Strings that exist in code which patches or opens other processes, plus two names that
# must only ever appear in the refusal message (EulaVersion) or never (CheckForUpdates).
$markers = @('ClrMD', 'Microsoft.Diagnostics.Runtime', 'WriteProcessMemory', 'VirtualAllocEx', 'VirtualProtectEx',
    'FlushInstructionCache', 'OpenProcess', 'PATCHED', 'precode=', 'stub page', 'EulaVersion', 'CheckForUpdates') + $ExtraMarkers

Write-Output '=== 1. SOURCE  (analysis\occt-cli\*.cs + csproj) ==='
$src = Get-ChildItem (Join-Path $PSScriptRoot 'occt-cli') -File | Where-Object { $_.Extension -in '.cs', '.csproj' }
Write-Output ("compiled files: " + (($src | ForEach-Object Name) -join ', '))
$hits = @{}
foreach ($f in $src) {
    $text = [IO.File]::ReadAllText($f.FullName)
    foreach ($m in $markers) { $c = ([regex]::Matches($text, [regex]::Escape($m))).Count; if ($c -gt 0) { $hits["$($f.Name): $m"] = $c } }
}
if ($hits.Count -eq 0) { Write-Output 'marker hits: 0' } else { $hits.GetEnumerator() | ForEach-Object { Write-Output "marker hit (expected only for the EulaVersion refusal text): $($_.Key) x$($_.Value)" } }
Write-Output 'P/Invoke imports declared in the public source (complete list):'
Select-String -Path (Join-Path $PSScriptRoot 'occt-cli\*.cs') -Pattern 'static extern' | ForEach-Object { "   " + ($_.Line.Trim() -replace '\s+', ' ') }
Write-Output 'NuGet PackageReference / FrameworkReference in occt-cli.csproj (complete list):'
Select-String -Path $pub -Pattern 'PackageReference|FrameworkReference' | ForEach-Object { "   " + $_.Line.Trim() }
$asm = Get-Content (Join-Path $PSScriptRoot 'occt-cli\obj\project.assets.json') -Raw -ErrorAction SilentlyContinue | ConvertFrom-Json -ErrorAction SilentlyContinue
if ($asm) { Write-Output ("resolved packages (project.assets.json libraries): " + (($asm.libraries.PSObject.Properties.Name) -join ', ')) } else { Write-Output 'project.assets.json not found (run a build first)' }

Write-Output ''
Write-Output '=== 2. NON-COMPRESSED PUBLISH (for scanning) ==='
Push-Location (Split-Path $pub)
& dotnet publish $pub -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o (Join-Path $tmp 'cli') 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'occt-cli publish failed' }
if ($hasControl) {
    & dotnet publish $ControlProject -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=none -o (Join-Path $tmp 'control') 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'control publish failed' }
}
Pop-Location
$cliDll = Get-ChildItem (Join-Path $tmp 'cli') -Filter 'occt-cli.dll' | Select-Object -First 1
$cliFiles = Get-ChildItem (Join-Path $tmp 'cli') -Recurse -File
Write-Output ("packages in occt-cli.deps.json beyond the .NET runtime itself: " + (@( ((Get-Content (Join-Path $tmp 'cli\occt-cli.deps.json') -Raw | ConvertFrom-Json).targets.PSObject.Properties | Select-Object -First 1).Value.PSObject.Properties | Where-Object { $_.Name -notlike 'System.*' -and $_.Name -notlike 'Microsoft.NETCore*' -and $_.Name -notlike 'Microsoft.Win32*' -and $_.Name -notlike 'Microsoft.Extensions*' -and $_.Name -notlike 'netstandard' -and $_.Name -notlike 'runtimepack*' -and $_.Name -notlike 'Microsoft.WindowsDesktop*' } | ForEach-Object Name ) -join ', '))
Write-Output ("ClrMD / Microsoft.Diagnostics.Runtime files next to occt-cli.dll: " + [bool]($cliFiles | Where-Object Name -match 'Diagnostics\.Runtime|clrmd'))

Write-Output ''
Write-Output '=== 3. BINARY  (managed metadata + user strings of the uncompressed dll) ==='
function Scan($path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $u8 = [Text.Encoding]::UTF8.GetString($bytes)
    $u16 = [Text.Encoding]::Unicode.GetString($bytes)
    $r = @{}
    foreach ($m in $markers) {
        $c = ([regex]::Matches($u8, [regex]::Escape($m))).Count + ([regex]::Matches($u16, [regex]::Escape($m))).Count
        if ($c -gt 0) { $r[$m] = $c }
    }
    return $r
}
$rc = Scan $cliDll.FullName
Write-Output ("occt-cli.dll ($([math]::Round($cliDll.Length/1KB)) KB): " + $(if ($rc.Count -eq 0) { '0 marker hits' } else { ($rc.GetEnumerator() | ForEach-Object { "$($_.Key) x$($_.Value)" }) -join '; ' }))
if ($hasControl) {
    $ctlDeps = Get-ChildItem (Join-Path $tmp 'control') -Filter '*.deps.json' | Where-Object { $_.Name -notlike 'Microsoft.*' -and $_.Name -notlike 'System.*' } | Select-Object -First 1
    $ctlDll = if ($ctlDeps) { Join-Path $tmp ('control\' + ($ctlDeps.Name -replace '\.deps\.json$', '') + '.dll') } else { (Get-ChildItem (Join-Path $tmp 'control') -Filter '*.dll' | Where-Object { $_.Name -notlike 'System.*' -and $_.Name -notlike 'Microsoft.*' } | Sort-Object Length | Select-Object -Last 1).FullName }
    $ru = Scan $ctlDll
    Write-Output ("control $([IO.Path]::GetFileName($ctlDll)) ($([math]::Round((Get-Item $ctlDll).Length/1KB)) KB, must light up): " + (($ru.GetEnumerator() | ForEach-Object { "$($_.Key) x$($_.Value)" }) -join '; '))
    Write-Output ("ClrMD / Microsoft.Diagnostics.Runtime files next to the control dll: " + [bool](Get-ChildItem (Join-Path $tmp 'control') -Recurse -File | Where-Object Name -match 'Diagnostics\.Runtime|clrmd'))
}

Write-Output ''
Write-Output '=== 4. PUBLISHED SINGLE-FILE BUNDLE  (file names embedded in the exe) ==='
if (Test-Path (Join-Path $rel 'occt-cli.exe')) {
    $pubTxt = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes((Join-Path $rel 'occt-cli.exe')))
    Write-Output ("bundle entries named Microsoft.Diagnostics* / clrmd* in dist\release\occt-cli\occt-cli.exe: " + ([regex]::Matches($pubTxt, '(Microsoft\.Diagnostics|clrmd)[A-Za-z0-9\.]*')).Count)
} else { Write-Output 'dist\release\occt-cli\occt-cli.exe not published yet (run publish.ps1 -Only cli)' }

Write-Output ''
Write-Output '=== 5. RELEASE FOLDERS AGAINST THE ALLOWLIST ==='
if (-not (Test-Path (Join-Path $root 'dist\release'))) { Write-Output 'dist\release not published yet'; return }
$allowed = @('occt-cli.exe', 'DirectWriteForwarder.dll', 'ijwhost.dll', 'vcruntime140_cor3.dll', 'PresentationNative_cor3.dll', 'wpfgfx_cor3.dll', 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll', 'README.txt', 'LICENSE.txt', 'NOTICES.txt')
foreach ($folder in 'occt-cli', 'occt-cli-slim') {
    $dir = Join-Path $root "dist\release\$folder"
    if (-not (Test-Path $dir)) { continue }
    $files = Get-ChildItem $dir -Recurse -File
    $bad = @($files | Where-Object { $_.DirectoryName -eq $dir -and $_.Name -notin $allowed }) + @($files | Where-Object { $_.DirectoryName -ne $dir -and $_.DirectoryName -ne (Join-Path $dir 'licenses') })
    Write-Output ("$folder : " + (($files | ForEach-Object { $_.FullName.Replace($dir + '\', '') }) -join ', '))
    Write-Output ("   outside the allowlist: " + $(if ($bad) { ($bad | ForEach-Object FullName) -join ', ' } else { 'none' }))
    Write-Output ("   OCCT.exe / *.okl / cli-profile / *.config.json inside: " + [bool]($files | Where-Object { $_.Name -match '^OCCT\.exe$|\.okl$|config\.json$' -or $_.FullName -match 'cli-profile' }))
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($zip in Get-ChildItem (Join-Path $root 'dist\release') -Filter 'occt-cli-*.zip') {
    $z = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
    Write-Output ("zip $($zip.Name) ($([math]::Round($zip.Length/1KB)) KB): " + (($z.Entries | ForEach-Object { $_.FullName }) -join ', '))
    Write-Output ("   sha256: " + (Get-FileHash $zip.FullName -Algorithm SHA256).Hash)
    $z.Dispose()
}
