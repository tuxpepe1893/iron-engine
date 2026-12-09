# .NET module (C#)

`modules/mono` adds C# scripting to Iron Engine. C# is the only scripting
language. The managed side runs on CoreCLR from the .NET 11 runtime (target
framework `net11.0`, C# 15). The Mono runtime is not used, even though the module and
its scons options keep the historical name `mono`.

## Layout

| Path | What it is |
| --- | --- |
| `mono_gd/gd_mono.cpp` | Starts the runtime. Editor and desktop builds find `hostfxr` (see below), initialize it with the `GodotPlugins.runtimeconfig.json` and get the `GodotPlugins` entry points. On Android it initializes CoreCLR directly from `libcoreclr.so` with `coreclr_initialize`. `gd_mono_cache.*` caches managed method pointers. |
| `editor/hostfxr_resolver.cpp` | Locates `hostfxr`: `DOTNET_ROOT` (and `DOTNET_ROOT_<ARCH>`), `/etc/dotnet/install_location`, the default install directories, then the `dotnet` executable on `PATH` (`gd_mono.cpp`). |
| `csharp_script.cpp`, `managed_callable.cpp`, `signal_awaiter_utils.cpp`, `glue/runtime_interop.cpp` | The `CSharpScript` language, managed callables and the native side of the interop. |
| `glue/GodotSharp/` | The managed API: `GodotSharp` (generated bindings are written to `GodotSharp/Generated` by the engine), `GodotSharpEditor`, `GodotPlugins` (assembly load contexts and entry points), `Iron.HotReload*` and `Iron.Networking` (also packed into GodotSharp, with the Godot integration in `GodotSharp/Iron/Networking`). |
| `editor/Godot.NET.Sdk/` | The `Godot.NET.Sdk` MSBuild SDK (`Sdk/Sdk.props`, `Sdk.targets`, `Android.props`, `iOS.props`, `iOS.targets`), the `Godot.SourceGenerators` and the `Godot.SourceGenerators.Tests` project. The generators are `IIncrementalGenerator`s built against Microsoft.CodeAnalysis 5.12.0, the Roslyn of the .NET 11 SDK, so they need that compiler or a newer one (`Godot.NET.Sdk` already requires the .NET 11 SDK; a generator built against a newer Roslyn than the user's compiler would fail to load, so do not raise the version past the SDK's). Each registers one source output over the compilation (`GeneratorContext`), so they do not cache per syntax node yet; `NativeDependenciesGenerator` is the one with a fine-grained pipeline. |
| `editor/GodotTools/` | The editor plugin: build panel, solution and project handling, IDE integration and the export plugin (`GodotTools/Export/ExportPlugin.cs`, which runs `dotnet publish`). |
| `build_scripts/build_assemblies.py` | Builds and packs all managed assemblies and copies them to `bin/GodotSharp`. |
| `tests/` | C# test harnesses, see below. |
| `thirdparty/` | The `hostfxr` header and the Android cryptography jar. |

## Building

Build the engine with scons (the module is on by default), then generate the glue and
build the assemblies. The editor binary is needed for the glue, and `bin/` must be
the same directory that you pass to the build script:

```sh
scons platform=linuxbsd target=editor
bin/<editor binary>.mono --headless --generate-mono-glue modules/mono/glue
python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin \
    --godot-platform linuxbsd --push-nupkgs-local <dir for the nupkgs>
```

`--generate-mono-glue` takes the glue root (`modules/mono/glue`), not the
`Generated` folder inside it. The script needs the .NET 11 SDK. It builds
`GodotSharp`, `Godot.NET.Sdk`, `Godot.SourceGenerators` and `GodotTools`; add
`--werror` to treat warnings as errors in the `GodotSharp` solution (the Iron libraries and the
glue; the SDK and `GodotTools` builds ignore it) and `--no-documentation` to skip the XML docs.
Packages carry the version in `SdkPackageVersions.props` (`4.8.0-rc`). A project
that fails restore with NU1202 reads a stale cached copy of that version: use a
clean `NUGET_PACKAGES` folder or run `dotnet nuget locals global-packages --clear`.
The editor and `iron build` remove such a stale copy themselves: before they restore they compare
each `.nupkg` in the feed restore will use with the cached one and remove the cached id and version
when they differ (the editor only once per session). `iron build` takes the feeds from the project's
`NuGet.Config` and says in `notes` when it does not list the engine feed. It also writes the missing
`NuGet.Config` of a fresh clone or git worktree of a project that ignores it in `.gitignore` (every
project made by Iron): MSBuild resolves `Godot.NET.Sdk` only from the sources of a `NuGet.Config`.
Other projects get the engine feed through `-p:RestoreAdditionalProjectSources` and no new file.

**Package IDs are for Iron's local feed only.** The packages `GodotSharp`, `GodotSharpEditor`, `Godot.NET.Sdk`,
`Godot.SourceGenerators` and `GodotTools.IdeMessaging` use the same IDs as the Godot Foundation's packages on nuget.org.
They exist so that projects, tools and add-ons written for Godot's C# API keep working against the engine's local feed
(`--push-nupkgs-local`). Do not push them to nuget.org (or any public feed) under these IDs: they would collide with, or
pass for, the official packages. Before any public package release, publish under `Iron.`-prefixed IDs and alias the
SDK name. The third-party managed assemblies the editor redistributes carry their own licenses, collected in
`bin/GodotSharp/Tools/licenses` by `build_assemblies.py` (see `THIRD_PARTY_NOTICES.md`).

## Platforms

| Platform | Runtime | Notes |
| --- | --- | --- |
| Windows, macOS, Linux | CoreCLR through `hostfxr` | Verified on Linux. Exported games find the runtime next to the game (self-contained publish) or through `hostfxr`. |
| Android | CoreCLR through `libcoreclr.so` and `coreclr_initialize` | Experimental. arm64, arm32 and x86_64 only, there is no CoreCLR runtime pack for x86. Not run on a device here. |
| iOS | NativeAOT (`iOS.props` sets `PublishAot`), packaged as an xcframework | Experimental, needs macOS and Xcode. The minimum iOS version for the native link is `GodotIosMinVersion` (default 15.0, the same as `platform/ios/detect.py`). Not verified here: compile, link and device runs. |
| Web | none | Not supported. `platform/web/detect.py` does not list `mono` as supported and the export plugin throws "Target platform not yet implemented". A .NET 11 browser-wasm path would need its own runtime host. |

## What C# can reach

The bindings generator writes a C# type for every engine class that is registered with `ClassDB` as core or editor API, is
exposed (not `GDREGISTER_INTERNAL_CLASS` or a runtime class) and is enabled; `misc/iron/smoke/exposure` checks that list
against `ClassDB.GetClassList()`. Classes of the GDExtension API are skipped on purpose: the built-in Box2D and Box3D servers
(`Box2DPhysicsServer2D`, `Box3DPhysicsServer3D` and their direct states) are an extension, so C# reaches their extra features
through the `Box2D` and `Box3D` classes (`GodotSharp/Core/BoxPhysics.cs`) and the settings resources `Box2DWorldSettings`,
`Box3DWorldSettings`, `Box2DBodySleepSettings`, `Box3DBodySleepSettings` and `BoxPhysicsCollisionFilter`. The settings resources
are core API on every platform, so the API hash is the same everywhere; the `Box2D` and `Box3D` wrappers need the adapters (desktop
builds with physics enabled) and return `false` or `0` without them. The 3D renderer is queried through `RenderingServer`
(`GetRendererFeatures`, `ViewportGetRenderInfo`) and the `rendering/three/*` project settings, see `drivers/three/README.md`.

## Tests

Install the .NET 11 SDK first. Run the harnesses from the repository root. The Python runners take
`--engine <binary>`; without it they use `$IRON_ENGINE`, else the newest `bin/iron.*.editor*.mono` (the
shared default is `misc/iron/engine_defaults.py`). The macOS-only packaging and new-project smoke scripts
still need `--engine`.
The console harnesses print a PASS marker. Be careful with arguments: the
`Iron.HotReload.Migration.Tests` and `Iron.HotReload.Compiler.Tests` harnesses take a test
**name filter** as their first argument, not a path, so a path makes them run
0 tests and still pass. Run them without arguments.

| Suite | How to run |
| --- | --- |
| Source generators (xunit; includes user code with C# 14/15 syntax: `field`, extension blocks, partial properties, null-conditional assignment) | `dotnet test modules/mono/editor/Godot.NET.Sdk/Godot.SourceGenerators.Tests` |
| Hot reload | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Tests` (the optional argument is the project root, default `modules/mono/tests/Iron.HotReload.Tests`) |
| Hot reload migration | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Migration.Tests [name filter] [--verbose]` |
| Hot reload compiler | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Compiler.Tests [name filter]`. The `RealProject` suite is skipped unless `IRON_COMPILER_TEST_PROJECT` points at a restored `.csproj`. |
| Hot reload deltas | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Delta.Tests`, which also applies a real delta and then a strict reload (internal switches: `--suite`, `--emit-fixture`) |
| Networking | `dotnet run -c Release --project modules/mono/tests/Iron.Networking.Tests` |
| Delta smoke against the engine | `python3 modules/mono/tests/Iron.HotReload.Delta.Tests/smoke/run_smoke.py --engine bin/<editor binary>.mono` |
| Live hot reload against the engine | `python3 modules/mono/tests/hotreload/run_live.py --engine bin/<editor binary>.mono [--sequence body,error,field]` |
| iOS package restore (any OS, needs network) | `python3 misc/iron/check_ios_dotnet_restore.py` |
| Exposure smoke (every engine class has a C# type, every Iron subsystem is reachable; the windowed run needs `xvfb-run`) | `python3 misc/iron/smoke/exposure/run.py --engine bin/<editor binary>.mono` |
| Native dependency analyzer, export manifest and optimization | `dotnet run -c Release --project misc/iron/native_dependency_tests` (prints four `*_PASS` lines; needs `modules/mono/SdkPackageVersions.props` and `Godot.SourceGenerators/Generated`, both written by the `csharp` assembly build) |
| Reload source, pump and build watcher | `dotnet run -c Release --project modules/mono/tests/hotreload/SourceTests` (prints `ALL PASS`; the Watcher checks start real `dotnet build` processes) |
| Occluder sidedness (renders, needs a display and the `csharp` build next to the binary) | `xvfb-run -a python3 modules/raycast/tests/run_sidedness.py --engine bin/<editor binary>.mono` |
| Physics binding types and the Box2D shape-pair test (prints `IRON_SHAPE_PAIR_PASS`) | `cmake -S misc/iron/physics_tests -B /tmp/iron-physics-tests -DIRON_GODOT_CPP_BUILD=bin/iron-physics/<platform>-<arch>-<precision>/godot-cpp && cmake --build /tmp/iron-physics-tests && ctest --test-dir /tmp/iron-physics-tests --output-on-failure` |
| Missing-assembly handling | `python3 misc/iron/test_missing_mono_assemblies.py --engine bin/<editor binary>.mono` |

The engine's own doctest suite (`bin/<editor binary>.mono --headless --test`)
does not cover the managed code. There is no test project for `GodotTools`.
