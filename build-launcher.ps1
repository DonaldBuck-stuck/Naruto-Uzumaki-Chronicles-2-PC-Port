# Builds the launcher and prepares the folder out\Naruto UC2 (launcher, game and libraries).
# Leaves the player's settings (bin\settings.ini) and the prepared files of the game alone.
# -Only <exe>: builds only the launcher, which is also the installer: one file with the whole project inside.
# -NoLauncher: prepares only the game (the installer copies itself).
param([string]$folder = 'Naruto UC2', [string]$Out, [string]$Only, [switch]$NoLauncher)
$ErrorActionPreference = 'Stop'
$release = Join-Path $PSScriptRoot 'build\game\tools\PS2Recomp\ps2xRuntime\Release'
if (-not $Out) { $Out = Join-Path $PSScriptRoot "out\$folder" }
$bin = Join-Path $out 'bin'
if (-not $NoLauncher) {
    # The files of the project, and a number made from those that decide how the game is built:
    # after an update the launcher builds the game again only when it changed.
    New-Item -ItemType Directory -Force "$PSScriptRoot\build" | Out-Null
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $files = @(Get-ChildItem $PSScriptRoot -File | Where-Object { $_.Name -match '^(CMakeLists\.txt|VERSION|LICENSE|README\.md|(setup|common|generate|get-tools|build-\w+)\.ps1)$' }) +
        @(Get-ChildItem "$PSScriptRoot\config\SLES_550.90.toml", "$PSScriptRoot\config\SLES_550.90.functions.csv", "$PSScriptRoot\config\downloads.txt", "$PSScriptRoot\patches\*.patch",
            "$PSScriptRoot\port\*", "$PSScriptRoot\tools\vu1gen\vu1gen.cs", "$PSScriptRoot\launcher\*.cs", "$PSScriptRoot\launcher\*.txt", "$PSScriptRoot\launcher\lang\*.txt" -File)
    $project = "$PSScriptRoot\build\project.zip"
    if (Test-Path $project) { Remove-Item $project }
    $zip = [IO.Compression.ZipFile]::Open($project, 'Create')
    $hashes = ''
    foreach ($file in $files) {
        $name = $file.FullName.Substring($PSScriptRoot.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name) | Out-Null
        if ($name -match '^(config|patches|port|tools|launcher/lang)/|^CMakeLists\.txt$|^build-game\.ps1$') { $hashes += $name + (Get-FileHash $file.FullName -Algorithm SHA256).Hash }
    }
    $zip.Dispose()
    $sha = [Security.Cryptography.SHA256]::Create()
    [IO.File]::WriteAllText("$PSScriptRoot\build\gameid.txt", [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($hashes))).Replace('-', ''))
    # The texts of all languages go into the launcher; the game reads the same files.
    $resources = @(Get-ChildItem "$PSScriptRoot\launcher\lang\*.txt" | ForEach-Object { "/resource:$($_.FullName),lang.$($_.BaseName)" }) +
        "/resource:$project,project.zip" + "/resource:$PSScriptRoot\build\gameid.txt,gameid" + "/resource:$PSScriptRoot\VERSION,version" + "/resource:$PSScriptRoot\launcher\repository.txt,repository" + "/resource:$PSScriptRoot\port\icon.ico,icon"
    $exe = if ($Only) { $Only } else { New-Item -ItemType Directory -Force $out | Out-Null; "$out\Naruto UC2.exe" }
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /codepage:65001 `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
        /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:Microsoft.VisualBasic.dll @resources "/win32icon:$PSScriptRoot\port\icon.ico" "/out:$exe" "$PSScriptRoot\launcher\Launcher.cs" "$PSScriptRoot\launcher\Installer.cs" "$PSScriptRoot\launcher\Look.cs"
    if ($LASTEXITCODE -ne 0) { throw 'The launcher did not build.' }
    if ($Only) { return }
}
# Copies files over older ones. The launcher that runs the update holds SDL2.dll, and the game may be running:
# such a file cannot be overwritten, only renamed. The launcher deletes the .old files at its next start.
function Copy-Over([string[]]$from, [string]$to) {
    foreach ($file in Get-ChildItem $from -File) {
        $target = Join-Path $to $file.Name
        try { Copy-Item $file.FullName $target -Force }
        catch {
            if (-not (Test-Path $target)) { throw }
            $old = "$target.$([Guid]::NewGuid().ToString('N')).old"
            Move-Item $target $old
            try { Copy-Item $file.FullName $target -Force }
            catch {
                if (Test-Path $target) { Remove-Item $target -Force }
                Move-Item $old $target
                throw
            }
        }
    }
}
New-Item -ItemType Directory -Force $bin | Out-Null
Remove-Item "$bin\*.old" -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$bin\lang" | Out-Null
Copy-Item "$PSScriptRoot\launcher\lang\*.txt" "$bin\lang" -Force
Copy-Over "$release\ps2EntryRunner.exe", "$release\*.dll" $bin
# Microsoft's libraries that another PC may not have; Microsoft allows shipping them with programs.
# The portable compiler puts its own into the game.
if (-not (Test-Path "$PSScriptRoot\toolchain\llvm")) {
    $crt = Get-ChildItem "$env:ProgramFiles*\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT" -Directory -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (-not $crt) { throw 'The Visual C++ libraries (Redist) are missing.' }
    Copy-Over "$($crt.FullName)\msvcp140.dll", "$($crt.FullName)\msvcp140_atomic_wait.dll", "$($crt.FullName)\vcruntime140.dll", "$($crt.FullName)\vcruntime140_1.dll" $bin
}
# FSR (AMD) and DLSS (NVIDIA): the makers' signed libraries with their licences. The game runs without them, only without upscaling.
$fsr = Join-Path $PSScriptRoot 'sdk\fidelityfx'
$dlss = Join-Path $PSScriptRoot 'sdk\streamline'
$licences = Join-Path $bin 'licenses'
New-Item -ItemType Directory -Force $licences | Out-Null
if (Test-Path "$fsr\PrebuiltSignedDLL\amd_fidelityfx_vk.dll") {
    Copy-Over "$fsr\PrebuiltSignedDLL\amd_fidelityfx_vk.dll" $bin
    $notice = Get-Content "$fsr\ffx-api\include\ffx_api\ffx_api.h" -TotalCount 40 | Where-Object { $_ -match '^//' } | ForEach-Object { $_ -replace '^// ?', '' }
    [IO.File]::WriteAllLines("$licences\FidelityFX.txt", [string[]]$notice)
}
if (Test-Path "$dlss\bin\x64\sl.interposer.dll") {
    Copy-Over "$dlss\bin\x64\sl.interposer.dll", "$dlss\bin\x64\sl.common.dll", "$dlss\bin\x64\sl.dlss.dll", "$dlss\bin\x64\nvngx_dlss.dll", "$dlss\bin\x64\NvLowLatencyVk.dll" $bin
    # Frame generation, which NVIDIA only allows together with Reflex.
    Copy-Over "$dlss\bin\x64\sl.dlss_g.dll", "$dlss\bin\x64\nvngx_dlssg.dll", "$dlss\bin\x64\sl.reflex.dll", "$dlss\bin\x64\sl.pcl.dll" $bin
    Copy-Item "$dlss\bin\x64\reflex.license.txt" "$licences\Reflex.txt" -Force
    Copy-Item "$dlss\license.txt" "$licences\Streamline.txt" -Force
    Copy-Item "$dlss\bin\x64\nvngx_dlss.license.txt" "$licences\DLSS.txt" -Force
}
$settings = Join-Path $bin 'settings.ini'
$prepared = if ($env:UC2_GAME) { $env:UC2_GAME } else { Join-Path $PSScriptRoot 'game\eu' }
if (-not (Test-Path $settings) -and (Test-Path "$prepared\SLES_550.90")) {
    [IO.File]::WriteAllText($settings, "game_folder=$prepared`r`n", (New-Object Text.UTF8Encoding($false)))
}
"Done: $out"
