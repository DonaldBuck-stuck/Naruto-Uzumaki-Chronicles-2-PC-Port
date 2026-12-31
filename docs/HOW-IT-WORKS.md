# How it works

## The game's code

The game's program for the PS2's main processor (EE) is translated by [PS2Recomp](https://github.com/ran-j/PS2Recomp): every function becomes a C++ function
that does the same with the same memory. `config/SLES_550.90.functions.csv` says where functions start and end, `config/SLES_550.90.toml` holds
the settings and a few small changes, such as skipping dialogue with one button.

The geometry processor (VU1) ran a program of its own. `tools/vu1gen` translates it ahead of time as well, including the timing that the
program relies on. Like on the console it works beside the main processor, on a thread of its own: `handOverTransfers` in `ps2_memory.cpp`
gives it copies of the data, and `settleGeometry` waits for it before the game looks at anything it works on.

## The runtime

`patches/ps2recomp-runtime-fixes.patch` contains the changes and additions to PS2Recomp's runtime. The larger ones:

| Part | Files in `ps2xRuntime` | |
|---|---|---|
| Renderer | `gs_vulkan_raster`, `shaders/gs_raster.comp` | The graphics chip (GS) as a rasterizer in Vulkan compute shaders, at a higher resolution |
| In-between pictures | `gs_smooth` | Matches triangles of two steps of the game and draws the steps in between |
| Upscaling | `gs_upscaler` | DLSS and FSR, fed with motion vectors from the matched triangles; also their frame generation |
| Save states | `ps2_save_state`, `game_menu` | The whole console in one file |
| Window and input | `gs_vulkan_window`, `host_gamepad`, `ps2_pad` | Full screen, gamepads, remapping |

`port/uc2_controls.cpp` is specific to this game: running with an analog stick, turning the camera by the mouse, clicks that go on in scenes, the title screen, menus and world map on a wide screen, and the camera after skipped scenes. The game cuts the world off exactly at the edge of the picture; here it cuts a little further out, so that the in-between pictures have something to show there.

`port/uc2_pointer.cpp` makes the game's menus and its world map work with the mouse. It answers the game's own questions about pressed buttons, so a gamepad keeps working next to it. The pointer's picture is drawn there too.

`port/uc2_hints.cpp` draws the keys or buttons that belong to each player where the game shows those of a PS2 gamepad.

`port/uc2_mouths.cpp` moves the mouths of talking characters. The disc has one set of movements, made for the English voices, and the European game hurried them for a television of 50 pictures a second. They now keep the pace of the voice, and with the Japanese voices the movement is worked out from the spoken line itself.

## Why in-between pictures

The game's logic is tied to 30 steps a second; running it faster would run the game itself faster. So the logic stays as it is.
The renderer keeps the previous step, finds for each triangle where it was, and draws it at the positions in between, seen by a camera that moves in between as well.
What cannot be matched is taken from the nearest step. The price is a short delay of the picture, because the next step has to be known first.
