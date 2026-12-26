# Builds only the runtime, without the game's code. Useful to check changes of the runtime quickly.
. "$PSScriptRoot\common.ps1"
$out = "$root\build\runtime"
Invoke-Checked 'CMake configure' { & $cmake -S "$root\tools\PS2Recomp" -B $out @generator `
    -DPS2X_BUILD_RECOMP=OFF -DPS2X_BUILD_ANALYZER=OFF -DPS2X_BUILD_TEST=OFF -DPS2X_BUILD_STUDIO=OFF `
    -DPS2X_ENABLE_LTO=OFF -DPS2X_ENABLE_AGRESSIVE_LOGS=OFF }
Invoke-Checked 'Build of the runtime' { & $cmake --build $out --config Release --target ps2_runtime }
