# Iron Engine

Iron Engine is an experimental project that aims to produce an agentic-friendly
game engine: one that AI agents can use as easily as people can.

Built for agents:

- **`iron` command line:** agents can create and edit projects and scenes, build,
  test, export, take a one-shot screenshot of a scene (`iron render`), create C#
  scripts and drive a running game (`iron game`). Commands return JSON, and
  `iron help --json` describes every command. See
  [modules/iron_cli](modules/iron_cli/README.md).
- **MCP server:** `--mcp-server` lets AI tools work with scenes, resources, project
  settings, code and running games, call any bound engine method, run CLI commands
  (`iron_cli` tool; `api`, `exec`, `game`, `shell`, `batch` and `mcp` are refused there:
  `engine_api` covers `api` and `exec`, `game_control` and `project_config` cover `game`,
  `shell`, `batch` and `mcp` have no MCP equivalent) and read project
  resources and prompts. See [modules/mcp](modules/mcp/README.md).
- **AI in the editor:** edit nodes and generate assets with AI, and follow the tasks
  in the AI dock.

Other features:

- 3D rendered by Borealis, the C# renderer of [s&box](https://github.com/Facepunch/sbox-public)
  (Vulkan), next to the engine's OpenGL ("Compatibility") renderer, which draws 2D and is the only
  rendering method
- Panorama, a Source 2-style UI system (XML/HTML, CSS and JavaScript), with a
  ready-made game menu kit
- Box2D and Box3D physics backends
- C# networking with synced properties, ported in part from s&box
- WorldScape3D terrain and interactive music

Iron Engine is a fork of [Godot Engine](https://godotengine.org) and
[Redot Engine](https://www.redotengine.org), and builds on their editor and scene
system.

> [!WARNING]
> Iron Engine is an experiment, not a production engine. Expect breaking
> changes, unfinished features and rough edges. Projects made with it may not
> open in Godot or Redot, or in later versions of Iron.

## Rendering

Iron has one rendering method, GLES3 "Compatibility" (`gl_compatibility`). It
needs a GPU and driver with OpenGL 3.3 (or OpenGL ES 3.0). `vulkan` and `metal`
are not separate renderers: they create the same GL ES 3 context on top of
Vulkan or Metal through a translation layer. Direct3D 12, Forward+, Mobile and
the RenderingDevice API are gone. Select a driver with `--rendering-driver` or
the `rendering/gl_compatibility/driver` project settings (one per platform).

| Driver | Platform | Runs on |
|---|---|---|
| `opengl3` | all | native OpenGL (GLX, WGL, NSOpenGL), OpenGL ES on Android and iOS |
| `opengl3_es` | Linux/BSD | native OpenGL ES over EGL |
| `opengl3_angle` | Windows, macOS | ANGLE: Direct3D 11 on Windows, Metal on macOS (same as `metal`) |
| `vulkan` | Linux/BSD | Mesa Zink over any Vulkan driver |
| `vulkan` | Windows, macOS | ANGLE Vulkan; only in builds made with `angle_vulkan=yes` |
| `metal` | macOS | ANGLE Metal |
| `dummy` | all | no rendering, used by `--headless` |

If the requested driver is unavailable (not in the build, no Vulkan driver, ANGLE
fails to start), Iron warns and falls back, as `fallback_to_native` and
`fallback_to_angle` allow: `vulkan` on Windows tries ANGLE Direct3D 11, then
OpenGL; the other drivers fall back to `opengl3`. `RenderingServer` reports the
driver in use and `get_video_adapter_backend()` the real backend, for example
`Vulkan (Zink)`; the startup banner and `iron doctor --render` show it too.

- Honeykrisp (Asahi Linux) and KosmicKrisp or MoltenVK (macOS) are Vulkan
  drivers. Use them through `vulkan`. Honeykrisp is not a Metal path.
- On Linux, `vulkan` needs a Mesa build with Zink and a Vulkan device. When Mesa
  would silently use a software rasterizer instead of Zink, Iron detects it and
  falls back.
- `rendering/gl_compatibility/vulkan_icd` is the path of a Vulkan ICD manifest
  (for example `/usr/share/vulkan/icd.d/asahi_icd.json`). It is exported as
  `VK_DRIVER_FILES` before the context is created, unless `VK_DRIVER_FILES` or
  `VK_ICD_FILENAMES` is already set. It applies to `vulkan` on every platform.
- OpenXR needs native OpenGL (`opengl3` or `opengl3_es`).
- Not supported yet: `metal` on iOS (iOS uses `opengl3`) and `vulkan` on Android
  (Android uses `opengl3`).

`misc/scripts/install_angle.py` downloads the prebuilt ANGLE libraries of
[godot-angle-static](https://github.com/godotengine/godot-angle-static)
(chromium/8118.1). They contain the Direct3D 11 and Metal backends but not the
Vulkan one, so `vulkan` on Windows and macOS needs your own ANGLE build. Build
ANGLE with `angle_enable_vulkan=true` (and `angle_enable_d3d11=true` on Windows,
`angle_enable_metal=true` on macOS, `angle_enable_gl=false`,
`is_component_build=false`), name the static libraries like the downloaded ones
(`libANGLE.windows.x86_64.a`, `libANGLE.macos.arm64.a`, and so on), put them in
the `angle_libs` folder and build the engine with `angle_vulkan=yes`. At run
time ANGLE needs the Vulkan loader and an ICD (`vulkan-1.dll` on Windows,
KosmicKrisp or MoltenVK on macOS).

The OpenGL renderer draws 2D and owns textures, meshes, materials and lights.
3D scenes are drawn by Borealis, the C# renderer of s&box (Vulkan, vendored in
`thirdparty/borealis`): `RasterizerSceneBorealis` (`drivers/borealis/scene`) sends
each frame to the managed `Iron.Borealis` library, which `modules/mono` loads at
start-up, and the result is copied into the GLES3 render target with Godot's tone
mapper. Lights and shadows, sky, reflections, fog, HDR glow, tone mapping,
`StandardMaterial3D`/`ORMMaterial3D`, skinned and blend shape meshes, `MultiMesh`,
projected decals, lines and CPU particles are supported. For `GPUParticles3D`, GLES3 simulates the
particles and Borealis draws the active meshes with their transforms and colours.
Each visible view requires a synchronous GPU readback. The 3D simulation supports
manual emission and up to 32 sphere or box colliders and 32 sphere or box
attractors per emitter. Use each field's cull mask to select particle layers.
A linked 3D sub-emitter can spawn particles at start, end, collision or regular intervals.
SDF and heightfield colliders, vector field attractors and trails remain unsupported in 3D. Draw materials receive neither custom per-particle
shader data nor sprite animation frames.
Borealis needs a Vulkan device (lavapipe works)
and the Slang libraries (`misc/scripts/install_slang.py`); without them 3D is not drawn.

Borealis supports [screen-space ambient occlusion](drivers/borealis/README.md#screen-space-ambient-occlusion)
using the visible scene depth. The effect also darkens direct lighting and emission.
[Screen-space indirect lighting](drivers/borealis/README.md#screen-space-indirect-lighting) adds
one bounce of light from visible surfaces in the current frame.
[Screen-space reflections](drivers/borealis/README.md#screen-space-reflections) use a shared
angle-dependent reflection strength across depth-writing surfaces.

Rectangular AreaLight3D emitters use nine samples, including optional texture color.

Remaining rendering gaps include SDFGI, VoxelGI, lightmaps,
reflection probes, fog volumes and volumetric fog,
area light shadows, light projectors, TAA/FSR and multiview/XR. The full
list and the design are in [drivers/borealis/README.md](drivers/borealis/README.md).

## Panorama game menus

`modules/panorama` is a UI system modeled on Valve's Panorama: layouts in XML
or an HTML dialect, CSS styling and JavaScript on QuickJS-ng. It ships a menu
kit (main menu, pause menu, settings, loading screen and credits) that the
`PanoramaGameMenu` node shows and wires up natively; see
[modules/panorama/doc_classes/PanoramaGameMenu.xml](modules/panorama/doc_classes/PanoramaGameMenu.xml)
and [modules/panorama/README.md](modules/panorama/README.md). To edit the kit,
copy it into your project with the editor's "Install Panorama Menu Kit..." tool
menu item, `PanoramaServer.install_menu_kit()` or `iron ui install-menus`. Files
in `res://ui/menus` replace the embedded kit files of the same name.

## New projects

Every new project (project manager, `iron project create`, `IronProjectScaffold.apply()`) gets `AGENTS.md`, `LLMS.md`, a
one-line `CLAUDE.md` (`@AGENTS.md`), `.gitignore` and `.gitattributes`, and is initialized as a git repository on `main`
with an initial commit when a git identity is configured. Existing files are never overwritten. `AGENTS.md` tells AI
agents to rely on the upstream documentation listed in `LLMS.md`, to add the AI model as a `Co-authored-by` co-author on
every commit (merge commits included), and to do each task in its own git worktree that is merged back into the project.
`iron project create` accepts `--no-git`, `--no-git-commit` and `--co-author "Name <email>"` (or `$IRON_CO_AUTHOR`).
The initial commit holds only the files the scaffold and the project creation wrote: files that were already in the
folder stay untracked and are listed in the result, and `.gitignore` keeps `.env`, `*.pem` and `*.key` out. A project
installed from a ZIP template is committed the same way. `iron project scaffold [dir]` adds the same files and `git init`
to an existing project and commits everything git does not ignore only with `--git-commit`; a folder that already is a
git repository is never committed into. A missing git or git identity only produces a warning.

## Installation (Homebrew)

You can install Iron Engine on macOS (Apple Silicon, unsigned) or Linux (`arm64` / `amd64`) using the repository's Homebrew tap:

```sh
brew tap tuxpepe1893/iron-engine https://github.com/tuxpepe1893/iron-engine
```

- **macOS (Apple Silicon):**
  ```sh
  brew install --cask iron-engine
  ```
  If macOS Gatekeeper blocks the unsigned app on first launch:
  ```sh
  xattr -dr com.apple.quarantine "/Applications/Iron Engine.app"
  ```
- **Linux (`arm64` / `amd64`):**
  ```sh
  brew install iron-engine
  ```

## Building

Iron builds like Godot. You need Python 3, SCons, a C++ toolchain and a stable .NET 11 SDK (11.0.101 or newer in the 11.0 series). C# is the only scripting
language, and the .NET module (`modules/mono`) is enabled by default:

```sh
python3 misc/scripts/install_slang.py
scons platform=<macos|linuxbsd|windows> target=editor
bin/<editor binary>.mono --headless --generate-mono-glue modules/mono/glue
python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin
python3 misc/iron/run_smoke.py --engine bin/<editor binary>.mono
```

The editor binary and the GodotSharp assemblies go to `bin/`. The editor
cannot run C# until glue generation and assembly compilation finish. The smoke test builds a fresh C# project from the local SDK and checks gameplay timers and both physics servers. See Godot's
[compiling with .NET docs](https://docs.godotengine.org/en/stable/engine_details/development/compiling/compiling_with_dotnet.html),
and the general [compiling docs](https://docs.godotengine.org/en/stable/engine_details/development/compiling/)
for each platform's prerequisites. On Apple Silicon,
`python3 misc/iron/build_macos.py` builds and packages the C# editor.
Iron's own tooling is tested mainly on macOS (Apple Silicon).

### C# and .NET 11

C# runs on CoreCLR from the .NET 11 runtime and SDK. The Mono runtime is not used. The
editor and desktop games load CoreCLR through `hostfxr`, which the engine finds
through `DOTNET_ROOT` (or `DOTNET_ROOT_<ARCH>`), `/etc/dotnet/install_location`,
the default install directories (`/usr/share/dotnet`, `/usr/local/share/dotnet`,
`C:\Program Files\dotnet`) or the `dotnet` executable on `PATH`. The layout of the
module and how to test it are in [modules/mono/README.md](modules/mono/README.md).

| Platform | C# runtime | Status |
| --- | --- | --- |
| Windows, macOS, Linux | CoreCLR through `hostfxr` | Supported. Verified on Linux (glue, assemblies, project creation, build, run, hot reload and the C# test suites). Windows and macOS are read-only checked. |
| Android | CoreCLR through `libcoreclr.so` and `coreclr_initialize` | Experimental. arm64, arm32 and x86_64 only: there is no CoreCLR runtime pack for x86. Not run on a device here. |
| iOS | NativeAOT (`PublishAot`) linked into an xcframework | Experimental. Needs macOS and Xcode to export. Package restore is checked on Linux with `misc/iron/check_ios_dotnet_restore.py`, the native compile and link and device runs are not verified. |
| Web | none | Not a platform. Iron Engine has no Web build: there is no .NET runtime for the browser, so a Web export could not run any game logic. |

The `dotnet publish` runtime mode of an export is the preset option
`dotnet/runtime_mode` (Project Settings/Managed .NET/NativeAOT):

- **Project Settings** (default) publishes with whatever the `.csproj` sets.
  iOS always uses NativeAOT.
- **Managed .NET** publishes `PublishAot=false`, `PublishTrimmed=false` and
  `EnableDynamicLoading=true`, so the game runs on CoreCLR.
- **NativeAOT** publishes `PublishAot=true`, `NativeLib=Shared` and
  `PublishTrimmed=true`, so the game runs as native code.

Choosing Managed .NET or NativeAOT explicitly works for Windows, macOS and Linux
exports. On other platforms use Project Settings.

To run the engine's unit tests, build with `tests=yes` and run
`bin/<editor binary>.mono --headless --test` (add a doctest filter such as
`--test-case="*Panorama*"`). Other checks: `python3 misc/iron/run_panorama_tests.py`
and `python3 misc/iron/run_panorama_menu_tests.py` start it on a throwaway project
and exercise Panorama and the menu kit (the editor binary defaults to `$IRON_ENGINE`,
else the newest `bin/iron.*.editor*.mono`; override it with `--engine`).
`python3 misc/iron/run_borealis_render_test.py` renders a known 3D scene under Xvfb
(`--rendering-driver opengl3`, or `vulkan`) and checks the pixels; to iterate on the Borealis renderer without building the
engine, run the offscreen harness in `drivers/borealis/tests/Iron.Borealis.Harness`.
`python3 misc/iron/test_canvas_render.py` renders a known 2D scene (ColorRect, Sprite2D, Polygon2D, Line2D, shader, TileMapLayer,
light, Label) on `opengl3` and `vulkan` and checks the pixels and that both frames match; `python3 misc/iron/test_audio_mix.py`
plays generated sines through the mixer (Dummy driver) and checks the captured samples (levels, bus volume, stop, 2D panning).

C# projects target `net11.0`. The `GodotSharp` and
`Godot.NET.Sdk` packages use `4.8.0-iron.0.2.0` to keep Iron's local SDK
separate from upstream Godot 4.8.0 in the NuGet cache. Existing projects should
set `Sdk="Godot.NET.Sdk/4.8.0-iron.0.2.0"` and list the editor's
`GodotSharp/Tools/nupkgs` directory in their NuGet.Config. NuGet reuses extracted
packages across local rebuilds. The editor build and `iron build` therefore remove a cached engine
package (only that id and version) whose `.nupkg` differs from the one next to
the engine before they restore. Plain `dotnet build` does not: if it fails with
NU1202, or compiles against old bindings, remove that package from
`~/.nuget/packages`, set `NUGET_PACKAGES` to an empty folder for the build, or
run `dotnet nuget locals global-packages --clear`. A project still on an older
target framework gets error GODOT0001 from the SDK, and the editor upgrades it
when the project is opened.

## Contributing

Contributions are welcome through pull requests. Fork the repository, make
your change on a branch, and open a PR against `main`. Please read the
[Code of Conduct](CODE_OF_CONDUCT.md) first. Only the maintainer can push to this
repository; every change from anyone else goes through a reviewed pull request.

## License and credits

Iron Engine is released under the [MIT License](LICENSE.txt).

It is built on the work of the Godot Engine contributors ([AUTHORS.md](AUTHORS.md))
and the Redot Engine contributors ([REDOT_AUTHORS.md](REDOT_AUTHORS.md)), both
under MIT. Bundled third-party libraries keep their own licenses, listed in
[COPYRIGHT.txt](COPYRIGHT.txt) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Iron Engine is not affiliated with or endorsed by the Godot Foundation, the
Redot project or Facepunch Studios.
