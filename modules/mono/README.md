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
| `glue/GodotSharp/` | The managed API: `GodotSharp` (generated bindings are written to `GodotSharp/Generated` by the engine), `GodotSharpEditor`, `GodotPlugins` (assembly load contexts and entry points), `Iron.HotReload*`, `Iron.Networking` and `Iron.Mounting` (also packed into GodotSharp, with the Godot integration in `GodotSharp/Iron/Networking` and `GodotSharp/Iron/Mounting`). |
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
`NuGet.Config` of a fresh clone or git worktree of a project that git ignores (`git check-ignore`, so a `.gitignore` higher up in
the repository counts; without git the project's own `.gitignore`; every project made by Iron): MSBuild resolves `Godot.NET.Sdk` only from the sources of a `NuGet.Config`.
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
| Web | none | Not a platform. The engine has no Web build (no `platform/web`) and there is no .NET runtime for the browser, so a Web export could not run any game logic. |

## What C# can reach

The bindings generator writes a C# type for every engine class that is registered with `ClassDB` as core or editor API, is
exposed (not `GDREGISTER_INTERNAL_CLASS` or a runtime class) and is enabled; `misc/iron/smoke/exposure` checks that list
against `ClassDB.GetClassList()`. Classes of the GDExtension API are skipped on purpose: the built-in Box2D and Box3D servers
(`Box2DPhysicsServer2D`, `Box3DPhysicsServer3D` and their direct states) are an extension, so C# reaches their extra features
through the `Box2D` and `Box3D` classes (`GodotSharp/Core/BoxPhysics.cs`) and the settings resources `Box2DWorldSettings`,
`Box3DWorldSettings`, `Box2DBodySleepSettings`, `Box3DBodySleepSettings` and `BoxPhysicsCollisionFilter`. The settings resources
are core API on every platform, so the API hash is the same everywhere; the `Box2D` and `Box3D` wrappers need the adapters (desktop
builds with physics enabled) and return `false` or `0` without them. The 3D renderer is queried through `RenderingServer`
(`GetRendererFeatures`, `ViewportGetRenderInfo`) and the `rendering/borealis/*` project settings, see `drivers/borealis/README.md`.

## Hot reload: one compiler per project

A project's C# is recompiled on save and applied to the running game, in the editor and in games run from it. This is on by default
(project setting `dotnet/hot_reload/enabled`, default true). `IRON_CSHARP_HOT_RELOAD` overrides the setting both ways: `0` turns it off,
`1` turns it on. Only the editor binary reads the setting; an exported project never hot reloads unless the variable is `1`, and neither do command-line tool runs (the Iron CLI, `--export-*`, `--import`, `--build-solutions`, `--doctool`), which keep stdout for their own output (a game the CLI starts reads the setting again). A project whose `.csproj` is not found (a prebuilt assembly, a project file outside `res://` without `IRON_CSHARP_PROJECT`)
loads the plain way with a warning, and so does a project with a module initializer (below). Settings reach the game through environment variables; the editor lists the ones it derived in
`IRON_CSHARP_SETTINGS_ENV` so a game it starts recomputes them from its own settings (a change in the Build menu applies to the next run). Only one process compiles a project:

- The editor owns the persistent compiler. When it runs the game (a debugger session), it sends every update (a metadata delta or a new generation
  directory) to the game as `iron_hotreload:*` debugger messages (`Iron.HotReload/Source/SharedReload.cs`, `ReloadHub` in the editor, `FollowerReloadSource` in
  the game). The game applies what it receives and never compiles.
- Several running games each follow the same compiler. A game that connects late (or lost a message) is sent the newest complete generation and the deltas
  made since; a delta that arrives out of order triggers a resync. A game that cannot apply a delta asks the editor for one complete assembly.
- The compiler builds the project once at start-up (warm-up, diagnostics, the `ZHR0001` generator check) and delivers nothing: a game nobody edits is never
  swapped. The game runs the build it started from, and a delta needs the compiler's own image as its baseline, so the first real change is a complete
  assembly (a swap, whatever the edit; `CompileGroup.StructuralOnNextChange`, which starts no compile by itself) and every change after it is a delta where
  possible. The same holds for the editor's compiler and the games that follow it. A first change that fails to compile keeps this pending. The log line
  `C# hot reload: in-process compiler ready` marks the end of the start-up build.
- A compile error is reported once, by the editor. The game keeps running its last good code.
- A game started without an editor, or whose editor does not answer within 10 s, keeps its own compiler (`.build.lock` still serialises such builds).
- Every compilation logs `C# hot reload: compiled <kind> [pid N]`; a game that follows prints `following the editor's compiler ... this process does not compile`.

### A module initializer turns hot reload off

A module initializer (a `[ModuleInitializer]` method, which gives `<Module>` a `.cctor`; one can also come from a source generator or a package) would run while
a reload generation is only staged and could touch live state, so hot reload does not load such an assembly. The game still starts: it loads the normal way, hot
reload is off for the session (the editor's builds, the games it runs and the assembly reload of the editor all follow; `IRON_CSHARP_HOT_RELOAD_DECLINED=1` carries it
to the native side and to those games), and one warning names the assembly and the fix: remove the initializer, or turn `dotnet/hot_reload/enabled` off for the project.
A reload that adds an initializer to an assembly that was loaded through hot reload is rejected with the same message (`ModuleInitializerException`) and the running
generation keeps running; the next save without the initializer applies. `Iron.HotReload.Tests` (`ModuleInitializer`) covers the load and the rejection, `run_live.py`
covers the fallback in a real game (`--module-initializer`).

### What a reload tells you

Like s&box's `hotload_log`, a reload that migrates live objects says what it could not keep: a removed field, a field whose type changed,
a dictionary entry dropped because its key came from a removed type, and types that were slow or large to migrate (candidates for
`[SkipHotload]`). The project setting `dotnet/hot_reload/log_level` (`off`, `warnings` which is the default, `verbose`; the environment variable
`IRON_CSHARP_HOT_RELOAD_LOG` overrides it) picks how much. `warnings` shows warnings, errors and slow types; `verbose` adds informational entries and a
summary line. The game prints each note after the `C# hot reload Applied:` line (`push_warning` for warnings, `push_error` for errors). The notes also travel in the
status message to the editor (`ReloadReport.MigrationNotes`, one more field at the end of `iron_hotreload:status`), which lists them in the MSBuild panel's
problems next to compile diagnostics and in the reload status tooltip. A delta changes no objects and has no notes.

### Edit and Continue additions and assets

- **Lambdas, closures and generics in a delta.** A body edit that adds a lambda, a closure or a state machine adds members to the module, and a
  save that adds anything is a structural build (a new assembly and a swap): CoreCLR on .NET 11 crashes with an AccessViolation once code that a delta
  changed has run and a delta adds members, and no narrower rule held. Random edit sequences (`Iron.HotReload.Compiler.Tests`, `DeltaAddsAreRefused`) crashed it
  for a lambda added after an earlier delta, after an edit of another member or of a lambda in the type's shared `<>c` class, replaced by another in the same member,
  added back after a removal, and a static lambda added to code that had only run; editing, removing and renaming bodies never did. Edits that only change
  bodies stay deltas. The applier refuses the same deltas: `DeltaAdditions` (one file, linked into `Iron.HotReload.Compiler`) is the one definition of what a delta
  log may not contain (a new type, method or field row, and any `AddMethod`/`AddField`/`AddParameter`/... operation), so a delta that is refused here is refused
  there, whoever made it, and the game swaps. A lambda that is replaced or added back without adding a row cannot be told from a body edit in the metadata; only the
  compiler can refuse that one, from the source, and does. `Iron.HotReload.Delta.Tests` makes its deltas with the compiler's own `ModuleState` and checks that
  the ones the compiler refuses to make are refused by the applier when Roslyn makes them anyway. The capabilities a delta needs travel with it
  (`ReloadDelta.RequiredCapabilities`, also over the debugger channel) and the applier in the game refuses with `MissingCapability` what its runtime cannot do.
  Generic methods and members of generic types are patched in place when the runtime reports `GenericUpdateMethod` (CoreCLR does) and refused (`Generic`)
  otherwise. While a debugger is attached every save stays a swap, because the debugger may be doing Edit and Continue itself; the log says why once
  (`IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER=allow` applies deltas anyway).
- **Assets in a game the editor runs.** The editor tells the game which `res://` files changed and the game reloads those it has loaded, in place
  (`Resource::reload_from_file`, the `scene:reload_cached_files` debugger message that Godot's live editing already used for reimports): the same object keeps
  its identity, so every reference sees the new data. Three things send paths: a reimport (textures, meshes, audio, anything with an importer), the editor
  saving a resource or scene (`EditorNode::_resource_saved`, which covers the inspector, the scene editor and `ResourceSaver.Save` in a tool script), and the editor
  finding a loaded file changed on disk (`resources_reload`). A resource the game has not loaded is skipped. A reloaded `PackedScene` instantiates its new
  content, but scenes already instanced are not re-instanced. Scripts are not reloaded this way (C# code has the hot reload above). A game started without
  the editor does not reload assets; Panorama has its own reload.

### Projects the game references, embedded resources and the compile cache

The in-process compiler compiles more than the game's own project (`Iron.HotReload.Compiler/CompileGroup.cs`, ported in design from s&box's
`CompileGroup`):

- **Referenced projects.** The `ProjectReference` graph of the game is evaluated once (`dotnet msbuild`, one evaluation per project) and every C# project whose
  assembly the referencing project consumes (sibling class libraries, add-ons) gets its own incremental compiler, built in dependency order. The compiled
  image of a library stands in for its `.dll` when a dependent compiles, so a change in a library is type-checked against everything that uses it, a new
  member in a library rebuilds the projects above it, and a body edit in a library is a delta for that library alone. One file watcher covers every project.
  A save that needs a new assembly swaps in the assemblies of all changed projects together; a project whose deltas only live in the running process is
  emitted again so the swap cannot lose them. If a project fails, the projects that depend on it wait and nothing is delivered; what the others compiled in the
  meantime arrives with the next good save. Adding or removing a `ProjectReference` while the game runs is reported (restart the game): the graph is read once.
  The startup line says how many projects the compiler has (`...; N project(s))`).
- **Embedded resources.** `EmbeddedResource` items (a `.resx` as the `.resources` file MSBuild makes from it, `LogicalName` honoured, culture-specific
  satellite resources left out) are embedded as manifest resources, so `GetManifestResourceStream` and `ResourceManager` work in a compiled image exactly as in a
  `dotnet build` one. Changing a resource file is a complete build (never a delta); a resource file that is gone is an error (`ZHR0003`). A source file that exists but cannot be read fails the compile (`ZHR0005`) instead of building without it
  (s&box 81484367). The files of a failed compile stay pending until one succeeds, so a file left in error is read again even when the next save names others.
  A project that lists analyzers but loads no generator because their files are missing reports `ZHR0001`, and the editor then builds with `dotnet build`.
- **Compile cache.** A structural compile is kept under `<project>/.godot/mono/hotreload-cache` as one checksummed file, found only by a SHA-256 of every input:
  the sources, the metadata of every reference (and the compiled image of a referenced project), the compilation options, the analyzers and the generators
  that loaded, analyzer config and additional files, embedded resources and the compiler build. An unchanged project therefore starts without running
  generators or the emitter: the image and the generated sources are read back and the compilation that deltas need is rebuilt from them (a Godot test project's first compile went from about 3.5 s to 0.7 s; MSBuild is still evaluated). Anything else, including a damaged file, is a miss. A compile in which a generator
  failed is not stored. The cache holds at most 256 MB (`CompilerOptions.CacheLimitBytes`), least recently used entries go first. Only structural compiles are stored,
  so a start after body-only edits compiles once.

## Mounts

Mounts make the content of games the player owns usable in your game, the way s&box does it: a mount finds a game on
disk and exposes its files as resources under `mount://<ident>/<path>`. The library is `Iron.Mounting` (engine
independent, ported from s&box's `Sandbox.Mounting`, see `THIRD_PARTY_NOTICES.md`); the Godot integration is
`Mounts` in `GodotSharp/Iron/Mounting`. There is no Steam client: a mount finds its game through the path in `mounts.json`
or the install manifests of Steam, GOG and Epic (see Finding installed games), and `SteamAppId` is data only (store link, art URLs).

### Writing a mount

Subclass `BaseGameMount` in the game assembly or an add-on assembly that references `Iron.Mounting` (they are found
automatically; the class needs a public parameterless constructor):

```csharp
using Iron.Mounting;

public sealed class RustMount : BaseGameMount
{
    private MountFileSystem? _files;

    public override string Ident => "rust";                  // lowercase, unique: mount://rust/...
    public override string Title => "Rust";
    public override long? SteamAppId => 252490;              // data only, optional

    protected override void Initialize(InitializeContext context)
    {
        // Runs when the mount is found, in parallel with other mounts. Detect the game; do not index yet.
        _files = context.GetFileSystem(SteamAppId!.Value);   // from mounts.json "path", else the Steam install manifests
        IsInstalled = _files is not null;
    }

    protected override async Task Mount(MountContext context)
    {
        // Runs on first use of the mount, possibly on a worker thread. Register every resource, then report success.
        foreach (var file in _files!.FindFile("textures", "*.png", recursive: true))
            context.Add(ResourceType.Texture, file, new FileLoader(_files, file));
        IsMounted = true;
    }

    protected override void Shutdown() => _files = null;     // when disabled, refreshed or after a failed Mount
}

internal sealed class FileLoader(MountFileSystem files, string path) : MountResourceLoader
{
    protected override object? Load() => files.ReadAllBytes(path);   // bytes, an Image, or a Godot Resource
}
```

`Initialize` detects the game and sets `IsInstalled`. Enabling a mount is cheap: its `Mount` runs on first use
(`Resources`, `GetByPath`, `GetAll`, `RootFolder`, `PrepareAsync()`), and every caller waits for that one indexing.
If `Mount` throws or returns without setting `IsMounted = true`, the mount ends in `MountState.Failed` (`State`,
`Errors` say why), `Shutdown` runs, and enabling it again retries. `MountResourceLoader.ResolveChild` lets a resource
offer resources derived from it (the clips of a model) without listing them while mounting. `MountResourceLoader` is
s&box's `ResourceLoader`, renamed because Godot has a `ResourceLoader`.

### Paths and resources

`mount://<ident>/<path>` works with `ResourceLoader`, `GD.Load` and in scenes. Idents and paths ignore case; use `/`.

What a loader returns (`MountResourceLoader.Load`) is turned into a Godot resource by what the file is
(`ResourceType`), so `ResourceLoader.Load("mount://...")` gives something usable in a scene:

| What the loader returns | What `ResourceLoader.Load` gives |
| --- | --- |
| A `Resource` the mount built (a `Mesh`, a `Material`, a `PackedScene`, ...) | That resource |
| An `Image`, or bytes of a `ResourceType.Texture` file: PNG, JPEG, WebP, BMP, TGA, KTX (if the build has it), SVG, DDS | `ImageTexture` |
| DDS: BC1 to BC7 (block compressed formats stay compressed, with the mip chain when the file has all of it), BGRA/RGBA/BGR/RGB565/alpha/luminance and half and full float formats | `ImageTexture` (`MountTextureLoader`, header reader `DdsFile`) |
| Bytes of a `ResourceType.Sound` file: WAV, Ogg Vorbis, MP3 | `AudioStreamWav`, `AudioStreamOggVorbis` or `AudioStreamMP3` |
| Bytes of a `ResourceType.Model`, `Scene` or `PrefabFile` file: GLB, self contained glTF (data URIs), Wavefront OBJ with its MTL | `PackedScene` (glTF by Godot's `GltfDocument` from memory; OBJ by `ObjModelReader`, one surface per material, `map_Kd` textures resolved next to the model) |
| `MountModelData`: raw geometry, the surfaces with vertices, normals, UVs, colors, indices and a `MountMaterialData` each (s&box mounts do the same with `Model.Builder`) | `PackedScene` with a `MeshInstance3D` holding an `ArrayMesh` (`MountMeshBuilder.ToMesh` gives the mesh itself) |
| `MountSkeletonData`, `MountAnimationData`, `MountAnimationGraphData` (loaders of `AnimationSkeleton`, `AnimationClip`, `AnimationGraph`) | A `PackedScene` whose root is a `Skeleton3D`, an `Animation`, an `AnimationNodeStateMachine` (see "Rich models and animation") |
| JSON text or UTF-8 bytes of a `ResourceType.GameResource` (an object or array) | A plain `Resource` with the parsed JSON in `get_meta("data")` (`Dictionary` or `Array`; numbers are `int` when whole) and `get_meta("mount_path")`. Strings such as `"mount://rust/items/axe.json"` stay strings: load them with `ResourceLoader`. A game resource that is not JSON keeps the `bytes` or `text` metadata |
| A `Node` tree | `PackedScene` (the nodes are packed with `PrefabBuilder` and freed) |
| `MountMaterialData` | `StandardMaterial3D` |
| A `string`, or any other bytes | A plain `Resource` with the data in its metadata: `get_meta("text")` or `get_meta("bytes")`, and `get_meta("mount_path")` |

`ResourceLoader.GetResourceType` says `Texture2D`, `AudioStream`, `PackedScene` (models, scenes, prefabs, skeletons), `Material`,
`Animation`, `AnimationNodeStateMachine` or `Resource`. A glTF that names external `.bin` or image files cannot be read, because a mount is not a directory Godot can open:
use a GLB or embed them. An OBJ keeps its axes (both are Y up); its triangle winding and texture v are converted to Godot's.

Scenes and prefabs are made in code, as in s&box: derive `MountSceneLoader<TMount>` and return the root of the nodes from
`BuildScene()` (`Title`, `GetThumbnail()` and `OnSceneUnloaded()` are there as in `SceneLoader<T>`), or build a prefab with
`new PrefabBuilder().WithName("props/crate.prefab").WithMetadata("Title", "Crate").Create(root)` and return it;
`PrefabBuilder.GetMetadata(prefab, "Title")` reads the metadata back.
A loader runs on the thread pool, but packing a scene needs the main thread (it talks to the rendering server), so `Create` called there hands the packing to the main thread, which `ResourceLoader.Load` services while it waits.

`Mounts.Load` returns the same resource for the same mount resource while it is alive (one per loader), as s&box does, so bytes-based textures, sounds and models are not rebuilt per call. A `ResourceLoader` threaded request that finishes after its mount was disabled or refreshed fails instead of being cached under a path that no longer resolves. The main thread services loader work only while it is inside `Mounts.Load` or `ResourceLoader.Load`; code that loads scene mounts on thread-pool tasks while the main thread blocks in `Task.Wait` (anything that needs the rendering server, such as `PackedScene.Pack`, needs the main thread) cannot make progress, so await such loads or load them with `ResourceLoader.LoadThreadedRequest`.

Without going through the engine: `Mounts.Exists(path)`, `Mounts.Load(path, out error)`, `Mounts.ReadAllBytes(path)`,
`ReadAllBytesAsync`, `ReadAllText`, `Mounts.GetLoader(path)`, `Mounts.GetMetadata(path)` (name, title, type, flags; `MountResourceInfo`). A path of a mount that is not enabled does not exist.

### Rich models and animation

`MountModelData` can carry more than surfaces; `MountMeshBuilder.ToNode` (what `ResourceLoader` uses) builds it into one
`MeshInstance3D` named after the model with these children:

- `Skeleton` (`Skeleton3D`) when `Skeleton` is set. `MountSkeletonData` lists `MountBoneData` (name, parent index, rest position,
  rotation quaternion and scale, parents first). A surface's `Bones` (four bone indices per vertex) and `Weights` (four weights) skin
  the mesh; the mesh instance gets the skeleton path and a `Skin` made from the rest pose.
- `Collision` (`StaticBody3D`) when `Collision` is set: `MountCollisionShape.Box`, `ConvexHull` and `TriangleMesh`, each a
  `CollisionShape3D`, with a `PhysicsMaterial` from `Friction` and `Bounce`. It is left out when the loader's `Flags` has
  `ResourceFlags.Effect` (an effect is not solid, as in s&box).
- `Lod1`, `Lod2`, ... (`MeshInstance3D`) for `Lods`: each level has its surfaces and the `Distance` it takes over from the level before.
  Godot's visibility ranges switch them (`VisibilityRangeBegin`/`End`), so no renderer support for mesh LODs is needed.
- `AnimationPlayer` with the model's `Animations` in its default library.  Clip names must be unique and free of `/ : , [`. Tracks name a bone and a property (`MountTrackKind` position,
  rotation or scale) and are addressed as `Skeleton:bone`, so a clip from any mount resource works on any model built this way.

`MountMaterialData` also has `NormalTexture` (green up, with `NormalScale`; the builder computes tangents, so the surface needs UVs),
`RoughnessTexture`, `MetallicTexture` and `AmbientOcclusionTexture` (each the red channel; unpack ORM images in the mount),
`EmissionTexture`, `EmissionColor` and `EmissionEnergy`. Texture paths resolve like `AlbedoTexture`.

Standalone resources: a loader of `ResourceType.AnimationSkeleton` returns `MountSkeletonData` (scene with a `Skeleton3D`),
`AnimationClip` returns `MountAnimationData` (an `Animation`), `AnimationGraph` returns `MountAnimationGraphData` (states that play named
clips, transitions with a cross fade; an `AnimationNodeStateMachine` for an `AnimationTree`). `MountAnimationBuilder` gives the same
conversions, plus `ToLibrary` for an `AnimationLibrary`. s&box's graph format is the mount's business; only what a state machine can
express is carried. GameResource references are not fixed up: values stay as the mount wrote them.
Tests: `misc/iron/test_mounts.py` (`skinned-*`, `pbr-*`, `animation-*`, `game-resource*`) and `RichModelTests`.

### Flags and tags

`MountResourceLoader.Flags` (`DeveloperOnly`, `NeverRagdoll`, `Effect`) and `Tags` are read by `MountResourceQuery`, which lists a mount's
resources: `Text` words must all match the path, title or a tag, `tag:name` and `flag:name` words match exactly (one flag name; `none`, numbers and lists match nothing), `Type` restricts the kind,
and developer-only resources are left out unless `IncludeDeveloperOnly` is set (as s&box's browsers hide them). `Mounts.Find(ident, query)`
and `BaseGameMount.Find(query)` run it; `MountResourceInfo` carries `Flags` and `Tags`. The Mounts dock filter field takes the same words, has a
Developer check box, and shows flags and tags in the row tooltip. `Effect` also decides whether a built model gets collision. `NeverRagdoll`
is only reported: nothing in the engine builds ragdolls from mounts. Tests: `QueryTests`, and `dock-*` checks in `test_mounts_editor.py`.

### Enabling mounts and `mounts.json`

A mount is mounted when it is installed and enabled. Enabled means, in order: the player's choice in
`user://mounts.json`, then the project setting `mounts/enabled` (a `PackedStringArray` of idents), then
`mounts/enable_installed_by_default` (`bool`, off by default; on makes every installed mount enabled, as in s&box).

```json
{
  "mounts": {
    "rust": { "enabled": true, "path": "/games/rust" },
    "hl2": { "enabled": false }
  }
}
```

`enabled` is absent when the player has not chosen. `path` is the install directory given to the mount through
`InitializeContext.GetFileSystem()`; it wins over every store. Entries of mounts that are not loaded are kept.
`Mounts.SetEnabled(ident, bool)` and `Mounts.SetPath(ident, path)` apply a choice and save the file; a file that cannot
be parsed is logged and ignored until something is saved over it.

### The player's menu

`MountsMenu.Create()` (`Iron/Mounting/MountsMenu.cs`) returns a small `Control` to put in your own settings screen: one row per mount
with a check box (**enabled**), the **status** and a field for the **install path**. Choices go through `Mounts.SetEnabled` and
`Mounts.SetPath`, so they are saved in `user://mounts.json`. The rows follow the mounts (an assembly that loads, a game that is
found, a mount enabled in code) for as long as the control is in the tree. The install path is trimmed before it is saved. `Mounts.GetStatus(ident)` is the same status without the UI: `MountStatus.NotInstalled`,
`Installed`, `Mounting` (indexing is running right now), `Mounted` (enabled; it is indexed on first use) or `Failed` (the row's tooltip lists `BaseGameMount.Errors`), and `Mounts.GetPath(ident)` is the path the
player gave. Tests: `misc/iron/test_mounts.py` (`menu-*`).

### Finding installed games

A mount author never asks for a path: `context.GetFileSystem(appId)` (Steam), `context.GetFileSystem(InstallStore.Gog, "1207658924")`
and `context.GetFileSystem(InstallStore.Epic, "AppName")` answer with a read-only filesystem rooted at the install, or null.
The `path` of the mount's `mounts.json` entry always wins; otherwise `MountHost.InstallLocator` is asked, which the Godot
integration sets to `InstallLocators.Create()`: Steam, then GOG, then Epic, reading only the files the stores leave on disk (no
store client or API):

- **Steam**: every library in `steamapps/libraryfolders.vdf` (both file formats) of the Steam directory, found as the Steam
  client finds it: Linux (native `~/.local/share/Steam` and `~/.steam/steam`, Flatpak, Snap), macOS (`~/Library/Application
  Support/Steam`), Windows (the registry's `SteamPath`, `Program Files (x86)\Steam`, `Program Files\Steam`). The game is
  `steamapps/common/<installdir>` of `steamapps/appmanifest_<appid>.acf`. The VDF reader (`Vdf`) is tolerant.
- **GOG**: the folder that holds `goggame-<id>.info`, one level below GOG Galaxy's `Games` folder, `GOG Games` and Heroic's
  `Games/Heroic`, and on Windows the installer's registry key. GOG Galaxy's own database is not read.
- **Epic**: the launcher's `*.item` manifests (`AppName` or `CatalogItemId` is the app id) on Windows and macOS, and legendary's
  and Heroic's `installed.json` on Linux.

`InstallLocators.Create(new InstallEnvironment(...))` builds the locators for another machine layout, which is how the tests
use fake library trees. Set `host.InstallLocator` yourself to replace them.

### Drop-in mounts

A third-party mount does not have to be referenced by the game. Put its package, one folder per mount, in a `mounts/` folder:

```
mounts/rust-extras/RustExtras.dll    the assembly that declares the mount (it references Iron.Mounting) and its dependencies
mounts/rust-extras/thumbs/...        content of the mount: thumbs/ and ThirdPartyNotices.txt are its ProjectFileSystem
```

`Mounts.DropInDirectories` lists where Iron looks, if they exist: `mounts/` in the project folder, next to the executable, and
`user://mounts` in the user data folder. At startup every assembly in them that references `Iron.Mounting` is loaded in a load
context of its own (`MountHost.LoadDropIns`; other files are dependencies and are found beside it, anything the process has loaded
already, such as Iron.Mounting, is shared) and its mounts follow the rules of the built-in ones: the same idents, `mounts.json`,
`mounts/enabled` and `enable_installed_by_default`. A mount finds its folder as `ProjectFileSystem`. If two packages hold an assembly of the same name (the same package in two of the folders, or two mods with one assembly name), the first in folder order is loaded and the other is skipped with an error in the log. The same holds for any other registration of a second mount with an ident that exists: only a hot reload of the mount's own assembly (a copy of the same name in another collectible load context) replaces it, anything else is refused with an error naming both assemblies. A drop-in assembly stays
loaded until the process ends and a package added later is picked up by the next start.

### Command line

A game or dedicated server launch line controls mounts with engine flags (`=` is needed, a bare word would be taken for a scene):
`--mount=rust,hl2` mounts them for this run before the main scene is ready, `--unmount=rust` unmounts, `--mounts-save` with
either remembers the choice in `mounts.json`, `--mounts-list` prints the mounts as one `IRON_MOUNTS {json}` line and quits, and
`--mounts-thumbs=rust [--mounts-thumbs-out=dir]` writes the thumbnails of a mount (s&box's `mount`, `unmount` and
`mount_generatethumbs`) and quits. `MountCommandLine` parses them. The Iron CLI runs a child engine with them:
`iron mounts list`, `iron mounts mount <ident>...`, `iron mounts unmount <ident>...` (both remembered in `mounts.json`) and
`iron mounts thumbs <ident> [--out dir]` (drawing models needs a display, so use `xvfb-run -a` on a headless machine). The
project must be built.

### The API

`Mounts` (static, starts itself when the game assembly loads; `Mounts.Install()` starts it earlier): `Host`, `All`,
`GetInfo()` (`MountInfo`: ident, title, available, mounted, state), `Get(ident)`, `IsEnabled`, `SetEnabled` (the player's choice, saved),
`SetMounted(ident, bool)` (for the session only, s&box's `SetMountState` without saving), `MountAsync(ident)` (enable for this run and wait
for the index, s&box's `Directory.Mount`), `SetPath`, `Refresh`, `Reload()`, `StateChanged`, `MountsChanged`, `AddListener(IMountEvents)`,
and the resource calls above. `MountUtility` has `IsMountPath`, `TryParse` and `FindLoader`. `MountHost` is the engine-independent core (register assemblies, settings, policy), what
the tests drive. `BaseGameMount` members for UI: `Ident`, `Title`, `IsInstalled`, `IsMounted`, `State`, `Errors`,
`SteamAppId`, `StoreUrl`, `CapsuleUrl`, `PortraitUrl`, `HeroUrl`, `LogoUrl`, `Resources`, `RootFolder` (a tree of
`ResourceFolder`), `GetAll(ResourceType)`, `PrepareAsync()`.

Mounts are discovered in every loaded assembly that references `Iron.Mounting`, including ones loaded later. When the
game assembly reloads (editor, hot reload), its mounts are shut down and registered again, and the ones that were
enabled come back enabled with their settings. The `ResourceFormatLoader` for `mount://` is `GodotPlugins.MountResourceFormatLoader`: it
cannot live in `GodotSharp.dll` because Godot does not attach a script to a subclass of an engine class that is
declared in that assembly. Iron.Mounting is shared between the engine and the game load context (as is Iron.Networking), so
`BaseGameMount` is one type on both sides.

`mounts.json` also reads the shapes of s&box's `config/mounts.json`, so a file can be copied over: an object by ident with
`Enabled` and `Path`, and the older list of idents (all enabled). It is written in the shape above.

### Disabled mounts and the resource cache

`ResourceLoader` keeps a loaded resource by its path for as long as someone holds it. s&box destroys what a mount loaded when
the mount is disabled, refreshed or removed; Iron does the equivalent: the resources a mount made (the `ImageTexture`, the
`PackedScene`, the stream) are taken out of `ResourceLoader`'s cache when the mount shuts down (their `resource_path` becomes
empty). References that are held stay valid, they are reference counted, so a scene that is running keeps working. Loading the
path again builds a new resource when the mount is enabled and fails when it is not, and `ResourceLoader.Exists` says false.
A mount whose game assembly is replaced by a hot reload is shut down too, so nothing of the old assembly is served from the cache.
`MountSceneLoader` also calls `OnSceneUnloaded()` then, `PrefabBuilder.Destroy(scene)` does the eviction by hand.

### Games the player does not own

A scene that refers to `mount://ident/...` should still load for a player who does not have the game. When the mount is not
installed, not enabled or failed to mount, `ResourceLoader.Load` gives a placeholder and logs one warning that names the mount (once
until it is enabled), instead of failing the scene: a magenta and black checkerboard texture (and a material showing it, for
`.vmat` and `.material`), a scene holding an empty mesh (models, scenes, prefabs, skeletons), silent audio, an empty animation, or
a plain `Resource` for any other extension. The kind is chosen from the file extension, as the mount that would know the type is
not there. Placeholders carry the ident in the `missing_mount` metadata and take `ResourceLoader.Exists` to false as before. Enabling
the mount takes them out of `ResourceLoader`'s cache (their `resource_path` is emptied), so the next load builds the real resource.
A file that is not in an enabled mount still fails, and `Mounts.Load` never returns a placeholder (`Mounts.LoadOrFallback` does).
The project setting `mounts/missing_fallback` (default on) turns the placeholders off, so loads of these paths fail again.
Tests: `misc/iron/test_mounts.py` (`fallback-*`, and one warning per mount).

### Mounts in a networked game

Mounted files are never sent to clients: they belong to another game, and a client that owns it already has them (s&box commit
71829bf4 does the same, a snapshot names the mounted file and the receiver reads it from its own mounts). Instead the host tells
joining clients which mounts it uses, with its version of each. The host publishes the `$mounts` table (ident to
`BaseGameMount.ContentVersion`): the mounts its current scene refers to (found from the `mount://` dependencies of the scene and the
scenes and resources it includes) plus the ones the game adds with `NetworkMounts.Require("ident")`, for resources it loads from code.
It is read again for each joining client and survives host migration.

A joining client checks the table before it loads the host's scene. A mount that is installed is enabled for the session
(`Mounts.SetMounted`, the player's `mounts.json` is left alone). The others are listed in `NetworkMounts.Missing` as `MissingMount`
(ident, host version, local version, reason `NotInstalled`, `FailedToMount` or `VersionMismatch`), one warning names them, and
`NetworkMounts.Decide` is asked: return `false` to leave the game (the disconnect reason names the mounts), `true` or leave it
unset to continue; a client that continues loads the scene with the placeholders above. The engine side is `INetworkMounts`,
implemented by `GodotNetworkWorld`; a world without it treats every mount as not installed. Only the join is checked, not mounts
the host adds later. Tests: `Iron.Networking.Tests` (`MountTests.cs`) and `python3 misc/iron/test_networking.py --suite mounts`
(a host with a game mount and clients that have it, lack it and refuse).

### The editor dock

The editor has a **Mounts** dock (`GodotTools/Mounting/MountsDock.cs`, next to the MSBuild panel; the dock is where s&box's `MountAsset`
and `EditorUtility.Mounting` live). It lists every mount found in the project and its add-ons with whether the game is installed, mounting,
mounted or failed; **Enabled** is the player's choice (`user://mounts.json`, for every project) and **Project** adds the mount to the `mounts/enabled` project
setting (saved with the project, so the game requires it; the missing and not installed ones are warned about at startup, as s&box does).
**Install Path...** sets where the game is installed (`mounts.json` `path`) and **Refresh** detects the game and indexes it again. Select a mount to browse its
resources as a folder tree, or filter by name and type; **Instantiate** (or a double click, or dragging) adds the selected scene or model
to the edited scene as an instance of its `mount://` path, **Inspect** loads the resource into the inspector and **Copy Path** copies the path.
Dragging carries the paths in the format the FileSystem dock uses, so the scene tree and the viewports take them where they take files.

**Open as Scene** asks for a `.tscn` in the project, saves a copy of the selected mounted scene or model there and opens it, so it can be
edited (a mount's scene has no file to open). The copy is a scene of its own, not an instance; textures and materials it uses stay
`mount://` references. Mounted resources are also offered by **Quick Open** and by the **Quick Load** of resource properties (a texture
property lists the mounted textures), for the mounts that are already indexed (`MountState.Ready`; opening a dialog never indexes a mount, so
one that is enabled and not used yet shows up after something used it). The editor's own File menu Quick Open, Quick Open Scene and
Instantiate dialogs do not list them (they open project files). `EditorInterface.AddQuickOpenSource(callable)` is the hook
(it returns path-to-class names for the dialog's base types; the paths load through `ResourceLoader` and are not kept in the history).
Tests: `misc/iron/test_mounts_editor.py` (`quick-open-*`, `open-*`).

### Thumbnails and third-party notices

`MountUtility.GetPreviewTexture(path)` (or `GetPreviewTexture(loader)`) returns a 256x256 RGBA8 `ImageTexture` at once: a transparent
placeholder that is updated in place when the picture is ready (`MountUtility.PreviewReady` fires; `GetPreviewTextureAsync`
awaits it, `PeekPreviewTexture` never starts work, `GetPreviewSource` says where it came from). `MountResourceInfo.GetThumbnail()`
is the same for a listed resource. The source, in order: the loader's `IThumbnailProvider`, a thumbnail the mount ships, the
disk cache, then generation. Textures are decoded and fitted onto a transparent square; models, scenes and prefabs are rendered
by a `SubViewport` with its own `World3D` (camera framed on the bounds, one light). That needs a display server that can draw:
in a headless editor `MountUtility.CanPreview` is false for them, nothing is rendered and the dock shows the resource type
icon. Textures and shipped thumbnails work headless. Generation runs two at a time. `misc/iron/test_mounts_render.py` draws them with a real renderer under `xvfb-run`.

A mount ships thumbnails in `BaseGameMount.ThumbsFileSystem`, by default `res://mounts/<ident>/thumbs/<resource path>.png`
(`ProjectFileSystem` is `res://mounts/<ident>`); a mount can set either in `Initialize`. The disk cache is
`<editor cache dir>/mounts/thumbs` (`MountUtility.ThumbnailCacheDirectory`, set by the editor; unset means memory only), keyed by
a hash of mount ident, path, content version and the generator version. The content version is the loader's or the mount's
`ContentVersion` when given, else a digest of the loaded content (bytes, text, model data and material data), so a changed file is a
new entry. Content with no data to hash (a node tree, a scene, a loaded engine object) has no version: such a thumbnail is made
again in each run and is not kept on disk, unless the mount or loader sets `ContentVersion`. The cache keeps at most 4096 files,
the least recently used go first. A thumbnail that failed is tried again by a request after 30 seconds; drawing a model waits for the editor to draw
(at most 10 seconds of frames, a frame that blocked in the first Borealis draw counts one second) and then draws again until Borealis
reports no shader or pipeline compiling (`Iron.Rendering.Renderer3DStatus.ShadersPending`, set by the Borealis host), so a stand-in
picture is never kept; after 120 seconds of compiling, or with an editor that does not draw (a minimized window), it makes none.
`MountUtility.GenerateThumbs(ident, directory, types...)` and `GenerateThumb(path, directory)` write the PNGs for a mount to
ship; `ClearThumbnailCache()` empties both caches. The editor registers an `EditorResourcePreviewGenerator` for loaded
`mount://` resources; it does not generate from a path (the editor caches those by file modification time, which a `mount://`
path does not have). The editor's preview thread does not run in a headless editor.

`BaseGameMount.ThirdPartyNotices` (virtual; by default the text of `res://mounts/<ident>/ThirdPartyNotices.txt` when the file
exists) is s&box's `Directory.GetThirdPartyNotices`; `Mounts.GetThirdPartyNotices(ident)` returns it. The dock lists thumbnails
beside resources and in drag previews, shows the selected resource's picture, and a **Third-Party Notices...** button when the
mount has notices.

## Hot reload from game code

Game types take part in a reload without registering anything with the host (the persistent host registrations refuse types of a reloadable assembly):

- `IHotloadManaged` (`Destroyed`, `Created`, `Persisted`, `Failed`, as in s&box) works for every object the migration touches, Godot nodes and resources included. `Destroyed` runs while the replacement is prepared (the old object must not change), the others after the reload committed. `Persisted` runs once for an object that stays as it is: a `GodotObject` root of a persistent assembly, anything a host adapter keeps. A plain object of a persistent type that is reached is rejected, as before. If a reload is rejected after `Destroyed` ran on live objects, they get no `Created`/`Persisted`/`Failed` (the old objects stay in use).
- A static, parameterless method marked `[BeforeReload]` runs on the engine thread before the reload pauses managed work (stop worker threads, flush state). A method marked `[ReloadFailed]` runs after a reload that already ran the before hooks and did not swap (no safe point, rejected and rolled back), to restart what the before hook stopped; it does not run when the reload faulted and the process must restart. Both are searched in the outgoing generation on every reload and never stored, so they cannot keep it alive. A reload that waits for a safe point is retried, so a before/failed pair can repeat: write hooks to be idempotent. A hook that throws is reported and does not stop the reload. Delta saves (Edit and Continue) run no hooks.

Tests: `Iron.HotReload.Tests` (hook order and failure), `Iron.HotReload.Migration.Tests` (`IHotloadManaged` through an adapter), and `run_live.py` (a `Node3D` implementing `IHotloadManaged` in a real swap).

## Hot reload and generated metadata

Edit and Continue deltas (method-body edits) skip the source generators. Two generators read method bodies, so their output describes the last full build once a delta ran:

- `NativeDependenciesGenerator` (`Iron.NativeDependencies.*` assembly metadata). Export and the build-profile detection call `CollectNativeDependencies`, which always runs a full `ExportRelease` MSBuild build of the sources on disk and reads that assembly; deltas never reach it. Code that reads a loaded assembly must use `Iron.HotReload.GeneratedMetadata.ReadNativeDependencies`, which flags the list as a lower bound (`IsLowerBound`, `IsComplete` false) once a delta was applied. The in-process compiler skips this generator, so its images carry no manifest at all, which `NativeDependencyManifest` already reads as unresolved.
- `ReloadMetadataGenerator` (`ReloadLambdaOwner`, `ReloadStateMachineLayout`). A strict reload does not trust them for a method a delta patched (`DeltaPatches.IsPatched`). The compiler service re-runs body-reading generators in the first structural compile after deltas, and `CompileResult.GeneratedMetadataStale` is set from a delta until then.
- The debugger status message (`iron_hotreload:status`) carries a trailing field with `ReloadReport.GeneratedMetadataStale`, so the editor knows that a running debug player diverged from the build on disk.

## Networking: statistics, simulation, console and profiler

`Connection.Stats` (and `Networking.LocalStats`, `Networking.HostStats`) return a `ConnectionStats`: `Ping`, `Jitter`, `PacketLoss`, and bytes and messages in and out, as totals and per second over the last second. Every transport is wrapped by `MeteredTransport`, so the traffic numbers are the same on ENet, WebSocket and WebRTC; ping, jitter and loss come from the transport where it measures them (ENet). `Ping` is -1 when the transport has not measured a round-trip time yet (it is not 0 ms, and the simulated lag is not added to it; `Connection.Ping` reads 0 then). A host has numbers for each client, a client only for the host, and `Connection.Local.Stats` covers everything the machine sends and receives. `Networking.MessageStatistics` counts messages and bytes per protocol message type (`Hello`, `Delta`, `Rpc`, `Message`, ...) since the session started.

`Networking.FakeLag`, `FakeJitter` (both milliseconds), `FakePacketLoss` and `FakePacketDuplication` (percent) simulate a bad network and can change while a session runs. They apply to what this machine sends: reliable packets are only delayed, and keep their order; unreliable ones can also be dropped, duplicated or overtake each other. Ping in the stats includes the lag set on this machine (a peer's own lag is not visible to it, because it is applied above the transport), and jitter includes the measured variation of that delay. `Networking.AddEmptyConnection(name)` (host only) adds an active connection with no peer behind it, to fill a lobby for load tests; it is invisible to clients, so it cannot own network objects (`NetworkObject.AssignOwnership` and spawning with it as `Owner` are refused with an error, and so is a client's request), and `Connection.Kick` removes it.

`ServerConsole` commands work in any game that reads them, not only on a dedicated server. Start the game with `--net-console` (or call `NetworkConsole.Start()`) and type into its standard input: `status`, `netstats` (stats per connection and per message type), `netsim lag 100 jitter 20 loss 5 dup 2` or `netsim off`, `disconnect`, and on a host `addempty 20`, `kick`, `ban` and the other host commands (`help` lists them). A dedicated server starts the console by itself.

While the editor's Network Profiler runs, the game sends it the traffic of each protocol message type five times a second as rows named `Iron/<type>` in its RPC table (`GodotNetworkProfiler`). The bandwidth numbers above the table already include Iron's traffic.

## Networking: bandwidth and interpolation delay

State sync is cheap for idle objects and bounded for busy ones. Measured by `BandwidthTests.cs` (loopback, 305 objects of which 5 move): reads of synchronized members per tick fall from 305 to about 42 with dormancy, the state bytes per tick stay the same (acknowledged idle state was never resent), 100 objects changing every tick cost 164 KB/s unbudgeted and 8.6 KB/s with `SendRate = 8`, and `MaxOutgoingMessagesPerTick = 1` cuts 5 state packets per tick to 1.

- **Dirty tracking.** The host and the owners skip an object for a connection once that connection acknowledged everything of it and nothing changed since, so settled objects cost one comparison per tick and connection.
- **Dormancy.** An object whose synchronized state did not change for `Networking.DormancyDelay` seconds (default 1, 0 turns it off) is dormant (`NetworkObject.IsDormant`): its members are read only every 8th network tick. A noticed change, an ownership change, a value the host relays or `NetworkObject.Wake()` wakes it. A change to a sleeping object can therefore reach proxies up to 8 ticks (133 ms at 60 Hz) later; call `Wake()` before changing it when that matters. This applies to client-authored objects too (a player who stood still for a second and then moves). Members are plain fields and properties that are polled, so Iron cannot see a write without reading, unlike s&box, whose property setters mark the object dirty.
- **Send budget.** `Networking.SendRate` (kilobytes per second per connection, default 5120) and `Networking.MaxOutgoingMessagesPerTick` (state packets per connection and tick, default 1024) bound what one tick sends. When the budget runs out, the next tick serves the objects that waited longest first, so nothing starves; the unsent values stay pending. Reliable messages, RPCs and spawns are not limited. Unlike s&box there are no snapshot clusters: packets are still split at 1100 bytes.
- **Compression.** ENet connections use zstd (`Networking.Compression`, default true). ENet compresses the whole connection, so the host and its clients must use the same setting; set it from shared game code before hosting or joining. WebSocket and WebRTC are not compressed. `test_networking.py --suite compression` sends state-like packets over a compressed and a plain ENet link and compares ENet's own wire byte counters (27 % of the plain size for that synthetic payload; real deltas full of random floats compress less).
- **Interpolation delay.** `Networking.InterpolationTime` is no longer fixed at 0.1 s. It is `2 / UpdateRate` (33 ms at 60 Hz) plus the measured arrival jitter of the senders, which grows at once with a late packet and shrinks by 5 % of a second per second. Assign a value above 0 to pin it, 0 to return to automatic; reading it gives the delay in use. Jitter is measured from the sender's timestamps, so `FakeLag` is absorbed and `FakeJitter` shows. The delay is estimated per sender (the connection a value arrives from, so on a host each client, on a client the host): one client on a bad link delays only its own objects, and reading `InterpolationTime` gives the longest delay in use. The update rate is the host's: it publishes `UpdateRate` in the lobby table and clients send and expect snapshots at that rate whatever they set.

`FakeLag`, `FakeJitter`, `FakePacketLoss`, `FakePacketDuplication`, `InterpolationTime`, `DormancyDelay`, `SendRate` and `UpdateRate` on `Networking` are the defaults of every network system in the process. Each `NetworkSystem` has a `NetworkTuning` (`Tuning`) whose unset values follow them and whose set values apply to that system only, so a host and a client in one process (the editor, tests) can differ.

## Networking: join passwords, encryption and chat

**Passwords.** The lobby password never crosses the network. The host opens every connection with a random challenge and the password's salt; the joiner answers in `Hello` with an HMAC of the challenge keyed with the PBKDF2 hash of the password (`JoinAccess.MakeProof`), and the host checks it against the verifier it stores. A challenge is used once, so a recorded proof cannot be replayed. The proof key is the verifier's hash, so whoever holds the verifier can compute a proof without knowing the password. It is therefore not in the lobby table every player receives: a host handoff sends it to the successor only, and a lobby that shares addresses for host loss (`ShareAddressesForHostMigration`) sends it, on its own reliable message, to the players who announced a migration port (the ones that can take over a lost host) and again when the password changes. The migration port is the client's own claim, so in a lobby with a password the host honours it only from players that proved the password in `Hello` (a player that got in with an invite code alone is never a successor, its port is set to 0). Those players can let others in, so they are trusted as much as a host; other players hold nothing a proof can be made from. Wire protocol 10 (9 added the handoff's auto switch flag, 8 the challenge); older clients and hosts are refused by the protocol version check.

**Encryption.** `LobbyConfig.Encrypted = true` (dedicated server: `--server-encrypt`, with `--server-cert=<path> --server-key=<path>`) serves ENet over DTLS (`ENetConnection.DtlsServerSetup`) or WebSocket over TLS. Players connect to `LobbyInformation.ConnectTarget`, which is `dtls://host:port` or `wss://host:port` for such a lobby (LAN discovery carries the flag). The server certificate is `LobbyConfig.Security.CertificatePath`/`KeyPath` (default `user://iron_server.crt` and `.key`); if the files do not exist a self-signed RSA 2048 certificate for the name `iron-server` is generated on first use (valid for years, key file readable by the owner only) and reused after that; the host reads the certificate's validity period when it starts: a generated certificate that has expired is replaced by a new one (clients that pinned the old one need the new `.crt`), a certificate you supply that has expired or is not valid yet stops the host with an error saying so, instead of every client failing the TLS handshake. WebRTC is always encrypted (DTLS) and needs no setting (`Encrypted` with WebRTC is refused when hosting). Packets, the password proof, invite codes and voice are all inside the encrypted channel.

Trust model, honestly: a self-signed certificate encrypts but proves nothing unless the client already knows it. `Networking.Security` says what a client accepts for `dtls://` and `wss://` targets: by default only certificates the system trusts (so a self-signed server is refused), `TrustedCertificatePath` pins one certificate (copy the server's `.crt` to the players; the name it is checked against is `TrustedCertificateName`, default `iron-server`), and `AllowUnverified` accepts anything, which stops eavesdropping but not a man in the middle. A plain client cannot connect to an encrypted lobby and the other way round. Encrypted lobbies do not hand the game to another host when the host leaves, because the successor would have a different certificate.

**Chat.** `Chat.Say(text)` sends a line to the host, which sanitizes it (control, zero-width and bidirectional override characters are removed), cuts it to `Chat.MaxMessageLength` (256), drops it if the player spoke less than `Chat.RateLimit` (0.66 s) ago, passes it to the optional `Chat.Filter` (return the text to send or `null` to drop it), and sends it to every player. The host announces joins and leaves; `Chat.Broadcast(text)` (host) and the console's `say <text>` send a notice, `Chat.AddText(text)` shows a line locally. Every machine keeps the last `Chat.HistoryLimit` (100) lines of the session in `Chat.History` and raises `Chat.Received(ChatEntry)` for each; `ChatEntry.IsNotice` marks lines without a sender. `Chat.Enabled = false` drops everything. Ported from s&box `Systems/Chat/Chat.cs`; there is no chat panel, games draw the history themselves.

## Networking: host changes, lobby discovery and lip sync

**Host migration fixes (s&box review).** Reviewed against Iron's direct successor handoff (tests in `MigrationTests.cs`; the list is also in `NetworkSystem.Migration.cs`). Ported because the bug can happen here: `aa1b4067` (ownership only moves forward: a successor that took ownership of an object after the leaving host wrote its snapshot keeps it, `NetworkObject.IsOwnershipAheadOf`), `29163308` and `14ecf7ef` (a host that is handing over refuses newcomers with "The lobby is changing host", instead of welcoming a player into a session about to close that the successor never heard of) and `c6ee240c` (a join snapshot asks `INetworkVisible` once per object, so what the joiner was told and what the host sends it cannot disagree). Not applicable, with the reason: `dd0e73d8` (a peer ahead of the host's ownership version: every ownership change goes through the host, and the host's create message resets a client after a handoff), `eb291edd` (collections are sent whole by polling and every snapshot path captures first, also for dormant objects: a test shows a change made while dormant is in the join snapshot), `e4d33aa5` (the delta sequence is one counter per system that never resets) and `473fb06d` (`StartHost` is synchronous, there is no lobby answer that can arrive during a scene load). A successor lists the game's lobby data (`LobbyConfig.Data` and `Networking.SetData`, which live in the replicated lobby table) in its LAN reply and directory entry, and a successor that listens before it is host (`BecomingHost`) answers a `Hello` with "changing host, try again" instead of leaving it unanswered.

**`LobbyConfig.AutoSwitchToBestHost`.** s&box marks its flag obsolete ("the host only changes when the current host leaves"); Iron implements the behaviour its name promises. The host measures every player's link (`Connection.Stats`: ping plus 10 ms per percent of packet loss). A player with a host migration port whose score stays at most half of the median, and at least 50 ms below it, for `AutoSwitchDelay` seconds (default 30) gets the game through the normal handoff, and the old host reconnects as a new player (new connection id, its objects follow their `NetworkOrphaned` mode). Honest limit: a star topology only sees each player's link to the host, so "best" means the player whose link to the current host is clearly better than most; it never triggers with fewer than two players besides the host, on transports that do not measure latency, or in dedicated, encrypted or `DestroyWhenHostLeaves` lobbies. The option rides along in the handoff, so the new host keeps it, but the new host does not switch again (from its side the old host would look best and the game would bounce back); the hold ends when that host hands the game over. The wire protocol is 9.

**Lobby discovery.** `LobbyConfig.Game` is the game's identity; the LAN reply carries it, the lobby's map comes from its scene. `Networking.QueryLobbies(new LobbyFilter { Game = "com.studio.game", Map = "res://arena.tscn", HideFull = true })` (also `HidePasswordProtected` and `Data` key/value matches) filters what LAN discovery and the directory return. For the internet there is no hosted service: run `misc/iron/lobby_directory.py` (standard library only; `--ttl`, `--max-lobbies`, `--max-per-ip`, `--trust-forwarded` behind a TLS proxy) wherever players can reach it and set `Networking.LobbyDirectory = "http://host:8787"` (dedicated server: `--server-directory=<url>`, `--server-game=<id>`). A public, not hidden lobby then registers itself when it is created, refreshes three times per entry lifetime and removes itself on `Disconnect`; `QueryLobbies` merges the directory's lobbies with the LAN ones (an unreachable directory only leaves its lobbies out). The protocol is five JSON requests documented at the top of the script (register, refresh and remove with a per-entry bearer token, list with query filters); the directory lists the address the request came from, so a host can only list itself, and it cuts and cleans all text. `LobbyDirectoryClient` is public for custom server browsers; whatever a directory returns is untrusted, so the client bounds its size and cleans every string. Entries are in memory; a directory restart relists lobbies within one refresh. Tests: `DirectoryTests.cs` (client, publisher and `Networking` wiring against the real script) and `misc/iron/test_lobby_directory.py` (the script itself, over HTTP); the engine session suite checks the game filter over real LAN discovery. A player who becomes host through a handoff or after a host loss lists the lobby it now hosts (LAN and directory, the game id travels in the handoff and the lobby table); the old host delists it. The script closes a connection after a bad `Content-Length` and drops clients that stall for 10 s.

**Voice lip sync.** `IronVoice.GetMouthOpen(connection)` and `IronVoice.MouthOpen` (0 to 1) follow the loudness of the voice as it plays (`VoiceLipSync`: RMS times `MorphScale`, default 3, smoothed over `MorphSmoothTime`, default 0.1 s, closing in silence). Set `IronVoice.Face` to a `MeshInstance3D` and the blend shape `MouthBlendShape` (default `mouth_open`) is driven every frame. s&box runs the Oculus lip-sync library for 15 visemes; Iron has one value, which is enough for a jaw or a simple mouth blend shape and is not a phoneme analysis. `LipSync = false` turns the value off. Tests: `VoiceTests.cs` (the smoothing, scale, cap and closing) and the engine `voice` suite (a played tone opens the mouth and moves the blend shape).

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
| Mounts and networking in the engine (a host that owns a game mount and three clients: with it, without it, and one that refuses; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite mounts` |
| Mounts in the engine (CLI, flags, drop-ins, Steam discovery) | `python3 misc/iron/test_mounts_cli.py` |
| Networking (sessions, dormancy, send budget, interpolation delay, stats, simulated conditions, empty connections, console commands, join password challenges, encrypted lobby settings, chat, host migration fixes, auto switch to the best host, voice lip sync, lobby filters and the lobby directory client) | `dotnet run -c Release --project modules/mono/tests/Iron.Networking.Tests` |
| Reference lobby directory (HTTP, real server process) | `python3 misc/iron/test_lobby_directory.py` |
| Networking between engine processes (`--suite session` by default; `dedicated-server`, `voice`, ...) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono [--suite ...]` |
| Compressed and plain ENet links in one engine process (same packets, ENet wire byte counters; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite compression` |
| Network console driven over stdin on a real ENet connection (netstats, netsim, addempty, kick, disconnect; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite net-tools` |
| Encrypted transports in one engine process (self-signed certificate generated and reused, an expired generated one replaced and an expired user one refused; DTLS and TLS clients that pin it or accept anything connect, system-trust, wrong-certificate and plain clients are refused; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite encryption` |
| Network Profiler frames read by a fake editor debugger (per message type rows, off when the profiler is stopped; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite net-profiler` |
| Mounts (engine independent: discovery, install detection, `mounts.json`, lifecycle, failures, indexing, concurrency, thumbnail folders, notices, content versions, the Steam, GOG and Epic locators over fake library trees, a drop-in mount assembly, the mount command-line flags; prints `IRON_MOUNTING_PASS`) | `dotnet run -c Release --project modules/mono/tests/Iron.Mounting.Tests` |
| Mounts against the engine (`mount://` models (GLB, glTF, OBJ, raw geometry, nodes, skinned models with collision, LODs, animation and PBR maps), skeleton, clip, graph and game resources, tags and flags, scenes and prefabs, DDS (BC1, BC3, BC5, BC7, uncompressed) and the other texture formats, Ogg, MP3, WAV and text through `ResourceLoader`, thumbnails (shipped, generated, cached on disk, model fallback) and notices, cache eviction when a mount is disabled or refreshed, both project settings, `user://mounts.json` round trip across two processes, assembly reload replacing a mount; prints `MNT_TEST_PASS`) | `python3 misc/iron/test_mounts.py --engine bin/<editor binary>.mono [--runs 3]` |
| Mounts through the real hot reload (the game assembly that declares a mount is saved while it runs: a swap replaces the mount, keeps its settings, evicts its cached resources and lets the old load context unload; a delta keeps the mount; prints `MNT_HR_TEST_PASS`) | `python3 misc/iron/test_mounts_hot_reload.py --engine bin/<editor binary>.mono` |
| Mounts dock initialising in a headless editor, including thumbnails, notices and drag previews; fails on any `ERROR:` line or leak warning in the output (prints `MNT_EDITOR_TEST_PASS`) | `python3 misc/iron/test_mounts_editor.py --engine bin/<editor binary>.mono` |
| Thumbnails drawn by a real renderer under `xvfb-run` (models, bad textures, disabling a mount mid-draw; fails on any `ERROR:` line or leak warning; skipped without `xvfb-run`; prints `MNT_RENDER_TEST_PASS`) | `python3 misc/iron/test_mounts_render.py --engine bin/<editor binary>.mono` |
| Delta smoke against the engine | `python3 modules/mono/tests/Iron.HotReload.Delta.Tests/smoke/run_smoke.py --engine bin/<editor binary>.mono` |
| Live hot reload against the engine | `python3 modules/mono/tests/hotreload/run_live.py --engine bin/<editor binary>.mono [--sequence body,error,field]`. `--defaults` runs without `IRON_CSHARP_HOT_RELOAD` and with `log_level=verbose` (default on, migration summary printed); `--disabled` runs with `IRON_CSHARP_HOT_RELOAD=0` and requires no hot reload; `--inherited` starts the game with the variables an editor exports while its own setting is off (it follows its setting); `--no-source` deletes the `.csproj` and requires a plain load with a warning; `--library` makes it a two-project solution whose saves edit the referenced library (compiled, watched and swapped with the game) |
| Assets hot reload (the editor reimports a texture, saves a material and finds a changed scene while the game it runs holds them; prints `HRA_TEST_PASS`) | `python3 misc/iron/test_hot_reload_assets.py --engine bin/<editor binary>.mono` |
| One compiler per project (the editor builds, the games it runs only apply what it sends over the debugger channel; two games; a compile error; a game without an editor; asserts one compilation per save; prints `HRS_TEST_PASS`) | `python3 misc/iron/test_hot_reload_shared.py --engine bin/<editor binary>.mono [--instances N]` |
| iOS package restore (any OS, needs network) | `python3 misc/iron/check_ios_dotnet_restore.py` |
| Exposure smoke (every engine class has a C# type, every Iron subsystem is reachable; the windowed run needs `xvfb-run`) | `python3 misc/iron/smoke/exposure/run.py --engine bin/<editor binary>.mono` |
| Native dependency analyzer, export manifest and optimization | `dotnet run -c Release --project misc/iron/native_dependency_tests` (prints four `*_PASS` lines; needs `modules/mono/SdkPackageVersions.props` and `Godot.SourceGenerators/Generated`, both written by the `csharp` assembly build) |
| Reload source, pump and build watcher | `dotnet run -c Release --project modules/mono/tests/hotreload/SourceTests` (prints `ALL PASS`; the Watcher checks start real `dotnet build` processes) |
| Occluder sidedness (renders, needs a display and the `csharp` build next to the binary) | `xvfb-run -a python3 modules/raycast/tests/run_sidedness.py --engine bin/<editor binary>.mono` |
| Physics binding types and the Box2D shape-pair test (prints `IRON_SHAPE_PAIR_PASS`) | `cmake -S misc/iron/physics_tests -B /tmp/iron-physics-tests -DIRON_GODOT_CPP_BUILD=bin/iron-physics/<platform>-<arch>-<precision>/godot-cpp && cmake --build /tmp/iron-physics-tests && ctest --test-dir /tmp/iron-physics-tests --output-on-failure` |
| Missing-assembly handling | `python3 misc/iron/test_missing_mono_assemblies.py --engine bin/<editor binary>.mono` |

The engine's own doctest suite (`bin/<editor binary>.mono --headless --test`)
does not cover the managed code. There is no test project for `GodotTools`.
