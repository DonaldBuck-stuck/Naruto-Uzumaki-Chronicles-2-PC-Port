# Joins the generated code into batches and builds the whole game (ps2EntryRunner.exe).
. "$PSScriptRoot\common.ps1"
$gen = "$root\generated\eu"
$unity = "$root\generated\eu-unity"
$out = "$root\build\game"
New-Item -ItemType Directory -Force $unity | Out-Null

# A batch ends after 64 files or 512 kB. Unchanged batches are not rewritten, so the next build does not compile them again.
$script:index = 0
$batch = New-Object 'System.Collections.Generic.List[string]'
$bytes = 0
function Save-Batch {
    if (-not $batch.Count) { return }
    $path = Join-Path $unity ('unit_{0:d4}.cpp' -f $script:index)
    $text = ($batch -join "`n") + "`n"
    if (-not (Test-Path $path) -or [IO.File]::ReadAllText($path) -ne $text) { [IO.File]::WriteAllText($path, $text) }
    $script:index++
    $batch.Clear()
}
foreach ($f in Get-ChildItem $gen -Filter *.cpp | Sort-Object Name) {
    if ($f.Name -eq 'register_functions.cpp') { continue }
    if ($batch.Count -ge 64 -or ($batch.Count -and $bytes + $f.Length -gt 512KB)) { Save-Batch; $bytes = 0 }
    $batch.Add('#include "' + $f.Name + '"')
    $bytes += $f.Length
}
Save-Batch
Get-ChildItem $unity -Filter 'unit_*.cpp' | Where-Object { [int]$_.BaseName.Substring(5) -ge $script:index } | Remove-Item
"Batches: $script:index"

# FSR and DLSS are optional, see docs\BUILDING.md.
$options = @()
if (Test-Path "$root\sdk\fidelityfx\ffx-api\include\ffx_api\ffx_upscale.h") { $options += "-DPS2X_FSR_INCLUDE=$root\sdk\fidelityfx\ffx-api\include".Replace('\', '/') }
if (Test-Path "$root\sdk\streamline\include\sl_dlss.h") { $options += "-DPS2X_DLSS_INCLUDE=$root\sdk\streamline\include".Replace('\', '/') }
Invoke-Checked 'CMake configure' { & $cmake -S $root -B $out @generator @options }
Invoke-Checked 'Build of the game' { & $cmake --build $out --config Release --target ps2EntryRunner }
