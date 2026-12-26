# Builds ps2_recomp, the program that translates the game's code.
. "$PSScriptRoot\common.ps1"
$out = "$root\build\tools"
Invoke-Checked 'CMake configure' { & $cmake -S "$root\tools\PS2Recomp" -B $out @generator `
    -DPS2X_BUILD_RUNTIME=OFF -DPS2X_BUILD_TEST=OFF -DPS2X_BUILD_STUDIO=OFF }
Invoke-Checked 'Build of the tools' { & $cmake --build $out --config Release --target ps2_recomp }
