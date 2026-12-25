# PZA's WASD Control (Meitou): build the code mod and stage its install folder. Author: PZA. Licence: GPLv3 or later.
#
#   .\build.ps1            build Release, stage out\PZAWASDControl\ (PZAWASDControl.dll, meitou.json, PZAWASDControl.mod)
#   .\build.ps1 -Check     also run tools\check on the staged folder (Meitou 0.20.1's manifest rules, the settings validation, the three patches
#                          applied to the real MeitouClient.dll and the input rule through the patched InputBindings.Resolve), on a copy of
#                          the .NET 11 runtime inside the Meitou release. It never starts the game.
#   .\build.ps1 -Fuzz      also run the property fuzzer (tools\check\Fuzz.cs) on the mod's pure rules: dial aim, squad pages, the prompt
#                          strip's fitting, the safe picks, clear jobs, time under a dial on Meitou's real clock. -FuzzRuns N (default
#                          200000 per target), -FuzzSeed S (default: random, printed; pass it back to repeat a failure), -FuzzSeconds T
#                          (run each target for T seconds instead), -FuzzOnly <target>. Failures shrink and land in tests\fuzz\corpus.
#   -MeitouDir <dir>       the unpacked Meitou release (default: MeitouDir in mod\local.props, git-ignored)
#   -JumpData <dir>        the jump data folder (PZAWASDControl.mod + the two pza_jumps_*.skeleton; default: mod\jumpdata here, JumpData in
#                          local.props, then the main checkout's mod\jumpdata). In a git checkout staging stops without it; -NoJump leaves it out.
#
# It installs nothing (see ..\README.md "Install"). out\ is git-ignored.
param(
    [switch]$Check,
    [switch]$Fuzz,
    [int]$FuzzRuns = 200000,
    [int]$FuzzSeed = -1,
    [double]$FuzzSeconds = 0,
    [string]$FuzzOnly = "",
    [string]$MeitouDir = "",
    [string]$NetMeitouDir = "",
    [string]$RunOn = "",
    [string]$JumpData = "",
    [switch]$NoJump
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$localProps = Join-Path $here "local.props"
if ($MeitouDir -eq "" -and (Test-Path $localProps)) { $MeitouDir = ([xml](Get-Content $localProps -Raw)).Project.PropertyGroup.MeitouDir }
if (-not $MeitouDir) { throw "Set -MeitouDir <unpacked Meitou release> or create mod\local.props (see the comment in the csproj)" }
$MeitouDir = [System.IO.Path]::GetFullPath($MeitouDir)
if (-not (Test-Path (Join-Path $MeitouDir "MeitouClient.dll"))) { throw "MeitouClient.dll not found in $MeitouDir" }

& dotnet build (Join-Path $here "PZAWASDControl.csproj") -c Release -nologo "-p:MeitouDir=$MeitouDir"
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$bin = Get-ChildItem (Join-Path $here "bin\Release") -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$stage = Join-Path $here "out\PZAWASDControl"
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $bin.FullName "PZAWASDControl.dll") $stage -Force
Copy-Item (Join-Path $here "meitou.json") $stage -Force

# Optional multiplayer net shim (Meitou 0.27.1-nightly.20261213.4+ / 0.28.0+, code-mod API 9): placed at the staged mod root (for parity)
# and NOT listed in meitou.json's assemblies; loaded on demand by NetLink only when ModContext.RegisterCommand exists.
if ($NetMeitouDir -eq "" -and (Test-Path $localProps)) { $NetMeitouDir = ([xml](Get-Content $localProps -Raw)).Project.PropertyGroup.NetMeitouDir }
# 2026-12-24: with nothing said, the build's own Meitou when it has that API (0.28.0+): 0.15.2 to 0.15.4 were installed without a new shim
if (-not $NetMeitouDir -and $MeitouDir -match "Meitou-(\d+\.\d+\.\d+)" -and [version]$Matches[1] -ge [version]"0.28.0") { $NetMeitouDir = $MeitouDir }
Remove-Item (Join-Path $stage "PZAWASDControl.Net.dll") -Force -ErrorAction SilentlyContinue   # never an older build's
if (-not $NetMeitouDir) { Write-Warning "no PZAWASDControl.Net.dll in this build (multiplayer): pass -NetMeitouDir <Meitou 0.28.0+>" }
$netProj = Join-Path $here "net\PZAWASDControl.Net.csproj"
if ($NetMeitouDir -and (Test-Path $netProj)) {
    $NetMeitouDir = [System.IO.Path]::GetFullPath($NetMeitouDir)
    if (-not (Test-Path (Join-Path $NetMeitouDir "MeitouClient.dll"))) { throw "MeitouClient.dll not found in NetMeitouDir=$NetMeitouDir" }
    $mainDll = Join-Path $stage "PZAWASDControl.dll"
    & dotnet build $netProj -c Release -nologo "-p:NetMeitouDir=$NetMeitouDir" "-p:MainDll=$mainDll"
    if ($LASTEXITCODE -ne 0) { throw "net shim build failed ($LASTEXITCODE)" }
    $netBin = Get-ChildItem (Join-Path $here "net\bin\Release") -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    Copy-Item (Join-Path $netBin.FullName "PZAWASDControl.Net.dll") $stage -Force
}
# the languages (0.10.2: the ledge texts so far), read by PZA's Meitou UI's loader from lang\meitou.<code>.txt
# 0.13.0: the native dials' pictures (tools\dial_art\make_native_dial_art.py)
New-Item -ItemType Directory -Force (Join-Path $stage "ui") | Out-Null
Copy-Item (Join-Path $here "ui\pza_dial_*.png") (Join-Path $stage "ui") -Force
New-Item -ItemType Directory -Force (Join-Path $stage "lang") | Out-Null
Copy-Item (Join-Path $here "lang\meitou.*.txt") (Join-Path $stage "lang") -Force

# The data mod Meitou lists the folder by (mods\<Name>\<Name>.mod): an FCS mod file with no records, author PZA (same layout as LEAFMeitou's).
function Write-FcsString([System.IO.BinaryWriter]$w, [string]$s) {
    $b = [System.Text.Encoding]::ASCII.GetBytes($s); $w.Write([int]$b.Length); $w.Write($b)
}
$fs = [System.IO.File]::Create((Join-Path $stage "PZAWASDControl.mod"))
$w = New-Object System.IO.BinaryWriter($fs)
try {
    $w.Write([int]16); $w.Write([int]1)
    Write-FcsString $w "PZA"
    Write-FcsString $w "PZA's WASD & Controller Support for Meitou (code mod pza.wasdcontrol): steer the selected character with W A S D; V toggles, X speed, G take control. Holds no records. Source: GPLv3."
    Write-FcsString $w ""; Write-FcsString $w ""
    $w.Write([int]0); $w.Write([int]0)
} finally { $w.Close() }

# The jump (0.11.0): mod\jumpdata (git-ignored: the two .skeleton files carry Kenshi's bone chunks) holds the jump records
# (PZA's kmod tool, `kmod jump`) and the Motion Lab's files; with them the staged data mod carries the jump.
# 2026-12-06 (the installed host-split build shipped a 217-byte empty .mod: its worktree had no jumpdata, so every jump was refused
# no_technique): the folder is looked for here, then in -JumpData / JumpData in local.props, then in the main checkout of this repo (git's
# common dir), so every worktree finds it; its .mod must name every clip and the flight pose, and staging without it stops unless -NoJump.
$jumpRecords = "pza_jump_up", "pza_jump_forward", "pza_jump_down", "pza_land_soft", "pza_land_hard", "pza_jump_walk", "pza_jump_run", "pza_fly_armsback"
if ($JumpData -eq "" -and (Test-Path $localProps)) { $JumpData = ([xml](Get-Content $localProps -Raw)).Project.PropertyGroup.JumpData }
$candidates = @((Join-Path $here "jumpdata"))
if ($JumpData) { $candidates += $JumpData }
# not a git checkout (a source zip, the mutation runner's copy): git's complaint must not stop the build (PowerShell 5.1 turns native stderr
# into an error under Stop)
$common = $null
try { $ErrorActionPreference = "Continue"; $common = & git -C $here rev-parse --path-format=absolute --git-common-dir 2>$null } catch { $common = $null } finally { $ErrorActionPreference = "Stop" }
if ($LASTEXITCODE -ne 0) { $common = $null }
if ($common) { $candidates += (Join-Path (Split-Path -Parent $common) "mod\jumpdata") }
$jump = $candidates | Where-Object { $_ -and (Test-Path (Join-Path $_ "PZAWASDControl.mod")) } | Select-Object -First 1
if ($jump -and -not $NoJump) {
    $jumpMod = Join-Path $jump "PZAWASDControl.mod"
    $text = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($jumpMod))
    $missing = @($jumpRecords | Where-Object { -not $text.Contains($_) })
    if ($missing.Count -gt 0) { throw "jumpdata: $jumpMod lacks $($missing -join ', ') (rebuild it with ``kmod jump``, or pass -JumpData <folder>)" }
    Copy-Item $jumpMod $stage -Force
    $skels = @("pza_jumps_male.skeleton", "pza_jumps_female.skeleton")
    # 2026-12-11: a .mod that names the flight clips (kmod jump's animation file 10) needs their two files beside it, or the game would
    # look for animation files that are not there
    if ($text.Contains("pza_fly_hover")) { $skels += "pza_fly_male.skeleton", "pza_fly_female.skeleton" }
    foreach ($s in $skels) {
        if (Test-Path (Join-Path $jump $s)) { Copy-Item (Join-Path $jump $s) $stage -Force } else { throw "jumpdata: $s missing in $jump" }
    }
    Write-Host "jumpdata: $jump ($((Get-Item $jumpMod).Length) bytes, $($jumpRecords.Count) records)"
}
elseif (-not $NoJump -and -not $common) {
    # a source zip (no git): builds as before, without the jump
    Write-Warning "jumpdata: no PZAWASDControl.mod found; the jump and the Arms back flight pose stay off"
}
elseif (-not $NoJump) {
    throw "jumpdata: no PZAWASDControl.mod in $($candidates -join ' or '); the staged build would have no jump. Pass -JumpData <folder>, or -NoJump to stage without it."
}
else { Write-Warning "jumpdata: left out (-NoJump): the jump and the Arms back flight pose stay off" }

# The glider's canopy (0.12.0): made from code at every build (tools\glider\make_glider_mesh.py, standard library only; *.mesh
# is git-ignored), drawn by GlideSystem with the game's own cloth texture.
& python -I (Join-Path $here "tools\glider\make_glider_mesh.py") (Join-Path $stage "pza_glider.mesh")
if ($LASTEXITCODE -ne 0) { throw "glider mesh failed ($LASTEXITCODE)" }

Write-Host "staged $stage :"
Get-ChildItem $stage | ForEach-Object { Write-Host ("  {0,-22} {1,8} bytes" -f $_.Name, $_.Length) }

if ($Check -or $Fuzz) {
    # -RunOn <dir>: run the check on ANOTHER Meitou's runtime and assemblies, the mod still built against -MeitouDir (2026-12-13: a build made
    # against the 0.27.1 nightlies named ClientSession and crashed every older Meitou on the first key; ship a build of the oldest supported API
    # and prove it on the newest this way)
    $checkOn = if ($RunOn) { [System.IO.Path]::GetFullPath($RunOn) } else { $MeitouDir }
    $rt = Join-Path $here ("out\checkrt-" + (Split-Path $checkOn -Leaf))
    New-Item -ItemType Directory -Force $rt | Out-Null
    # The runtime and Meitou assemblies the checker needs, copied from the release (nothing in the release is changed).
    $patterns = "System*.dll", "Microsoft.*.dll", "mscorlib.dll", "netstandard.dll", "WindowsBase.dll", "coreclr.dll", "clrjit.dll",
                "clrgc.dll", "hostfxr.dll", "hostpolicy.dll", "Meitou*.dll", "0Harmony.dll", "Bepu*.dll", "DotRecast*.dll", "Silk.NET*.dll", "CoreMathSharp*.dll", "MeitouClient.deps.json"
    foreach ($p in $patterns) { Copy-Item (Join-Path $checkOn $p) $rt -Force -ErrorAction SilentlyContinue }
    $stagedDll = Join-Path $stage "PZAWASDControl.dll"
    & dotnet build (Join-Path $here "tools\check\check.csproj") -c Release -nologo "-p:MeitouDir=$checkOn" "-p:DcModDll=$stagedDll" -o (Join-Path $here "out\checkbin")
    if ($LASTEXITCODE -ne 0) { throw "check tool build failed ($LASTEXITCODE)" }
    Copy-Item (Join-Path $here "out\checkbin\check.dll") $rt -Force
    Copy-Item $stagedDll $rt -Force
    $stagedNet = Join-Path $stage "PZAWASDControl.Net.dll"
    if (Test-Path $stagedNet) { Copy-Item $stagedNet $rt -Force }
    $cfg = '{ "runtimeOptions": { "tfm": "net11.0", "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "11.0.0" } ] } }'
    Set-Content -Path (Join-Path $rt "check.runtimeconfig.json") -Value $cfg -Encoding ascii
    Push-Location $rt
    try
    {
        if ($Check)
        {
            & dotnet exec --runtimeconfig check.runtimeconfig.json check.dll $stage "C:\Program Files (x86)\Steam\steamapps\common\Kenshi"
            if ($LASTEXITCODE -ne 0) { throw "check FAILED ($LASTEXITCODE)" }
        }
        if ($Fuzz)
        {
            $slowmo = [System.IO.Path]::GetFullPath((Join-Path $here "..\..\PZAMeitouSlowMo\mod\out\PZASlowMo\PZASlowMo.Meitou.dll"))
            $env:PZA_FUZZ_SLOWMO = if (Test-Path $slowmo) { $slowmo } else { "" }
            if ($FuzzSeed -lt 0) { $FuzzSeed = Get-Random -Maximum 2147483647 }
            $corpus = [System.IO.Path]::GetFullPath((Join-Path $here "..\tests\fuzz\corpus"))
            $fuzzArgs = @("fuzz", $FuzzRuns, $FuzzSeed, $FuzzSeconds.ToString([Globalization.CultureInfo]::InvariantCulture), $corpus)
            if ($FuzzOnly) { $fuzzArgs += $FuzzOnly }
            & dotnet exec --runtimeconfig check.runtimeconfig.json check.dll @fuzzArgs
            if ($LASTEXITCODE -ne 0) { throw "fuzz FAILED ($LASTEXITCODE), seed $FuzzSeed" }
        }
    }
    finally { Pop-Location }
}
