# Translates the game's code from the player's own copy (game\eu\SLES_550.90) to C++ in generated\.
. "$PSScriptRoot\common.ps1"
$elf = "$game\SLES_550.90"
if (-not (Test-Path $elf)) { throw "$elf is missing, run setup.ps1 with your disc first." }
$known = 'A37D6664F7CB7DBFFB9CD58EA7C290E86AC344CE3041824FD52E3586258A3AC6'
if ((Get-FileHash $elf -Algorithm SHA256).Hash -ne $known) { throw 'This is not the European version (SLES-55090) the port is made for.' }

# Nothing to do when the same translator already worked with the same settings.
$recompiler = "$root\build\tools\ps2xRecomp\Release\ps2_recomp.exe"
$made = "$root\generated\made-by.txt"
$inputs = ("$root\config\SLES_550.90.toml", "$root\config\SLES_550.90.functions.csv", "$root\tools\vu1gen\vu1gen.cs", $recompiler, "$PSCommandPath" | ForEach-Object { (Get-FileHash $_ -Algorithm SHA256).Hash }) -join "`n"
if ((Test-Path $made) -and [IO.File]::ReadAllText($made) -eq $inputs) { return }

# Nothing of an older translation may stay.
Remove-Item "$root\generated\eu\*", "$root\generated\eu-vu1\*" -Force -ErrorAction SilentlyContinue

# The main processor. The settings are stored with paths relative to this folder; ps2_recomp wants full ones.
New-Item -ItemType Directory -Force "$root\generated\eu", "$root\generated\eu-vu1", "$root\build" | Out-Null
$settings = [IO.File]::ReadAllText("$root\config\SLES_550.90.toml").Replace('@ROOT@/game/eu/SLES_550.90', $elf.Replace('\', '/')).Replace('@ROOT@', $root.Replace('\', '/'))
[IO.File]::WriteAllText("$root\build\recomp.toml", $settings, (New-Object Text.UTF8Encoding($false)))
Invoke-Checked 'Translation of the game' { & $recompiler "$root\build\recomp.toml" > "$root\build\recomp.log" }

# The geometry processor (VU1): one program of 1916 instruction pairs, stored in the game in 8 pieces of up to 2048 bytes,
# each after an 8-byte header.
$bytes = [IO.File]::ReadAllBytes($elf)
$size = 1916 * 8
$program = New-Object byte[] $size
for ($i = 0; $i * 2048 -lt $size; $i++) {
    [Array]::Copy($bytes, 0x244578 + $i * 2056, $program, $i * 2048, [Math]::Min(2048, $size - $i * 2048))
}
[IO.File]::WriteAllBytes("$root\build\vu1.bin", $program)
Add-Type -TypeDefinition ([IO.File]::ReadAllText("$root\tools\vu1gen\vu1gen.cs")) -ReferencedAssemblies System.Core
([Vu1Gen]::Generate("$root\build\vu1.bin", 1916, "$root\generated\eu-vu1", [int[]]@(128), [int[]](0..117 | ForEach-Object { $_ * 8 }), 12) -split "`n")[0]
[IO.File]::WriteAllText($made, $inputs)
