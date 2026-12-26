# Building the port

## What you need

| | |
|---|---|
| Windows 10 or 11, 64-bit | |
| Visual Studio 2022 or Build Tools 2022 | with the workload **Desktop development with C++** |
| CMake 3.21 or newer | |
| Git | |
| Your own European disc, SLES-55090 | an ISO image, or a folder with the files of the disc |
| About 20 GB of free space | an SSD helps a lot |

The American version (SLUS-21594) is not supported yet. The setup checks the program on the disc and says so.

## One command

```powershell
powershell -ExecutionPolicy Bypass -File setup.ps1 -Disc "D:\my disc.iso"
```

Without Visual Studio, CMake and Git: add `-Portable`. The script then downloads them as portable programs to `toolchain\`
(`config\downloads.txt` lists the addresses and checksums; the compiler is Clang from llvm-mingw). The launcher installs the game this way.

It downloads PS2Recomp and the libraries it uses, so it needs the internet. When it stops, fix the cause and run it again: finished steps are skipped.

| Step | Script | Result |
|---|---|---|
| 1. PS2Recomp at a fixed commit, plus `patches\` | `setup.ps1` | `tools\PS2Recomp` |
| 2. Files of the game from your disc | `setup.ps1` | `game\eu` |
| 3. Translator | `build-tools.ps1` | `build\tools` |
| 4. Translation of the game | `generate.ps1` | `generated` |
| 5. The game | `build-game.ps1` | `build\game` |
| 6. Launcher and the finished folder | `build-launcher.ps1` | `out\Naruto UC2` |

`game`, `generated`, `build` and `out` hold parts of the game or code made from it. Git ignores them. **Do not publish them.**

## DLSS and FSR (optional)

With `-Portable -Upscalers` the script downloads the libraries itself. Otherwise:

Without these libraries the port builds and runs, only without upscaling. Their files are not part of this repository; get them from their makers,
put them where the scripts look, and run `build-game.ps1` and `build-launcher.ps1` again.

- **DLSS**: [NVIDIA Streamline](https://github.com/NVIDIA-RTX/Streamline/releases) 2.14.16. Unpack it so that `sdk\streamline\include\sl_dlss.h` and `sdk\streamline\bin\x64` exist.
- **FSR**: [AMD FidelityFX SDK](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/releases) 1.1.4. Copy `ffx-api` and `PrebuiltSignedDLL` to `sdk\fidelityfx`.

NVIDIA's and AMD's libraries have their own licences.

## When something goes wrong

- **The compiler runs out of memory or the PC is slow:** set fewer compilers at once, `$env:UC2_JOBS = 4`, and run the script again.
- **`cmake.exe was not found`:** install CMake, then open a new PowerShell window.
- **Paths that are too long:** clone to a short folder such as `D:\NarutoUC2-PC`.

## The launcher and new versions

`build-launcher.ps1` packs the project's files into the launcher, so the one file is also the installer. To publish a new version:
raise the number in `VERSION`, build, and add `Naruto UC2.exe` to a release with the tag `v<number>`. Launchers find the release by the
address in `launcher\repository.txt` (`owner/name`), check the file's SHA-256 and replace themselves. When a file that decides how the
game is built has changed, they build the game again from the player's own files.

**Never add the folder `out` or `ps2EntryRunner.exe` to a release:** it contains code made from the game.

## Changing the runtime

The runtime lives in `tools\PS2Recomp` after the setup. Change it there, build with `build-game.ps1`, and store the difference in the patch:

```powershell
git -C tools\PS2Recomp add -A
git -C tools\PS2Recomp diff --cached --binary --output=..\..\patches\ps2recomp-runtime-fixes.patch
```
