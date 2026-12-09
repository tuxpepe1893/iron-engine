# Borealis 3D renderer

Iron's 3D renderer: Facepunch's Borealis (GPU driven Vulkan renderer from s&box, vendored in `thirdparty/borealis`) driven
from C#. It replaces the three.js renderer. The engine side is a data pump; everything else is managed code. See the design
decision record in the repository history (`wip/borealis`) for the rationale.

## Layout

| Path | What |
|---|---|
| `borealis_backend.h/.cpp` | The native/managed contract: `BorealisBackendFunctions`, `borealis_backend_register()`, `borealis_backend_get()`. No engine includes except `core/variant/variant.h`. |
| `scene/` | `RasterizerSceneBorealis` (data pump: builds the frame Dictionary, calls the backend) and `borealis_composite.*` (uploads the RGBA16F output and draws it into the render target with Godot's tone mapper). |
| `managed/Iron.Borealis/` | C#, namespace `Iron.Borealis`: `FrameData.cs` (model of the protocol), `FrameReader.cs` (Dictionary to `FrameData`), `SceneRenderer.cs` (engine independent), `Host.cs` (function table), `BorealisDevice.cs` (device over Borealis), `RendererSettings.cs`. |
| `tests/` | Offscreen harness: renders PNGs on lavapipe. |
| `modules/mono` | After GDMono starts (editor and game, not with the dummy driver or headless display server) it calls `GodotPlugins.InitializeBorealis(nint functionTable, godot_string* borealisDir)`, which loads `<borealisDir>/Iron.Borealis.dll` into the default AssemblyLoadContext (so it shares GodotSharp) and calls `Iron.Borealis.Host.Register(functionTable, contentRoot, nativeDir)` by reflection; it returns 1 on success. modules/mono then calls `borealis_backend_register()`. |

Without a registered backend 3D draws nothing and a warning is printed once.

`Iron.Borealis.csproj` references GodotSharp from `bin/GodotSharp/Api/Release/GodotSharp.dll` (or `-p:GodotSharpDll=`).
Without it `FrameReader.cs` and `Host.cs` are excluded so the engine independent part still builds (`IRON_GODOT` define).

## Threading and ownership

* Every backend call happens on the rendering thread, never concurrently. `Variant` pointers are valid only during the call
  (managed code must copy: `Godot.Variant.CreateCopyingBorrowed`).
* `BorealisRenderOutput.pixels` belongs to the backend and stays valid until the next `render()` or `shutdown()`; the engine
  uploads it immediately. Format 0 = RGBA16F, linear, scene referred (no tone mapping, no output encoding). Flag bit 0 =
  rows are bottom-up. Row pitch is in bytes.
* Resources (meshes, materials, textures, ...) are upserts keyed by ids chosen by the engine; the managed side owns the GPU
  objects and frees them when an id appears in `freed`. `free_resources()` (optional) lets the engine free outside a render.
* Initialization: `initialize(content_root, native_dir, cache_dir, settings)` returns false when no Vulkan device or Slang
  is available; the engine then behaves as without a backend.

## Coordinates and units

Godot is Y-up, -Z forward, metres. Borealis is Z-up, X-forward, inches. The frame is in Godot space; `SceneRenderer`
maps every position and transform with `sbox.x = -godot.z`, `sbox.y = -godot.x`, `sbox.z = godot.y` and scale 39.3701.
Lengths (light ranges, fog distances, shadow distances, near/far) are scaled the same. The camera projection is passed
explicitly (`RenderView.Projection`), built from Godot's so framing matches. Matrices on the wire are column-major, 16
floats (Godot `Transform3D` expanded to 4x4); colors are `[r, g, b(, a)]` in the engine's sRGB space unless noted.

## Frame protocol

Descended from `drivers/three/js/bridge.js`. Conventions: ids are positive integers chosen by the engine (0 or -1: none).
Resources are upserts: sent when they change, kept until freed. The managed model with per field docs is `FrameData.cs`.

```
frame = {
  size: [w, h],                   Size of the render target in pixels.
  region: [x, y, w, h] | null,    Sub rectangle to render into, else the whole target.
  camera: { world: mat, proj: mat, ortho: bool, near, far },   Godot projection (OpenGL clip space, y up).
  transparent: bool,              Transparent background: clear alpha 0, no sky.
  clear: [r, g, b, a],            Clear color of the render target.
  flipY: bool,                    The engine renders upside down for its targets (the compositor applies it).
  env: Environment | null,
  visible: Int32Array,            Ids of the instances to draw.
  lights: [Light],
  directionalShadowSize: int,
  settings: { ... },              rendering/borealis/* project settings, constant for the run.
  shadowCasters: { "<lightId>": Int32Array },   Casters of a light (only when they changed).
  skies: [{ id, version, material: Material }],
  textures: [Texture],            NEW, see below.
  time, debug,                    debug is the viewport debug draw mode (4 = wireframe).
  meshes: [Mesh], materials: [Material], multimeshes: [MultiMesh], skeletons: [Skeleton], instances: [Instance],
  moved: { ids: Int32Array, xforms: Float32Array },   New transforms of instances, 16 floats each.
  freed: { instances, meshes, materials, multimeshes, skeletons, skies, lights, textures: Int32Array }
}

Mesh        = { id, bsRelative: bool, surfaces: [{ prim, pos, nrm?, tan?, col?, uv?, uv2?, bones?, weights?, idx?,
                aabb: [x, y, z, sx, sy, sz], mat: id, morph?: [{ pos, nrm? }] }] }
              prim is RenderingServer.PrimitiveType; arrays are Float32Array (Int32Array for bones and idx).
              Blend shapes are full shapes (not deltas); bsRelative tells how the engine combines them.
Material    = { id, valid, code, priority, next: id, flags: { blend, depthDraw, depthTest, cull, unshaded, alpha,
                alphaClip, color, pointSize, usesPosition, wireframe, screenTexture, ... }, params: { name: value },
                hints: { name: "source_color" }, textures: { name: { id, srgb } } }          (textures changed)
MultiMesh   = { id, mesh: id, count, capacity, stride, hasColor, colorOffset, data: Float32Array }
Skeleton    = { id, bones: Float32Array }       12 floats per bone: the rows of a 3x4 matrix.
Instance    = { id, mesh: id, mm: id, mats: Int32Array, override: id, overlay: id, skel: id, alpha, layers,
                xform: mat, bw: Float32Array }
Light       = { id, type: 0 directional | 1 omni | 2 spot, xform: mat, color, energy, range, attenuation,
                spotAngle, spotAttenuation, size, shadow: bool, shadowOpacity, shadowBias, shadowNormalBias,
                shadowBlur, shadowMaxDistance, skyMode }
Environment = { bg, color, bgEnergy, sky: id, skyBasis: mat3, ambient: { source, color, energy, skyContribution },
                tone: { mapper, exposure, white }, fog: { enabled, mode, color, energy, density, begin, end } }
```

### Textures (changed from three.js)

three.js shared GL texture handles. Borealis owns its textures, so the engine copies pixels from the GLES3 storage:

```
Texture = { id, version, type: "2d" | "cube" | "array" | "3d", width, height, layers,
            format: "rgba8" | "rgba16f", srgb: bool, mipmaps: int, data: PackedByteArray }
```

* Sent in `frame.textures` when a texture is first used by a material (or sky) or its `version` changes; a re-upload
  replaces the previous content under the same id. Freed ids arrive in `freed.textures`.
* `data` holds all mips of all layers/faces tightly packed: for each layer (cube: faces +X,-X,+Y,-Y,+Z,-Z; 3d: depth
  slices count as layers), mip 0 then smaller mips, rows top to bottom; 4 (rgba8) or 8 (rgba16f) bytes per pixel.
* `srgb` says the rgba8 bytes are sRGB encoded. `Material.textures` entries are `{ id, srgb }` (`srgb` mirrors the uniform's
  `source_color` hint); the id refers to a texture of this or an earlier frame.

### Output

`render()` fills `BorealisRenderOutput` (above) and `BorealisRenderStats { calls, primitives, shadow_objects, shadow_calls,
shadow_primitives }`: calls and primitives count the main pass (triangles, lines, points); shadow passes are counted apart;
shadow_objects counts objects casting a shadow once per shadow casting light. The engine copies them to
`RenderingServer.viewport_get_render_info`.

Additions of the managed core (additive, ABI unchanged): the output image has the size of `region` when the frame has one
(else the frame size), so the compositor draws it into the region as is. Managed `RenderResult.ShadersPending` is true while
Borealis still compiles shaders; the frame then shows stand-in surfaces, and the host keeps rendering until it clears (the
harness waits for it).

### Settings

`settings` (and the dictionary given to `initialize()`) carries the `rendering/borealis/*` project settings, keys without the
prefix. They keep the meaning of their three.js equivalents: `shadow_filter` (0 hard, 1 PCF, 2 soft),
`max_shadowed_directional_lights` (1 to 4), `reflection_resolution` (sky reflection size), `validation`. The native track
defines the registered settings; extend this list when adding some. `FrameReader.ReadSettings` accepts both the
snake_case and the camelCase spelling of a key.

## Extending the contract

Only additively: new optional dictionary keys (readers must tolerate their absence), new fields at the end of structs only
with an `abi_version` bump. Document every extension here.

## Unsupported features

To be filled in by the feature tracks (the three.js list is in `drivers/three/README.md`). Known from the managed core:

* Cube and array textures are not uploaded (warned once); 2D (with mips) and 3D are.
* Multimeshes and skeletons are stored but not drawn yet.
* Triangle and strip surfaces draw; lines and points surfaces do not.
* Borealis has no shadow-only objects: a caster that is in the light's caster list but not in `visible` is drawn too if it
  lies inside the camera frustum. The engine's `visible` list already drops frustum-culled casters, so this only affects
  occlusion-culled ones.
* Only one sun (the first enabled directional light) and a flat ambient colour are applied; other lights are ignored.
* Environment (see "Environment" below): no sky reflections (Borealis has no sky reflection probe wired here; an `EnvMapObject`
  and `CubeCapture` attempt in the harness did not light a sphere, so it was not shipped), no directional sky diffuse (the sky
  lights the scene as one flat colour, the sky's mean), no `night_sky`/star fields, no sky fog (the sky is never fogged), no
  background mode "keep" or canvas (both clear to transparent), no glow, adjustments, SSAO, SSIL, SDFGI or volumetric fog.

## Environment

`EnvironmentState` (managed, with `Sky.cs` and `SkyModel.cs`) maps the frame's `Environment` onto `SceneLighting` and
`RenderView`; `SceneRenderer.cs` only calls it. Semantics follow Godot, as `drivers/three/js/environment.js` implemented them.

* Background: 0 clear colour and 1 custom colour clear to the colour times `bgEnergy`; 2 sky draws the sky; 3 canvas and 4 keep
  clear to alpha 0. `transparent: true` clears to alpha 0 and draws no sky. The output is linear HDR, tone mapping is the
  native composite's job: `RenderResult.ToneMapper`, `Exposure` and `White` forward `tone` (additive fields, nothing in the
  frame contract changed). Borealis runs with `ToneMapScalar` 1 and no auto exposure.
* Sky: `ProceduralSkyMaterial` and `PhysicalSkyMaterial` are drawn by `shaders/iron_sky_godot.shader` (feature `F_MODEL` 0 or
  1; up to four sun discs from the directional lights whose `skyMode` is not light only, the optional cover texture, exposure and
  energy through `SkyTint`). `PanoramaSkyMaterial` goes through `iron_sky_panorama.shader`, which samples the equirectangular
  image directly (no cube conversion; `F_SRGB` marks 8 bit sRGB images). `skyBasis` is `SceneLighting.SkyRotation`.
  `SkyModel.cs` is the CPU evaluation of the same formulas, used for ambient and by the tests. Colours are linear radiance.
* Ambient: source 0 background, 1 disabled, 2 colour, 3 sky; with a sky source the flat ambient is
  `skyMean * bgEnergy * skyContribution + colour * energy * (1 - skyContribution)`, written to `AmbientColor` with alpha 1.
* Fog: Godot's two modes. Exponential is `1 - exp(-d * density)` (not three.js' squared form), depth fog ramps from `begin` to
  `end`; distances are converted to inches. The sky is not fogged.
* `env = null` (the overdraw debug view) renders with a neutral background and white flat ambient as an approximation.
* A sky material's shader compile is asynchronous like the surfaces'; `ShadersPending` covers it. The shader must call
  `Fog::ApplySky`: without a use of the fog include the pixel stage fails to compile (the fog header's macros are not defined).

## Verification status

The harness (`tests/Iron.Borealis.Harness`, `--frames` for the FrameData scenes) drives `SceneRenderer` directly and checks
pixels. `FrameReader`, `Host` and `GodotPlugins.InitializeBorealis` need GodotSharp; they compile against it (define
`IRON_GODOT`) but have not been run against a live engine.

`--environment` (`EnvironmentSuite.cs`, 89 checks, all passing with Mesa lavapipe) checks pixels: clear and custom colour, alpha 0
for transparent, procedural sky gradient above the horizon and the ground below against `SkyModel`, sun discs, the physical sky,
the panorama's bands, rotation and HDR values, ambient-only lighting for each source, fog growing with distance in both modes,
tone passthrough, and sky churn (version changes and frees leave GPU memory stable). Not verified: comparison against three.js
reference renders (no GPU path was available to render the three.js side), real windowed GPUs (only lavapipe), sky reflections
(not implemented).

## Shaders

Iron's own shaders are in `drivers/borealis/shaders` (MIT, Iron contributors), found by `BorealisDevice` as an extra content
root (`ExtraContentDirs`, and `<game>/iron/shaders` in built games): `iron_unlit.shader` (an opaque unshaded surface; translucent
unshaded draws use `standard.shader` with `F_UNLIT` and `F_TRANSLUCENT`, because alpha blending did not apply to a game surface)
`iron_sky_panorama.shader` (equirectangular or cube sky) and `iron_sky_godot.shader` (Godot's procedural and physical skies). The vendored shader tree is trimmed to what the harness suites open
(see "Licence trim" in `thirdparty/README.md`); the renderer therefore has no glass, foliage, fur, skin, eye, terrain, water, sprite,
post-processing, SSR, GTAO, anti-aliasing or FSR1 shaders, no skinning or meshlet compute passes, and no error or copy-texture shader.
Game surfaces use the game vocabulary (`[Feature]` alone, `[ShaderFlagOf]`, `[Blend]`, `[TwoSided]`, `[AlphaTest]`), not the legacy
`[Feature("F_X")]` of the core shaders. Surface shaders compile lazily and draw stand-ins meanwhile: the shader suite forces the compile and fails on any surface error.
