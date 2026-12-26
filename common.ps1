# Shared by the build scripts.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot

# With the folder toolchain\ (setup.ps1 -Portable) everything is built with the tools in it, otherwise with Visual Studio.
$portable = Test-Path "$root\toolchain\llvm"
if ($portable) {
    $llvm = (Get-ChildItem "$root\toolchain\llvm" -Directory | Select-Object -First 1).FullName
    $cmake = (Get-ChildItem "$root\toolchain\cmake\*\bin\cmake.exe" | Select-Object -First 1).FullName
    $git = "$root\toolchain\git\cmd\git.exe"
    $env:Path = "$llvm\bin;$root\toolchain\ninja;$(Split-Path $git);$env:SystemRoot\System32;$env:SystemRoot"
    $generator = '-G', 'Ninja Multi-Config', '-DCMAKE_C_COMPILER=x86_64-w64-mingw32-clang', '-DCMAKE_CXX_COMPILER=x86_64-w64-mingw32-clang++',
        '-DCMAKE_RC_COMPILER=x86_64-w64-mingw32-windres', '-DCMAKE_EXE_LINKER_FLAGS=-static'
}
else {
    function Find-Tool([string]$name, [string]$fallback) {
        $found = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($found) { return $found.Source }
        if (Test-Path $fallback) { return $fallback }
        throw "$name was not found. See docs\BUILDING.md for what has to be installed."
    }
    $cmake = Find-Tool 'cmake.exe' "$env:ProgramFiles\CMake\bin\cmake.exe"
    $git = Find-Tool 'git.exe' "$env:ProgramFiles\Git\cmd\git.exe"
    $env:Path = (Split-Path $git) + ';' + $env:Path
    $generator = '-G', 'Visual Studio 17 2022', '-A', 'x64'
}

# Compiler processes at once: each needs up to about 1 GB of memory. Set UC2_JOBS to change it.
$memory = [int][Math]::Floor((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB) - 3
$jobs = if ($env:UC2_JOBS) { [int]$env:UC2_JOBS } else { [Math]::Max(1, [Math]::Min($memory, [Environment]::ProcessorCount - 2)) }
$env:CL = "/MP$jobs"
$env:CMAKE_BUILD_PARALLEL_LEVEL = if ($portable) { $jobs } else { 1 } # Visual Studio runs its compilers by /MP

# The files of the game: setup.ps1 -Game puts them elsewhere.
$game = if ($env:UC2_GAME) { $env:UC2_GAME } else { "$root\game\eu" }

function Invoke-Checked([string]$what, [scriptblock]$command) {
    # What a program writes to its error output is not an error by itself; its exit code decides.
    $ErrorActionPreference = 'Continue'
    & $command
    if ($LASTEXITCODE) { throw "$what failed ($LASTEXITCODE)" }
}
