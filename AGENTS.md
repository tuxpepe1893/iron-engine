# Agent Guidelines

- When committing, add the model as a co-author with a Git trailer, for example `Co-authored-by: Claude Opus 5.5 <noreply@anthropic.com>`.
- When you discover a bug, open a GitHub issue for it in this repository.

## Project facts

- Rendering: GLES3 "Compatibility" (`gl_compatibility`) is the only rendering method. Drivers: `opengl3`, `opengl3_es`, `opengl3_angle`, `vulkan`, `metal` and `dummy`. `vulkan` and `metal` are GL ES 3 contexts over Mesa Zink (Linux) or ANGLE (Windows, macOS), not a RenderingDevice backend (`rendering_driver_names.h`, README "Rendering"). Direct3D 12, Forward+, Mobile and the RenderingDevice stack remain removed.
- 3D is rendered by three.js running on QuickJS-ng: C++ in `drivers/three` (`RasterizerSceneThree`, `runtime/`), JavaScript in `drivers/three/js`. scons embeds the JS files, so rebuild after editing them. `drivers/gles3` still draws 2D and owns textures, meshes, materials and lights. Several 3D features are silent no-ops; the list is in `drivers/three/README.md`.
- The Panorama UI system and the game menu kit are in `modules/panorama` (see its `README.md`). QuickJS comes from `drivers/quickjs`.
- C# is the only scripting language. The .NET module (`modules/mono`, CoreCLR on .NET 11) is on; there is no MonoVM. See `modules/mono/README.md`.
- Tests: build with `tests=yes` and run `bin/<editor binary> --headless --test` (doctest). Also `python3 misc/iron/run_panorama_tests.py`, `python3 misc/iron/run_panorama_menu_tests.py` and `drivers/three/tests/standalone/build.sh` (the three.js runtime without the engine).
