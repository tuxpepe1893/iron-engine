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
(`GetRendererFeatures`, `ViewportGetRenderInfo`) and the `rendering/borealis/*` project settings, see `drivers/borealis/README.md`.

## Hot reload: one compiler per project

A project's C# is recompiled on save and applied to the running game, in the editor and in games run from it. This is on by default
(project setting `dotnet/hot_reload/enabled`, default true). `IRON_CSHARP_HOT_RELOAD` overrides the setting both ways: `0` turns it off,
`1` turns it on. Only the editor binary reads the setting; an exported project never hot reloads unless the variable is `1`. A project whose `.csproj` is not found (a prebuilt assembly, a project file outside `res://` without `IRON_CSHARP_PROJECT`)
loads the plain way with a warning. Settings reach the game through environment variables; the editor lists the ones it derived in
`IRON_CSHARP_SETTINGS_ENV` so a game it starts recomputes them from its own settings (a change in the Build menu applies to the next run). Only one process compiles a project:

- The editor owns the persistent compiler. When it runs the game (a debugger session), it sends every update (a metadata delta or a new generation
  directory) to the game as `iron_hotreload:*` debugger messages (`Iron.HotReload/Source/SharedReload.cs`, `ReloadHub` in the editor, `FollowerReloadSource` in
  the game). The game applies what it receives and never compiles.
- Several running games each follow the same compiler. A game that connects late (or lost a message) is sent the newest complete generation and the deltas
  made since; a delta that arrives out of order triggers a resync. A game that cannot apply a delta asks the editor for one complete assembly.
- A compile error is reported once, by the editor. The game keeps running its last good code.
- A game started without an editor, or whose editor does not answer within 10 s, keeps its own compiler (`.build.lock` still serialises such builds).
- Every compilation logs `C# hot reload: compiled <kind> [pid N]`; a game that follows prints `following the editor's compiler ... this process does not compile`.

### What a reload tells you

Like s&box's `hotload_log`, a reload that migrates live objects says what it could not keep: a removed field, a field whose type changed,
a dictionary entry dropped because its key came from a removed type, and types that were slow or large to migrate (candidates for
`[SkipHotload]`). The project setting `dotnet/hot_reload/log_level` (`off`, `warnings` which is the default, `verbose`; the environment variable
`IRON_CSHARP_HOT_RELOAD_LOG` overrides it) picks how much. `warnings` shows warnings, errors and slow types; `verbose` adds informational entries and a
summary line. The game prints each note after the `C# hot reload Applied:` line (`push_warning` for warnings, `push_error` for errors). The notes also travel in the
status message to the editor (`ReloadReport.MigrationNotes`, one more field at the end of `iron_hotreload:status`), which lists them in the MSBuild panel's
problems next to compile diagnostics and in the reload status tooltip. A delta changes no objects and has no notes.

### Edit and Continue additions and assets

- **Lambdas, closures and generics in a delta.** A body edit that adds a lambda, a closure or a state machine adds members to the module. The compiler
  (`DeltaEmitter`) reads from the metadata delta what that needs from the runtime (`AddMethodToExistingType`, `AddStaticFieldToExistingType`,
  `AddInstanceFieldToExistingType`, `NewTypeDefinition`, the `Generic*` variants for generic types) and compares it with what the runtime reports
  (`MetadataUpdater.GetCapabilities()`, passed as `CompilerOptions.RuntimeCapabilities`). If the runtime has them the edit is a delta (no swap, no migration);
  if not, the compile falls back to a structural build and the reason names the missing capability. Only members the compiler synthesizes are accepted; a
  member or type the user wrote still needs a new assembly, because Godot sees it. A delta that adds members to a method an earlier delta updated without adding anything (an edited body) is structural, and so is adding a lambda back to a method a delta removed one from: CoreCLR crashes (AccessViolation) on the next call of such a method. Adds to other methods, and edits after an add, stay deltas. The needed capabilities travel with the delta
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
  `dotnet build` one. Changing a resource file is a complete build (never a delta); a resource file that is gone is an error (`ZHR0003`).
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
`Mounts` in `GodotSharp/Iron/Mounting`. There is no Steam: a mount finds its game through the path in `mounts.json`
or an optional `IInstallLocator`, and `SteamAppId` is data only (store link, art URLs).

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
        _files = context.GetFileSystem(SteamAppId!.Value);   // from mounts.json "path" or the IInstallLocator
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
| A `Node` tree | `PackedScene` (the nodes are packed with `PrefabBuilder` and freed) |
| `MountMaterialData` | `StandardMaterial3D` |
| A `string`, or any other bytes | A plain `Resource` with the data in its metadata: `get_meta("text")` or `get_meta("bytes")`, and `get_meta("mount_path")` |

`ResourceLoader.GetResourceType` says `Texture2D`, `AudioStream`, `PackedScene` (models, scenes, prefabs), `Material` or
`Resource`. A glTF that names external `.bin` or image files cannot be read, because a mount is not a directory Godot can open:
use a GLB or embed them. An OBJ keeps its axes (both are Y up); its triangle winding and texture v are converted to Godot's.

Scenes and prefabs are made in code, as in s&box: derive `MountSceneLoader<TMount>` and return the root of the nodes from
`BuildScene()` (`Title`, `GetThumbnail()` and `OnSceneUnloaded()` are there as in `SceneLoader<T>`), or build a prefab with
`new PrefabBuilder().WithName("props/crate.prefab").WithMetadata("Title", "Crate").Create(root)` and return it;
`PrefabBuilder.GetMetadata(prefab, "Title")` reads the metadata back.
A loader runs on the thread pool, but packing a scene needs the main thread (it talks to the rendering server), so `Create` called there hands the packing to the main thread, which `ResourceLoader.Load` services while it waits.

`Mounts.Load` returns the same resource for the same mount resource while it is alive (one per loader), as s&box does, so bytes-based textures, sounds and models are not rebuilt per call. A `ResourceLoader` threaded request that finishes after its mount was disabled or refreshed fails instead of being cached under a path that no longer resolves. The main thread services loader work only while it is inside `Mounts.Load` or `ResourceLoader.Load`; code that loads scene mounts on thread-pool tasks while the main thread blocks in `Task.Wait` (anything that needs the rendering server, such as `PackedScene.Pack`, needs the main thread) cannot make progress, so await such loads or load them with `ResourceLoader.LoadThreadedRequest`.

Without going through the engine: `Mounts.Exists(path)`, `Mounts.Load(path, out error)`, `Mounts.ReadAllBytes(path)`,
`ReadAllBytesAsync`, `ReadAllText`, `Mounts.GetLoader(path)`, `Mounts.GetMetadata(path)` (name, title, type, flags; `MountResourceInfo`). A path of a mount that is not enabled does not exist.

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
`InitializeContext.GetFileSystem()`; it wins over any `IInstallLocator`. Entries of mounts that are not loaded are kept.
`Mounts.SetEnabled(ident, bool)` and `Mounts.SetPath(ident, path)` apply a choice and save the file; a file that cannot
be parsed is logged and ignored until something is saved over it.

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

### The editor dock

The editor has a **Mounts** dock (`GodotTools/Mounting/MountsDock.cs`, next to the MSBuild panel; the dock is where s&box's `MountAsset`
and `EditorUtility.Mounting` live). It lists every mount found in the project and its add-ons with whether the game is installed, mounting,
mounted or failed; **Enabled** is the player's choice (`user://mounts.json`, for every project) and **Project** adds the mount to the `mounts/enabled` project
setting (saved with the project, so the game requires it; the missing and not installed ones are warned about at startup, as s&box does).
**Install Path...** sets where the game is installed (`mounts.json` `path`) and **Refresh** detects the game and indexes it again. Select a mount to browse its
resources as a folder tree, or filter by name and type; **Instantiate** (or a double click, or dragging) adds the selected scene or model
to the edited scene as an instance of its `mount://` path, **Inspect** loads the resource into the inspector and **Copy Path** copies the path.
Dragging carries the paths in the format the FileSystem dock uses, so the scene tree and the viewports take them where they take files.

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
| Mounts (engine independent: discovery, install detection, `mounts.json`, lifecycle, failures, indexing, concurrency, thumbnail folders, notices, content versions; prints `IRON_MOUNTING_PASS`) | `dotnet run -c Release --project modules/mono/tests/Iron.Mounting.Tests` |
| Mounts against the engine (`mount://` models (GLB, glTF, OBJ, raw geometry, nodes), scenes and prefabs, DDS (BC1, BC3, BC5, BC7, uncompressed) and the other texture formats, Ogg, MP3, WAV and text through `ResourceLoader`, thumbnails (shipped, generated, cached on disk, model fallback) and notices, cache eviction when a mount is disabled or refreshed, both project settings, `user://mounts.json` round trip across two processes, assembly reload replacing a mount; prints `MNT_TEST_PASS`) | `python3 misc/iron/test_mounts.py --engine bin/<editor binary>.mono [--runs 3]` |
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
