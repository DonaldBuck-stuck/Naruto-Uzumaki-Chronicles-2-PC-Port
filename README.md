# Naruto: Uzumaki Chronicles 2 – PC port

An unofficial, native Windows version of the PlayStation 2 game **Naruto: Uzumaki Chronicles 2** (European version).
It is not an emulator: the game's own code is translated to C++ ahead of time (static recompilation) and runs on a
new runtime with a Vulkan renderer, smooth motion at the refresh rate of your monitor, and DLSS or FSR upscaling.

> [!IMPORTANT]
> **No game data is included, and no code made from the game.** You need your own European disc (SLES-55090). The setup
> reads it and creates everything on your PC. Please do not ask for the game or share builds of it.

![The launcher](docs/images/launcher.png)

## What it does

- **Smooth motion.** The game computes 30 steps a second. The port matches the triangles of two steps and draws real pictures
  in between, up to your monitor's refresh rate. The speed of the game does not change.
- **High resolution.** The PS2's graphics chip is reproduced in Vulkan compute shaders and drawn at up to your monitor's resolution.
- **16:9.** The camera shows more at the sides. The original 4:3 is still there.
- **DLSS and FSR** (optional) for graphics cards that cannot keep up.
- **Gamepads and keyboard** with remapping. Running follows the analog stick and the camera smoothly.
- **Save states** in ten slots, next to the game's own saves.
- **Skipping** of logos, videos and dialogue lines with one button.
- **One-file launcher** that installs the game from your disc, holds all settings and offers new versions.
- **Ten languages** in the launcher and in the port's own messages: English, Czech, French, German, Italian, Polish, Portuguese, Russian, Spanish, Ukrainian.

## Status

Playable, and still in development.

| | |
|---|---|
| Played so far | prologue, chapters 1 and 2, start of chapter 3, a few minutes in each of the first 8 missions, Survival, Duel |
| Not played yet | the rest of the story and the later missions |
| Game version | European disc only. It has English, French, German, Italian and Spanish text, and English or Japanese voices |
| System | 64-bit Windows, a graphics card with Vulkan |
| Tested on | Windows 11, Ryzen 5 9600X, GeForce RTX 4070 SUPER: about 160–180 fps at 2560×1440 with DLSS<br>GeForce RTX 2060: around 100 fps |

Known problems:

- With about ten shadow clones the game can slow down a little while other programs keep the processor busy.
- Lip movement is slightly off in some dialogues.
- Scenes with dialogue run at 30 fps on purpose, because in-between pictures tore there. This can be switched off.
- The translations of the launcher were not checked by native speakers yet. Corrections are welcome: `launcher/lang`.

## Getting started

### Installing

1. Download `Naruto UC2.exe` from the [releases](https://github.com/DonaldBuck-stuck/Naruto-Uzumaki-Chronicles-2-PC-Port/releases).
2. Start it, and choose the ISO image of your own European disc or a folder with its files.
   The file has no paid signature, so Windows may show a blue warning at first: **More info**, then **Run anyway**.
3. Wait. The launcher downloads free tools (about 300 MB, nothing is installed in Windows), builds the game on your PC and opens the launcher.

The file holds no part of the game, that is why the game has to be built. It needs about 15 GB of free space
while it works. DLSS and FSR are optional and are downloaded from NVIDIA's and AMD's own pages (750 MB more).

### Building it yourself

You need Windows 10 or 11, Visual Studio 2022 or its Build Tools with **Desktop development with C++**, [CMake](https://cmake.org/download/),
[Git](https://git-scm.com/downloads/win), about 20 GB of free space, and an ISO image of your own European disc.

```powershell
git clone https://github.com/DonaldBuck-stuck/Naruto-Uzumaki-Chronicles-2-PC-Port.git NarutoUC2-PC
cd NarutoUC2-PC
powershell -ExecutionPolicy Bypass -File setup.ps1 -Disc "D:\my disc.iso"
```

Then start `out\Naruto UC2\Naruto UC2.exe`. The build is long, because it compiles more than 58,000 translated functions.
Details, DLSS/FSR and help with problems are in [docs/BUILDING.md](docs/BUILDING.md).

## Controls

Everything can be changed in the launcher. Gamepads work as on the PS2.

| Action | Keyboard | | Action | Keyboard |
|---|---|---|---|---|
| Move | W A S D | | L1 / R1 | Q / E |
| Camera | I J K L | | L2 / R2 | 1 / 3 |
| Menu directions | Arrows | | Start / Select | Enter / Tab |
| Cross | X or Space | | Save / load state | F5 / F6 |
| Square | Z | | List of states | F7 |
| Triangle | V | | Show fps | F3 |
| Circle | C or Esc | | Full screen / screenshot | F11 / F12 |

## How it works

```mermaid
flowchart LR
    disc[Your disc] --> elf[Game program]
    elf --> recomp[PS2Recomp<br/>main processor to C++]
    elf --> vu[vu1gen<br/>geometry processor to C++]
    recomp --> build[C++ compiler]
    vu --> build
    runtime[Runtime from this port<br/>Vulkan, sound, input, save states] --> build
    build --> game[Native game]
    disc --> data[Pictures, sound, videos]
    data --> game
```

More in [docs/HOW-IT-WORKS.md](docs/HOW-IT-WORKS.md).

## Credits

- [PS2Recomp](https://github.com/ran-j/PS2Recomp) by ran-j and contributors: the recompiler and the runtime this port builds on.
- [rac-rs](https://github.com/AsobiCodes/rac-rs) by AsobiCodes, a port of Ratchet & Clank: it showed that translating the VU1
  processor ahead of time pays off, and helped as an example.
- [raylib](https://www.raylib.com/), [Dear ImGui](https://github.com/ocornut/imgui) and [FFmpeg](https://ffmpeg.org/).
- AMD FidelityFX Super Resolution, and NVIDIA DLSS with Streamline.

## Licence

The code in this repository is under the [GNU GPL, version 3](LICENSE), like PS2Recomp.

This is a fan project. It is not made, supported or approved by Bandai Namco, the authors of Naruto, Sony, AMD or NVIDIA. Names and trademarks belong to their owners.
