# From a fresh clone to a playable game:
#   powershell -ExecutionPolicy Bypass -File setup.ps1 -Disc "D:\my disc.iso"
# -Disc: an ISO image or a folder with the files of your own European disc (SLES-55090). The disc is only read.
# -Portable: downloads the compiler and its tools to toolchain\ instead of using Visual Studio, CMake and Git from this PC.
# -Upscalers: downloads the libraries for DLSS and FSR too.
# -Game, -Out: folder with the already unpacked files of the game, folder for the finished game (the launcher uses these).
# Finished steps are skipped when the script runs again; the disc is needed the first time only.
param([string]$Disc, [switch]$Portable, [switch]$Upscalers, [string]$Game, [string]$Out)
$ErrorActionPreference = 'Stop'
if ($Game) { $env:UC2_GAME = $Game }
'@step tools'
if ($Portable) { & "$PSScriptRoot\get-tools.ps1" -Upscalers:$Upscalers }
. "$PSScriptRoot\common.ps1"
$recomp = "$root\tools\PS2Recomp"
$commit = '5f8756a3235ad42240f96558f4bbf2a44e8b9997'
$patch = "$root\patches\ps2recomp-runtime-fixes.patch"

'@step source'
# Another patch than last time (an update of the port): back to the original and patch again.
$stamp = "$root\build\patch.sha256"
$hash = (Get-FileHash $patch -Algorithm SHA256).Hash
New-Item -ItemType Directory -Force "$root\build" | Out-Null
if (-not (Test-Path "$recomp\.git")) {
    if (Test-Path "$recomp.part") { Remove-Item "$recomp.part" -Recurse -Force }
    Invoke-Checked 'Download of PS2Recomp' { & $git -c core.autocrlf=false clone --quiet --no-checkout https://github.com/ran-j/PS2Recomp.git "$recomp.part" }
    Move-Item "$recomp.part" $recomp # complete only now
    Invoke-Checked 'Setting of line ends' { & $git -C $recomp config core.autocrlf false }
}
$patched = (Test-Path $stamp) -and (Get-Content $stamp) -eq $hash
if (-not $patched -and (((Test-Path $stamp) -and ($Portable -or (Get-Content $stamp) -eq 'unfinished')) -or -not (Test-Path "$recomp\CMakeLists.txt"))) {
    [IO.File]::WriteAllText($stamp, 'unfinished') # when interrupted, the next run starts this step again
    Invoke-Checked 'Checkout of PS2Recomp' { & $git -C $recomp checkout --quiet --force --detach $commit }
    Invoke-Checked 'Cleaning of PS2Recomp' { & $git -C $recomp clean --quiet -d --force }
    Invoke-Checked 'Patch of PS2Recomp' { & $git -C $recomp apply --whitespace=nowarn $patch }
    [IO.File]::WriteAllText($stamp, $hash)
}

if (-not (Test-Path "$game\SLES_550.90")) {
    '@step copy'
    if (-not $Disc) { throw 'Give your disc: setup.ps1 -Disc "D:\my disc.iso"' }
    $source = (Resolve-Path -LiteralPath $Disc).ProviderPath.TrimEnd('\')
    New-Item -ItemType Directory -Force (Split-Path $game) | Out-Null
    $unpack = "$root\build\unpack.exe"
    & "$root\build-launcher.ps1" -Only $unpack
    $run = Start-Process $unpack -ArgumentList '--prepare', "`"$source`"", "`"$game`"" -Wait -PassThru
    if ($run.ExitCode) { throw "The disc could not be read: $(Get-Content "$game.log" -Encoding UTF8)" }
}

'@step translate'
& "$root\build-tools.ps1"
& "$root\generate.ps1"

'@step build'
& "$root\build-game.ps1"

'@step finish'
if ($Out) {
    & "$root\build-launcher.ps1" -Out $Out -NoLauncher
    # An update builds everything again; the tools stay.
    Remove-Item "$root\build\game", "$root\build\tools", "$root\generated" -Recurse -Force -ErrorAction SilentlyContinue
}
else { & "$root\build-launcher.ps1" }
