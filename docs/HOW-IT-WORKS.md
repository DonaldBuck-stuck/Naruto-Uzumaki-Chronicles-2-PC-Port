# How it works

## The game's code

The game's program for the PS2's main processor (EE) is translated by [PS2Recomp](https://github.com/ran-j/PS2Recomp): every function becomes a C++ function
that does the same with the same memory. `config/SLES_550.90.functions.csv` says where functions start and end, `config/SLES_550.90.toml` holds
the settings and a few small changes, such as skipping dialogue with one button.

The geometry processor (VU1) ran a program of its own. `tools/vu1gen` translates it ahead of time as well, including the timing that the
program relies on.

## The runtime

`patches/ps2recomp-runtime-fixes.patch` contains the changes and additions to PS2Recomp's runtime. The larger ones:

| Part | Files in `ps2xRuntime` | |
|---|---|---|
| Renderer | `gs_vulkan_raster`, `shaders/gs_raster.comp` | The graphics chip (GS) as a rasterizer in Vulkan compute shaders, at a higher resolution |
| In-between pictures | `gs_smooth` | Matches triangles of two steps of the game and draws the steps in between |
| Upscaling | `gs_upscaler` | DLSS and FSR, fed with motion vectors from the matched triangles |
| Save states | `ps2_save_state`, `save_state_menu` | The whole console in one file |
| Window and input | `gs_vulkan_window`, `host_gamepad`, `ps2_pad` | Full screen, gamepads, remapping |

`port/uc2_controls.cpp` is specific to this game: running with an analog stick and the camera after skipped scenes.

## Why in-between pictures

The game's logic is tied to 30 steps a second; running it faster would run the game itself faster. So the logic stays as it is.
The renderer keeps the previous step, finds for each triangle where it was, and draws it at the positions in between, seen by a camera that moves in between as well.
What cannot be matched is taken from the nearest step. The price is a short delay of the picture, because the next step has to be known first.
