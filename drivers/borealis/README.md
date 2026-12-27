# Borealis 3D renderer

Iron's 3D renderer: Facepunch's Borealis (GPU driven Vulkan renderer from s&box, vendored in `thirdparty/borealis`) driven
from C#. It is the only 3D renderer. The engine side is a data pump; everything else is managed code. See the design
decision record in the repository history (`wip/borealis`) for the rationale.

## Editor preview quality

Under Editor Settings, Editors, 3D, Preview, set Render Scale to reduce 3D viewport resolution
and Directional Shadow Limit to cap the shadow map size. These defaults preserve the project settings.
The viewport's Half Resolution option also multiplies the scale, with a lower bound of 0.25.
The controls leave game exports and the editor interface resolution unchanged.

Negative directional, omni and spot lights subtract direct illumination. A negative sun does not add a
procedural sky disk. Use `python3 misc/iron/test_borealis_negative.py` for a native pixel check.

## Frame readback

The native compositor uploads RGBA16F pixels directly from a persistently mapped Vulkan buffer.
It must finish reading before the next render or device shutdown. The transfer follows graphics work
and waits for the compute timeline when the queues differ. The CPU still waits for the transfer.
Standalone `BorealisDevice.Render` waits for device idle, and public `SceneRenderer.Render` copies
pixels to managed memory. Run the harness with `--frames` to compare both pixel paths across resizes.

## Layout

| Path | What |
|---|---|
| `borealis_backend.h/.cpp` | The native/managed contract: `BorealisBackendFunctions`, `borealis_backend_register()`, `borealis_backend_get()`. No engine includes except `core/variant/variant.h`. |
| `scene/` | `RasterizerSceneBorealis` (data pump: builds the frame Dictionary, calls the backend), `borealis_composite.*` + `borealis_composite.glsl` (uploads the RGBA16F output and draws it into the render target with Godot's tone mapper) and `borealis_texture_data.*` (texture pixels in the wire format). |
| `borealis_test_backend.*` | A fake backend returning a known image, for the doctests and `misc/iron/run_borealis_native_test.py` (see "Testing the native side"). |
| `managed/Iron.Borealis/` | C#, namespace `Iron.Borealis`: `FrameData.cs` (model of the protocol), `FrameReader.cs` (Dictionary to `FrameData`), `SceneRenderer.cs` (engine independent), `Host.cs` (function table), `BorealisDevice.cs` (device over Borealis), `RendererSettings.cs`. |
| `tests/` | Offscreen harness: renders PNGs on lavapipe. |
| `modules/mono` | After GDMono starts (editor and game, not with the dummy driver or headless display server) `GDMono::_register_borealis_backend()` calls the managed entry `Godot.Bridge.BorealisBridge.Initialize(nint functionTable, godot_string* borealisDir)` (see "Loading the managed renderer"), which loads `<borealisDir>/Iron.Borealis.dll` into the AssemblyLoadContext GodotSharp lives in (so it shares the initialized GodotSharp: the default context in the editor, the isolated context of the game assembly in an exported game) and calls `Iron.Borealis.Host.Register(functionTable, contentRoot, nativeDir)` by reflection; it returns 1 on success. modules/mono then calls `borealis_backend_set_paths()` and `borealis_backend_register()`. |

Without a registered backend 3D draws nothing and a warning is printed once.

`Iron.Borealis.csproj` references GodotSharp from `bin/GodotSharp/Api/Release/GodotSharp.dll` (or `-p:GodotSharpDll=`).
Without it `FrameReader.cs` and `Host.cs` are excluded so the engine independent part still builds (`IRON_GODOT` define).

## Threading and ownership

* Every backend call happens on the rendering thread, never concurrently. `Variant` pointers are valid only during the call
  (managed code must copy: `Godot.Variant.CreateCopyingBorrowed`).
* `BorealisRenderOutput.pixels` belongs to the backend and stays valid until the next `render()` or `shutdown()`; the engine
  uploads it immediately. Format 0 = RGBA16F, linear, scene referred (no tone mapping, no output encoding). Flag bit 0 =
  rows are bottom-up. The color row pitch is in bytes. Bit 1 (`BOREALIS_OUTPUT_FLAG_DEPTH`) indicates that a
  tightly packed reverse-Z depth plane follows the color rows, with one 32-bit float per pixel. Depth of field,
  SSAO, SSIL and SSR share this transfer. The compositor uses it internally. Spatial shaders cannot sample it.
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

Conventions: ids are positive integers chosen by the engine (0 or -1: none).
Resources are upserts: sent when they change, kept until freed. The managed model with per field docs is `FrameData.cs`.

```
frame = {
  size: [w, h],                   Size of the render target in pixels.
  region: [x, y, w, h] | null,    Sub rectangle to render into, else the whole target.
  camera: { world: mat, proj: mat, ortho: bool, near, far },   Godot projection (OpenGL clip space, y up).
  transparent: bool,              Transparent background: clear alpha 0, no sky.
  clear: [r, g, b, a],            Clear color of the render target.
  flipY: bool,                    The engine renders upside down for its targets (the compositor applies it).
  readDepth: bool,                Request a depth plane after the HDR color image.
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
                hints: { name: "source_color[,hint_...]" }, textures: { name: { id, srgb } } }          (textures changed)
MultiMesh   = { id, mesh: id, count, capacity, stride, hasColor, colorOffset, data: Float32Array }
Skeleton    = { id, bones: Float32Array }       12 floats per bone: the rows of a 3x4 matrix.
Instance    = { id, mesh: id, mm: id, mats: Int32Array, override: id, overlay: id, skel: id, alpha, layers,
                xform: mat, bw: Float32Array }
Light       = { id, type: 0 directional | 1 omni | 2 spot, xform: mat, color, energy, range, attenuation,
                spotAngle, spotAttenuation, size, shadow: bool, shadowOpacity, shadowBias, shadowNormalBias,
                shadowBlur, shadowMaxDistance, skyMode }
Environment = { bg, color, bgEnergy, sky: id, skyBasis: mat3, ambient: { source, color, energy, skyContribution, reflectionSource },
                tone: { mapper, exposure, white }, fog: { enabled, mode, color, energy, density, begin, end } }
```

### Textures

Borealis owns its textures (they are not GL handles), so the engine copies pixels from the GLES3 storage:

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
* Hints: the shader language keeps `source_color` of a sampler in `Uniform::use_color` and the other hint (`hint_default_black`,
  `hint_normal`, ...) in `Uniform::hint`; the pump used to read `hint` alone, so `srgb` was never true for a sampler. It now sends
  `srgb = use_color`, and `Material.hints[name]` lists every hint of a texture uniform, comma separated
  (`"source_color,hint_default_black"`; vector uniforms keep `"source_color"`). The managed side (`MaterialData.TextureIsSrgb`)
  takes either the flag or the hint, so a uniform with two hints is right whichever of them an engine reports. The sky
  panorama's special case ("always sRGB") is gone: `PanoramaSkyMaterial`'s `source_color, hint_default_black` now reads sRGB through
  the general path and a panorama without `source_color` reads as linear data.

### Output and compositing

The native side draws the image into the render target: `BorealisComposite::draw()` (`scene/borealis_composite.*`,
shader `scene/borealis_composite.glsl`).

* Size: the image has the size of `region` when the frame has one, else the size of `size`. An image of the size of the
  whole target is also accepted when a region is given: only the region part is used. Other sizes are scaled (linear
  filter), equal sizes copy 1:1 (nearest).
* Orientation: the compositor flips the image when `(!flipY) != bottom_up`. Row 0 of an upright image is its top; the
  render target of a window or viewport has row 0 at the top (the engine renders upside down, `flipY` true); an
  overridden color texture (XR) is not upside down (`flipY` false).
* When `Environment.glow_enabled` is true, the GLES3 compositor extracts highlights from the linear HDR 3D image
  before tone mapping. The HDR threshold and scale control the transition into glow. Bloom sets a minimum contribution
  even for dim pixels, and the luminance cap limits the influence of bright outliers.
  The first level has half the width and height of the source. Each successive level halves them again, producing a
  broader halo. The compositor approximates a tent filter with bilinear samples and combines seven weighted levels.
  Set `glow_normalized` to redistribute the weights proportionally when changing the blur profile.
  Adjust `glow_strength` for the combined glow levels and `glow_intensity` for the blended result. Additive, Screen, Soft Light and
  Replace use intensity. Mix interpolates with `glow_mix`. Replace displays the glow alone, useful for tuning the
  threshold. Use a 2D image texture to mask the glow. Viewport textures are excluded to avoid framebuffer feedback. RenderingServer can enable bicubic reconstruction. The pass does not process the 2D canvas.
* Tone mapping: the mapper (linear, reinhard, filmic, ACES, AgX), exposure and white of the frame's environment (none:
  linear, exposure 1), then the sRGB transfer function (not when the render target is HDR, `rendering/viewport/hdr_2d`, or
  an overridden XR texture), then the environment adjustments (brightness, contrast, saturation) on the clamped tone mapped color before the
  encoding (the stored brightness is already converted by the environment storage). Reinhard (extended, white squared),
  filmic and ACES follow Godot's tonemap shader, with the white of `environment_get_white()`. AgX is NOT this fork's
  allenwp curve (its shader source is not in the tree): it is a polynomial approximation, without white
  normalization.
* Background `BG_CANVAS` and `BG_KEEP`: what is in the render target is kept (copied to the intermediate buffer first) and
  the image is blended over it with its alpha, so the renderer has to output alpha 0 where nothing was drawn.
* Everything else replaces the target's pixels (alpha included, for transparent viewports).
* MSAA and 3D scaling are resolved by the engine after the compositing, like before.

### Camera exposure

Assign `CameraAttributesPractical` or `CameraAttributesPhysical` to `WorldEnvironment.camera_attributes` for scene
defaults. A resource on `Camera3D.attributes` overrides those defaults for that camera. Borealis applies exposure to
the 3D image before glow extraction and tone mapping. It leaves the 2D canvas unchanged.

* For fixed exposure, leave `auto_exposure_enabled` off and set `exposure_multiplier`. A value of 2 doubles the
  linear brightness. The compositor multiplies this by `Environment.tonemap_exposure` (1 without an environment).
  Enabling `rendering/lights_and_shadows/use_physical_light_units` also applies the resource's physical exposure
  normalization. A physical camera computes this from ISO sensitivity, aperture and shutter speed.
* With auto exposure enabled, the CPU samples up to 64 × 64 pixels of the raw linear HDR image per viewport.
  It uses the geometric mean luminance so a few bright pixels have less influence than with an arithmetic mean.
  Each viewport adapts independently over time. Increase `auto_exposure_speed` to shorten transitions and
  `auto_exposure_scale` to raise the target luminance. The manual multiplier still applies.
* The practical camera expresses the metering limits in ISO and the physical camera in EV100. Both resources
  convert their limits to luminance before passing them to the rendering server. The lower limit prevents
  excessive brightening in dark areas. The upper limit preserves bright scenes by limiting how far the camera
  can darken them.

### Screen-space ambient occlusion

Enable `Environment.ssao_enabled` to darken creases and contacts. Set `ssao_radius` in meters to match
the size of the gaps you want to shade. Raise `ssao_detail` to emphasize nearby features or
`ssao_horizon` to reduce darkening on flat surfaces. `ssao_intensity` scales occlusion and
`ssao_power` shapes the resulting contrast. Set `Viewport.debug_draw` to `DEBUG_DRAW_SSAO` to inspect
the effect with SSAO enabled. White means no occlusion.

The GLES3 compositor reconstructs normals from the visible depth buffer. It cannot see hidden or
off-screen geometry, and transparent surfaces can pick up occlusion from the background. SSAO
modulates the entire 3D image before exposure and glow, including direct lighting and emission.
`ssao_light_affect` and `ssao_ao_channel_affect` have no effect because the compositor receives
combined RGB. The effect requires a renderable half-float color attachment.

`RenderingServer.environment_set_ssao_quality` sets global quality. Very Low through High use
6, 10, 16 and 24 samples per occlusion pixel. Ultra uses 24 to 40 as `adaptive_target` rises from
0 to 1. Half resolution reduces the number of occlusion pixels to about a quarter. A single
depth-aware filter resolves the result at full resolution. `blur_passes` from 0 to 6 widens this
filter and `ssao_sharpness` controls how well it preserves depth edges. Use `fadeout_from` and
`fadeout_to` to fade the effect over a range of camera depths in meters.

### Screen-space indirect lighting

Enable `Environment.ssil_enabled` to add a single bounce of light before exposure. For example, put a brightly
colored wall next to a neutral floor and set `Viewport.debug_draw` to `DEBUG_DRAW_SSIL` to inspect the color
that reaches the floor. Adjust `ssil_radius` in meters to control the reach of the light and `ssil_intensity`
to scale its contribution. Increase `ssil_normal_rejection` to suppress transfer between parallel surfaces
and `ssil_sharpness` to reduce bleeding across depth edges.

The compositor samples the current frame's linear HDR color and estimates surface normals from visible
depth. It has no frame history. A light contribution can disappear when its source moves out of view
or behind another object. Transparent surfaces can contribute color at the depth of the geometry behind them.

SSIL runs in a separate pass and works with SSAO on or off. `RenderingServer.environment_set_ssil_quality`
uses the same sample counts, half-resolution option, filter widths and fade distances as
[SSAO](#screen-space-ambient-occlusion). The two effects have independent quality settings.

### Screen-space reflections

Enable `Environment.ssr_enabled` on the active environment. Borealis traces each reflected ray
against visible depth and refines intersections before sampling HDR scene color.
`ssr_max_steps` sets the maximum travel in pixels (1 through 512).
`ssr_depth_tolerance` sets the allowed depth error in meters. Tune `ssr_fade_in`
and `ssr_fade_out` to suppress hits near the start and end of a ray. The global
`RenderingServer.environment_set_ssr_half_size` option halves both dimensions
of the reflection buffer. A depth-aware filter limits bleeding across edges.

This approximation reconstructs normals from depth and applies a shared Fresnel response
to all depth-writing surfaces. It cannot distinguish material roughness or metallic settings.
Objects outside the view or behind another object cannot contribute. Transparent objects
can inherit reflections from geometry behind them. Run `python3 misc/iron/test_borealis_ssr.py`
to check reflection position, color and resolution changes.

### Depth of field

Use the same camera resource as for [exposure](#camera-exposure). For example, on a `CameraAttributesPractical`
resource, enable `dof_blur_far_enabled`, set `dof_blur_far_distance` to 5 meters, `dof_blur_far_transition` to
2 meters and `dof_blur_amount` to 0.25. The background starts to blur at 5 meters and reaches an 8-pixel
radius at 7 meters. Enable `dof_blur_near_enabled` separately for foreground blur. On a `CameraAttributesPhysical`
resource, set `frustum_focus_distance` to the subject distance. Focal length and aperture influence the blur.

Borealis requests a 32-bit depth value per pixel alongside HDR color when blur is enabled. The compositor
reconstructs perspective or orthographic depth and gathers samples in a spiral before exposure and glow
extraction. The radius is capped at 32 source pixels. This screen-space approximation uses opaque depth,
including alpha cutouts that write depth. Transparent surfaces can take on the blur of objects behind them.
Debug draw modes skip the effect. The 2D canvas stays sharp.

Use `RenderingServer.camera_attributes_set_dof_blur_quality` to choose 8, 16, 24 or 32 surrounding samples
and optional per-pixel jitter. Higher counts reduce sampling artifacts at a higher rendering cost.
`RenderingServer.camera_attributes_set_dof_blur_bokeh_shape` selects square, hexagonal or circular highlights.
These settings affect all cameras.

### Output

`render()` fills `BorealisRenderOutput` (above) and `BorealisRenderStats { calls, primitives, shadow_objects, shadow_calls,
shadow_primitives }`: calls and primitives count the main pass (triangles, lines, points); shadow passes are counted apart;
shadow_objects counts objects casting a shadow once per shadow casting light. The engine copies them to
`RenderingServer.viewport_get_render_info`.

Additions of the managed core (additive, ABI unchanged): the output image has the size of `region` when the frame has one
(else the frame size), so the compositor draws it into the region as is. Managed `RenderResult.ShadersPending` is true while
Borealis still compiles shaders; the frame then shows stand-in surfaces, and the host keeps rendering until it clears (the
harness waits for it).

### Wire types (what the engine sends)

The Dictionary uses these Variant types, so the managed reader needs no knowledge of Godot math types:

| Value | Wire type |
|---|---|
| `size` `[w, h]`, `region` `[x, y, w, h]` (absent or `null` for none) | `PackedInt32Array` |
| Matrices (`camera.world`, `camera.proj`, `instance.xform`, `light.xform`, `moved.xforms`) | `PackedFloat32Array`, 16 floats, column-major; a `Transform3D` is expanded to 4x4 (fourth column 0, 0, 0, 1) |
| `env.skyBasis` | `PackedFloat32Array`, 9 floats, column-major |
| Colors (`clear`, `env.color`, `ambient.color`, `fog.color`, `light.color`), also `Material.params` of type color | `PackedFloat32Array`, `[r, g, b, a]`, the engine's sRGB space |
| `Material.params` of type Vector2/3/4 and Vector2i/3i/4i | `PackedFloat32Array` (the integer vectors converted to floats); bool, int and float stay scalars |
| Surface arrays `pos`, `nrm`, `col`, `uv`, `uv2`, `aabb` and `morph` `pos`/`nrm` | flat `PackedFloat32Array` (3, 3, 4, 2, 2, `[x, y, z, sx, sy, sz]` floats per entry); `tan` (4 floats per vertex) and `weights` already are `PackedFloat32Array`; `bones` and `idx` are `PackedInt32Array` |
| `Texture.data` | `PackedByteArray` |
| `time` | `float` |

Surfaces that cannot be drawn (no vertices, 2D vertices) are `null` entries of `Mesh.surfaces`, so surface indices match
the instances' `mats`.

### Textures, the engine side

`RasterizerSceneBorealis` reads the pixels of a texture from the GLES3 storage the first time a material or sky uses it
(`texture_2d_get`, `texture_2d_layer_get` per layer or cube face, `texture_3d_get`) and converts them with
`borealis_pack_images()`: compressed images are decompressed, float formats become `rgba16f`, everything else `rgba8`. A
texture is sent again when `GLES3::Texture::version` changes (set data, replace); viewport textures (render targets)
change without notice and are copied again every 30 frames. Proxy textures resolve to the texture behind them. The texture
`srgb` flag is true once a material samples it with the `source_color` hint. Texture ids come from their own pool and are
freed through `freed.textures` after the engine freed the texture (checked every 120 renders).

Extension (additive, optional): `Material.textures[name]` also carries `filter` (`ShaderLanguage::TextureFilter` of the uniform: 0 nearest, 1 linear, 2 nearest mipmap, 3 linear mipmap, 4 nearest mipmap anisotropic, 5 linear mipmap anisotropic, 6 or -1 the project default) and `repeat` (`ShaderLanguage::TextureRepeat`: 0 disabled, 1 enabled, 2 the project default, repeat; shaders have no mirrored repeat), the sampler state of the shader uniform. `Materials.cs` (`SamplerSlot`) makes one Borealis sampler per filter and repeat (nearest and linear without mipmaps, the mipmap variants with, clamp or wrap), and sets its bindless slot plus one in the standard shader's `IronSampler` (shader patch 0015) which the shader uses for every texture it samples (colour, normal, metallic, roughness, occlusion, emission; also the fallback/ShaderMaterial texture). A BaseMaterial3D has one filter and repeat for all its textures; a shader material takes the first texture's. The project default filter, anisotropic filters with repeat leave `IronSampler` 0 (the shader's own anisotropic or trilinear wrapping samplers).

The second uv set: `ambient_occlusion` (`ao_on_uv2`) and `emission_on_uv2` turn on the standard shader's `F_SECONDARY_UV` and read
the mesh's `uv2` (harness: emission, also on a vertex-coloured material; the occlusion path is not checked by a test). A mesh without `uv2` repeats `uv`. Both shaders take the switches.

### Settings

`settings` (and the dictionary given to `initialize()`) carries the `rendering/borealis/*` project settings, keys without the
prefix, all restart-required and registered in `servers/rendering/rendering_server.cpp` (documented in
`doc/classes/ProjectSettings.xml`):

| Key | Type, default | Meaning |
|---|---|---|
| `shadow_filter` | int 0 to 2, 1 | 0 hard, 1 PCF, 2 soft |
| `max_shadowed_directional_lights` | int 1 to 4, 2 | Directional lights that cast shadows |
| `reflection_resolution` | int 256 to 2048, 256 | Size of the reflection cube generated from the sky |
| `validation` | bool, false | Vulkan validation layer when installed |

`FrameReader.ReadSettings` accepts both the snake_case and the camelCase spelling of a key. Keys are sent as `settings` in every frame and to `initialize()`. Extend this list when adding some.

## Loading the managed renderer

drivers/ cannot call into .NET. modules/mono does it in `GDMono::initialize()` right after GodotPlugins started
(`_register_borealis_backend()`), for the editor and exported games, unless the display server is headless or the rendering
driver or method is `dummy`:

1. It looks for `Iron.Borealis.dll` in `<editor dir>/GodotSharp/Borealis` (where `build_assemblies.py` installs it), then
   `<Resources>/GodotSharp/Borealis` on macOS, then `<data folder of the exported game>/Borealis`. None found: nothing is
   registered (3D draws nothing, one warning at the first 3D render).
2. It calls the managed callback `BorealisBridge_Initialize(functionTable, borealisDir)` (a new entry of
   `GDMonoCache::ManagedCallbacks`, implemented by `Godot.Bridge.BorealisBridge` in GodotSharp). This is the entry the
   contract calls `GodotPlugins.InitializeBorealis`: it lives in GodotSharp rather than GodotPlugins because exported
   games start through the generated `GodotPlugins.Game.Main`, which has no GodotPlugins.dll, while both paths build the
   same `ManagedCallbacks`. It loads `<borealisDir>/Iron.Borealis.dll` into the AssemblyLoadContext of GodotSharp (the default one in the editor; in an exported game the isolated context of the game assembly, where the default context would load a second, never initialized GodotSharp whose native callbacks are null and crash at the first Variant copy), resolves the
   vendored assemblies next to it, and calls `Iron.Borealis.Host.Register(functionTable, <borealisDir>/game,
   <borealisDir>/game/bin/<linuxsteamrt64|win64|osxarm64>)` by reflection.
3. On success it calls `borealis_backend_set_paths()` (content root `<borealisDir>/game`, native dir as above, cache dir
   `<editor cache dir>/borealis` in the editor and `<user data dir>/.borealis` in games) and `borealis_backend_register()`.

`initialize()` of the backend is called lazily by the rasterizer at the first 3D render (GL context current, rendering
thread), `shutdown()` when the rasterizer is finalized. `RenderingServer.get_renderer_features()` reports `borealis`
(compatibility renderer active) and `borealis_backend` (a backend is registered), and reports the 3D features as
supported only when a backend is registered.

## Testing the native side

`BorealisTestBackend` (`borealis_test_backend.*`) is a backend that renders no scene but returns a known image: a gradient
(R up to 2.0 in linear values, G from the top row to the bottom, B 0.25), the same stored bottom-up, or a constant color.
In debug builds the rasterizer registers it when no backend is registered and `IRON_BOREALIS_TEST_BACKEND` is set to
`gradient`, `gradient_bottom_up` or `constant:R,G,B`. It prints `BOREALIS_TEST` lines (initialize, one per frame with what
the pump sent, shutdown).

* `bin/<editor> --headless --test --test-case="*Borealis*"`: backend registry, texture packing, test backend, compositor
  geometry (region, flip). (`tests/servers/rendering/test_borealis_native.cpp`)
* Run `python3 misc/iron/test_borealis_glow.py` to check HDR glow in rendered frames.
* Run `python3 misc/iron/test_borealis_exposure.py` to check manual and automatic camera exposure.
* Run `python3 misc/iron/test_borealis_ssao.py` to check screen-space ambient occlusion.
* Run `python3 misc/iron/test_borealis_ssil.py` to check screen-space indirect lighting.
* Run `python3 misc/iron/test_borealis_focus.py` to check depth of field.
* `python3 misc/iron/run_borealis_native_test.py`: runs a project under Xvfb with the test backend and compares the
  captured pixels with the tone mappers, exposure, white, adjustments and orientation computed in Python; also checks that
  without a backend nothing is drawn and one warning is printed. The compositor region is covered by the unit test of
  `compute_mapping` only, not end to end.

Additive setting of the materials track: `texture_retain_bytes` (`RendererSettings.TextureRetainBytes`, default 512 MB).
Materials repack Godot textures on the CPU (normal + roughness, albedo + metalness, channel extraction, emission), so the
RGBA8 pixels of textures that materials read are kept. Over the budget the largest sRGB textures go first, then the rest,
with a warning; a material whose texture lost its pixels draws that texture as bound without repacking.

## Extending the contract

Only additively: new optional dictionary keys (readers must tolerate their absence), new fields at the end of structs only
with an `abi_version` bump. Document every extension here.

Extensions so far: `borealis_backend_set_paths()` / `borealis_backend_get_paths()` (`BorealisBackendPaths`, where the
backend finds its content), `filter` and `repeat` in `Material.textures[name]`, the wire types table, the region and
output size rules above.

## Materials (BaseMaterial3D)

`Materials.cs` parses the Godot shader code of a StandardMaterial3D / ORMMaterial3D (`MaterialInfo`) and maps it onto the
Iron-owned standard surface (`shaders/standard.shader` features and fields); `MaterialTextures.cs` repacks the textures into
the layouts Borealis expects (hemi-octahedral normal + roughness, colour alpha as metalness, ...). Mapping:

* albedo colour / texture, `uv1_scale` / `uv1_offset`, `unshaded` (F_UNLIT), `fog_disabled`, metallic, roughness (+ channel
  texture), normal map (+ scale; green flipped for Borealis, tangents computed when the mesh has none), emission (+ energy,
  add or multiply), ambient occlusion (+ light affect), ORM textures.
* alpha blend (F_TRANSLUCENT), subtract (reverse subtract of colour times alpha) and multiply (destination times colour) through `IronSubtractBlend` / `IronMultiplyBlend` (patches 0014 and 0015), alpha scissor (F_ALPHA_TEST), additive (F_TRANSLUCENT + F_ADDITIVE_BLEND), cull disabled
  (F_RENDER_BACKFACES), cull front (mesh with reversed winding).
* `next_pass` chains (up to 8) and the instance overlay are extra mesh objects drawn after the surface (render order =
  material priority + pass index); they cast no shadows. The instance material override replaces the surface material.
* Other shaders (gizmos, grids, selection): first colour parameter, first texture parameter, unshaded; shaders that write
  POSITION are hidden.

StandardMaterial3D and ORMMaterial3D support independent triplanar projection on UV1 and UV2.
Set the three-component scale and offset in metres and use blend sharpness to control
transitions between axes. Object projection uses the original mesh before skinning.
World projection stays anchored as the object moves. The material blends packed normal
textures before decoding them in the mesh tangent frame. The depth-only opacity path
still uses mesh UVs, which can give alpha-cutout shadows a different silhouette.
Run `python3 misc/iron/test_borealis_triplanar.py` to check projection and updates.

Enable Heightmap with a UV1-mapped 2D texture. Simple parallax applies
an offset based on the red channel and the viewing angle. Deep parallax marches
between the minimum and maximum layer counts (1 through 64) and interpolates
the depth crossing. Texture inversion, signed scale and tangent flips are
supported. Height mapping affects surface shading. Geometry, collision,
silhouettes and shadow depth stay unchanged. UV1 triplanar disables the
effect. Run `python3 misc/iron/test_borealis_height.py` to measure the shift
on a tilted plane, including after in-place ImageTexture updates.

Unsupported (silently approximated or warned once): clearcoat, rim, anisotropy, subsurface, backlight,
refraction, specular / metallic_specular, `shadows_disabled`, depth draw / test flags,
alpha of the albedo with alpha scissor, linear (non source_color) textures bound as sRGB by the fallback.

AreaLight3D (`area_lights`) emits along local -Z. Borealis samples the rectangle on a
3 by 3 grid and bins each sample as a wide spotlight. Each sample follows the same range
and distance attenuation as a local light. Energy normalization keeps the total fixed.
When normalization is disabled, power scales with the rectangle's area in square metres.
An optional static 2D texture is reduced to nine linear RGB samples on first use and
when its version changes. Render targets are excluded. Thin strips of light may be lost,
and highlights may resolve into distinct points close to the emitter. Area shadows are
unsupported. Run `python3 misc/iron/test_borealis_area.py` to verify the rendered light.

Lights track: the diffuse term is Lambert (shader patch 0007), so a white surface facing a Godot energy 1 light reads 1.0.

## Supported

What the renderer draws today (the sections below give the details; `RenderingServer.get_renderer_features()` reports these as
`true`, and every entry as `false` under the headless display server, the `dummy` rendering method, or when the managed renderer
could not be loaded):

* Lights (`Lights.cs`, "Lights"): directional (3 cascade shadow map fitted to the view; at most
  `rendering/borealis/max_shadowed_directional_lights` shadowed directional lights, default 2, the others light without shadow),
  omni and spot lights with shadow maps, shadow bias, blur and opacity, light colour and signed energy,
  Godot's falloff and spot cone, `skyMode` of directional lights. `lights_directional`, `lights_omni`, `lights_spot`,
  `shadows_directional`, `shadows_positional`.
* Environment (`EnvironmentState.cs`, "Environment"): clear and custom colour backgrounds, the sky background (`ProceduralSkyMaterial`,
  `PhysicalSkyMaterial`, `PanoramaSkyMaterial`), canvas and keep (cleared to transparent), ambient light (colour, sky or background
  sourced, sky contribution, energy), reflections and directional sky ambient from a sky probe, linear (depth) and exponential fog,
  HDR glow in the GLES3 compositor, tone mapping (linear, Reinhard, Filmic, ACES, AgX) with exposure and white, and
  the environment's brightness, contrast and saturation adjustments. Assign a gradient or 2D texture
  to Environment.adjustment_color_correction for three independent curves along the middle row.
  Use a 3D texture for trilinear color grading with red, green and blue on X, Y and Z respectively.
  Values are linear RGB after tone mapping and adjustments, before display encoding. Use a regular
  texture, since render targets are skipped. Run `python3 misc/iron/test_borealis_lut.py` to test both forms.
  `sky_procedural`, `sky_physical`, `sky_panorama`, `ambient_light`, `reflections_from_sky`, `fog`, `glow`, `tone_mapping`.
* The native compositor applies [camera exposure](#camera-exposure), including per-viewport auto exposure (`auto_exposure`).
* The compositor supports [depth of field](#depth-of-field) (`depth_of_field`),
  [screen-space ambient occlusion](#screen-space-ambient-occlusion) (`ssao`) and
  [screen-space indirect lighting](#screen-space-indirect-lighting) (`ssil`).
* Meshes ("Geometry"): surfaces with positions, normals, tangents, colours (per vertex), the first UV set, indices, CPU skinning
  (`mesh_skinning`), blend shapes (`blend_shapes`), `MultiMesh` with per-instance colour (`multimesh`, which also carries CPU
  particles: `cpu_particles_3d`), line and point primitives (`line_and_point_primitives`), billboards (Enabled, Y-Billboard, keep
  scale; their shadows too) and per-instance transparency.
* Materials ("Materials"): `StandardMaterial3D` / `ORMMaterial3D` (`material_base_material_3d`) with albedo, metallic, roughness,
  emission, normal map, ambient occlusion, ORM textures, `uv1` scale and offset, alpha blend, alpha scissor, additive, cull modes,
  unshaded, fog disabled and `next_pass` chains; `material_transparency` is the per-instance alpha, `visibility_range_fade` the
  fade of parent instances and `VISIBILITY_RANGE_FADE_SELF`, both applied as an opacity.
* Textures ("Textures"): 2D (with mips) and 3D engine textures, copied from the GLES3 storage once per colour space.
* Per-instance state (`RenderGeometryInstanceBase`): transform, material override and overlay, surface materials, skeleton, blend
  shapes, `GeometryInstance3D.transparency`. The other per-instance settings of the `RenderingServer` API (sorting offset, LOD bias,
  double sided shadows, instance shader uniforms, baked light and dynamic GI flags, teleport) are accepted and ignored.
* Debug draw (`Viewport.debug_draw`): normal, wireframe (`debug_draw_wireframe`), unshaded (`debug_draw_unshaded`), SSAO, SSIL and overdraw
  (`debug_draw_overdraw`, an approximation: the environment is dropped from the frame).
* Statistics: `viewport_get_render_info` and the render monitors of `Performance` work for 3D (objects, primitives and draw calls
  of the main pass and of the shadow passes).

## 3D GPU particles

For `GPUParticles3D` (`gpu_particles_3d`), assign a `ParticleProcessMaterial` and at least one draw pass mesh.
GLES3 simulates the particles with transform feedback. For each camera, it builds aligned instance transforms
without advancing the simulation again. Local particles follow the emitter's transform. World-space particles
keep their world positions when the emitter moves.

GLES3 and Borealis do not share GPU buffers. For each view in which an active emitter is visible,
`ParticlesStorage::particles_get_instances_3d` synchronously reads back its full instance buffer. It removes
inactive slots and passes each active particle's transform and process colour to Borealis. Each mesh draw pass
uses a separate `MultiMesh` with the same per-view data. Additional passes reuse the readback. Additional views
repeat it and can stall rendering. Lower `amount` to reduce the readback size. Lowering `amount_ratio` alone
leaves the buffer size unchanged.

Manual emission through `emit_particle()` is supported in 3D only. Switching to manual emission stops automatic
emission and clears the previous simulation. Each emitter can queue up to `amount` particles per simulation
update. Calls beyond that limit are ignored. When the emission cursor wraps, new particles replace the oldest slots.

### 3D sub-emitters

Set the source's `sub_emitter` path to a second GPUParticles3D. Linking switches the target to manual emission. Use ParticleProcessMaterial's start, end, collision or constant mode, or call `emit_subparticle()` in a particle shader. One source slot can send one distinct payload per simulation step. Repeating that payload increases the burst count. A different second payload returns false. Calls without a linked target return false. Custom shaders can use up to four USERDATA slots with sub-emission.

Each linked source adds six vec4s per slot and a synchronous readback per simulation step. The child consumes requests on its next update, capped by its amount. Position, basis and velocity are converted between the two simulation spaces. Set both visibility bounds to cover the effect. Linking a cycle is rejected. 2D sub-emitters remain unsupported.

### Collisions and attraction

The `particle_collision` renderer feature covers sphere and box shapes. Each `GPUParticles3D` emitter can
use up to 32 colliders and 32 attractors across both shapes. Use `GPUParticlesCollisionSphere3D` or
`GPUParticlesCollisionBox3D` for contact, and
`GPUParticlesAttractorSphere3D` or `GPUParticlesAttractorBox3D` to pull or push particles. The field must
be visible and its `cull_mask` must overlap the emitter's `layers`. Keep the emitter's `visibility_aabb` large
enough to cover the particles' paths. Both local and world-space particles can interact with these fields.

With `ParticleProcessMaterial`, set `collision_mode` to `COLLISION_RIGID` or `COLLISION_HIDE_ON_CONTACT`.
Set `attractor_interaction_enabled` to control attraction independently. A custom particle shader can read
`COLLIDED`, `COLLISION_NORMAL`, `COLLISION_DEPTH` and `ATTRACTOR_FORCE` in `process()` and implement its own
response. A physics body needs a particle collider child to affect the simulation.

The 3D simulation ignores SDF and heightfield colliders and vector field attractors. Trails remain unsupported. Draw passes do not receive per-particle custom shader data or sprite animation frames.
`GPUParticles2D` continues to use the canvas renderer and its existing 2D collision path.

### Decals

The scene culler sends visible decal boxes to the Borealis light binner. Projection is along local negative Y. Albedo and emission use sRGB textures. Normal and ORM textures are linear and require an albedo mask. Receiver layers, modulation, albedo mix, distance, depth and normal fading are evaluated per view. The camera's visibility mask selects projectors independently of each projector's receiver mask. The limits are 1024 projectors per view and 64 per cluster. Overlapping boxes are ordered by instance ID. A non-default mesh layer uses per-object parameters and may reduce batching. Shear is approximated by an orthogonal frame. Filtering uses the Borealis sampler.

## Not supported

Reflection probe, lightmap, VoxelGI and fog volume instances keep only their base.
They have no instance data, spatial index entry, pairing or per-frame processing. The `RenderingServer` accepts
and ignores calls that configure them. `get_renderer_features()` reports the feature names below as `false`.

* Global illumination and baked light: SDFGI (`sdfgi`), VoxelGI (`voxel_gi`; `VoxelGI.bake` and the SDF baking of
  `GPUParticlesCollisionSDF3D` are gone, the nodes load old scenes and report that they have no effect), lightmaps
  (`lightmaps`, `lightmap_baking`, `bake_render_uv2`), reflection probes (`reflection_probes`).
* Volumetrics: fog volumes (`fog_volumes`) and volumetric fog (`volumetric_fog`).
* Unsupported post-processing features include TAA (`taa`), FSR (`fsr`) and multiview/XR (`multiview_xr`).
* Shaders: the screen and depth textures of shaders (`screen_texture`, `depth_texture`) and the translation of `ShaderMaterial`
  code (`shader_material_translation`): arbitrary spatial shaders fall back to their first colour and first texture parameter
  (unshaded; shaders that write `POSITION` are hidden). The shipped modules do not use screen or depth textures: `WaterVolume3D`
  draws an animated, alpha blended `StandardMaterial3D` surface over a tinted volume, `VolumetricSmoke3D` draws its density grid
  as camera facing soft puffs, and `WorldScape3D.get_intersection()` always raymarches the height data. Neither water nor smoke
  intersects with the scene geometry. Borealis surface shaders (`.shader`, Slang) are the way to write custom shading.
* Lights: area light shadows, light projector textures (`light_projectors`), per-light and camera cull masks
  (`light_cull_masks`: layer masks are not applied), shadow normal bias and light size (soft shadow radius),
  more than 9 directional lights.
* Rendering server: `render_material` (`render_material`), sky and environment panorama baking (`sky_panorama_baking`), occlusion
  culling debug (`occlusion_culling_debug`), stencil modes (`stencil`), alpha to coverage (`alpha_to_coverage`), every debug draw
  mode other than normal, wireframe, unshaded, SSAO, SSIL and overdraw (`debug_draw_other_modes`: they render like the normal mode).
* Materials (`BaseMaterial3D` features approximated or ignored, each warned once): clearcoat, rim, anisotropy,
  subsurface, backlight, refraction, specular / metallic_specular, `shadows_disabled`, depth draw
  and test flags, alpha of the albedo with alpha scissor.

Limits of what is drawn:

* Cube and array textures are not uploaded (warned once).
* No `night_sky` or star fields; the sky is never fogged.
* Borealis has no shadow-only objects, except the billboard shadow quads: a caster that is in the light's caster list but not in
  `visible` is drawn too if it lies inside the camera frustum. The engine's `visible` list already drops frustum-culled casters, so
  this only affects occlusion-culled ones. Per light caster lists are merged into one per object `CastShadows` (an object casts for
  every shadow casting light if any list names it).
* Skinned meshes are rebuilt on the CPU per pose change (no GPU skinning pass); alpha is ignored on lines.

## Lights

`Lights.cs` maps Godot's lights. Units and mapping (measured by the harness, `LightSuite.cs`, against Godot's formulas):

* Colour is the sRGB light colour in linear times energy. A Godot energy 1 light gives radiance 1 on a white diffuse surface
  facing it: for suns and for omni/spot lights at one metre (`SunScale`, `LocalScale` = 1).
* Falloff: Godot's `(1 - (d/range)^4)^2 / d^attenuation`, d in metres, any attenuation exponent. Borealis' own falloff
  (`1/(a d + b d^2) - bias`) cannot express it, so the vendored shaders carry a recorded patch
  (`thirdparty/borealis/patches/0007-godot-light-model.patch`): a negative falloff bias in the packed light selects Godot's falloff, with
  the exponent, 1/range and minus 1/(length of a metre) in the linear, quadratic and bias fields (`Lights.cs`, `Setup`).
* Spots: `ConeOuter` = spot angle; the cone profile is Godot's `1 - rim^e` (rim = (1 - cos) / (1 - cos outer), e = spot attenuation), selected
  by a negative cone ramp in the packed light (same patch).
* Diffuse: Lambert (`N.L`) instead of Borealis' `N.L^n (n+1)/2` (n from the roughness), same patch: Godot lights a diffuse
  surface that way, and the harness reads Godot's formula within 1 percent plus 0.01 at 0 to 3 m for every exponent (`--frames`, "positional lights").
* Directional: the first light that casts shadows is the sun (3 cascades up to the largest of `shadowMaxDistance` and the camera far plane, map size from
  `directionalShadowSize`); the others are `ExtraSuns` (at most 8, one orthographic map each; shadows for the first
  `max_shadowed_directional_lights - 1` of them). `skyMode` sky-only suns do not light; light-only suns are not given to the sky
  (`LightState.Suns` is the list the environment track reads for the procedural sky).
* Shadow parameters: `shadow_filter` 0/1/2 maps to Borealis filter 1/2/3; `shadowBlur` 1 (default) is hardness 0.5; `shadowBias` above
  Godot's default 0.1 adds 0.0005 per unit as a depth compare offset (about 5 or more loses the shadow of a floor
  caster); `shadowOpacity` below 1 splits the light into a shadowed share and an unshadowed share (an extra sun or a second light).
* The unshaded debug draw mode (`frame.debug` 1) skips every light and shows albedo (white ambient, applied after the environment).
* `Space.Projection` now gives a perspective clip `w` equal to the view depth in inches (Borealis' light clusters and depth
  reads depend on it; before this, lights whose radius did not reach the camera were culled).

## Environment

`EnvironmentState` (managed, with `Sky.cs` and `SkyModel.cs`) maps the frame's `Environment` onto `SceneLighting` and
`RenderView`; `SceneRenderer.cs` only calls it. Semantics follow Godot.

* Background: 0 clear colour and 1 custom colour clear to the colour times `bgEnergy`; 2 sky draws the sky; 3 canvas and 4 keep
  clear to alpha 0. `transparent: true` clears to alpha 0 and draws no sky. The output is linear HDR, tone mapping is the
  native composite's job: `RenderResult.ToneMapper`, `Exposure` and `White` forward `tone` (additive fields, nothing in the
  frame contract changed). The managed renderer keeps `ToneMapScalar` at 1. The native compositor applies camera
  exposure once to the linear output.
* Sky: `ProceduralSkyMaterial` and `PhysicalSkyMaterial` are drawn by `shaders/iron_sky_godot.shader` (feature `F_MODEL` 0 or
  1; up to four sun discs from the directional lights whose `skyMode` is not light only, the optional cover texture, exposure and
  energy through `SkyTint`). `PanoramaSkyMaterial` goes through `iron_sky_panorama.shader`, which samples the equirectangular
  image directly (no cube conversion; `F_SRGB` marks 8 bit sRGB images). `skyBasis` is `SceneLighting.SkyRotation`.
  `SkyModel.cs` is the CPU evaluation of the same formulas, used for ambient and by the tests. Colours are linear radiance.
* Ambient and reflections: source 0 background, 1 disabled, 2 colour, 3 sky. The sky (when it lights or is reflected) becomes a
  reflection probe (`SkyProbe.cs`): a 64 texel cube map made on the CPU from the sky's radiance, uploaded as RGBA16F with five prefiltered
  levels (64, 32, 16, 8, 4 texels a face; the last is the cosine convolved irradiance), held by one `EnvMapObject` with bounds far wider than
  any scene. Borealis' lighting reads it per pixel: diffuse from the last level (directional irradiance, like Godot's sky ambient),
  specular from the level `sqrt(roughness) * 5` times the BRDF factor. The probe's tint is the background energy, the last level is
  times the ambient energy, the sky contribution `m` is `AmbientColor.a = 1 - m` (the flat ambient colour fills the rest), and the sky's
  rotation turns the probe, not the cube. The cube is rebaked (about 10 ms) only when the sky, its suns or the energies change.
  `reflectionSource`: sky always reflects, background reflects when the background is the sky, disabled leaves the glossy levels black
  (the diffuse level stays; roughest surfaces read it as their reflection); a colour background has no reflection (nothing to reflect).
  If the probe cannot be made the old flat ambient (the sky's mean) is used. Two additions to the vendored tree make it work
  (`patches/0008`): sampled cube textures can be created with data, and the BRDF lookup table the shaders need
  (`textures/dev/ggx_integrate_brdf_lut_schlick.vtex`, not in the vendored content, which made every probe reflection black) comes from the host
  (`BrdfLookup`, integrated on the CPU at start). The sun's disc is left out of the cube (the sun is a light); its corona is in.
  Godot's ambient energy multiplies the sky ambient too.
* Fog: Godot's two modes. Exponential is `1 - exp(-d * density)`, depth fog ramps from `begin` to
  `end`; distances are converted to inches. The sky is not fogged.
* `env = null` (the overdraw debug view) renders with a neutral background and white flat ambient as an approximation.
* A sky material's shader compile is asynchronous like the surfaces'; `ShadersPending` covers it. The shader must call
  `Fog::ApplySky`: without a use of the fog include the pixel stage fails to compile (the fog header's macros are not defined).

## Geometry

`GeometryFeatures.cs` (`GeometryState`, `SceneRenderer.Geometry`), `Lines.cs`, `MaterialVariants.cs`, `shaders/iron_line.shader`,
checked by `--geometry` (`tests/Iron.Borealis.Harness/GeometrySuite.cs`, pixel checks, 40). Hooks in the shared files, all one line each:
`InstanceTable.Build` calls `Geometry.PostBuild`/`BuildMultiMesh`, `Move` calls `Geometry.Moved`, `Release` calls `Geometry.Release`;
`SceneRenderer` calls `Geometry.Flush()` once per frame after the upserts and sets `RenderView.Wireframe` from `frame.debug`.

* Lines, line strips and points: Borealis meshes have no line topology and a standalone shader gets no object transform, so they are
  screen-space quads (1.5 px lines, `point_size` points, min 2 px) built on the CPU in world space and rebuilt when the instance
  moves. `iron_line.shader` is a standalone module (not lit, fogged); the colour is the material colour times the vertex colour.
* MultiMesh: one `MeshObject` per placement and surface (`InstancedMeshObject` is opaque-only and cannot skin); 12-float rows and
  optional colour (the instance `Tint`); count and capacity changes are followed; `Instance.alpha` multiplies the colour alpha.
* CPU skinning (top 4 weights, as `bridge.js` `topWeights`) and blend shapes (relative and normalized) rebuild the mesh
  (`pooled: false`) when the skeleton or the weights change.
* Instance alpha below 1 (and visibility-range fade, which arrives as `alpha`) uses a translucent copy of the material:
  `MaterialTable.Entry.ForceTranslucent` makes `Apply` set `F_TRANSLUCENT`; a material track that rewrites `Apply` must keep that.
* Wireframe debug draw: `RenderView.Wireframe` draws lines with each material's own pixel shader (patch 0016: material colour, as Godot's; Borealis' tools stage drew constant white) and `SceneRenderer` turns the depth prepass off for it: the prepass filled the faces, so back lines were hidden and front lines z-fought into the dashes that were first taken for a lavapipe artifact. Lines are 1 px.
* Additive API: `BorealisDevice.CompileSurface(shader, out error)` forces a surface compile (surfaces otherwise draw stand-ins).
* `Backend.CreateMaterial(name, "shaders/x.shader")` makes a material of a game surface shader. The colour overload of `BackendDevice` is `CreateColorMaterial` (patch 0013; it used to be a `CreateMaterial( string, Color )` that hid the shader path overload, took the path as a colour and silently made a standard material, which is why vertex colours drew black before).

Known gaps:

* Billboards (Enabled, Y-Billboard, keep scale) turn per frame on the CPU (`InstanceTable.ApplyBillboards`, Godot's matrix),
  deformed (skinned or blend shape) meshes included (harness: "billboard of a deformed mesh"). The shadow is a second, shadow-only
  object (`InstanceTable.Part.Shadow`, `GameLayers = false`) that faces the primary shadow light (`LightState.ShadowLight`: the
  first shadowing sun, else the first shadowing light) instead of the camera, as in Godot, where the billboard vertex code turns the
  object to whichever camera renders the pass (a shadow map is rendered with the light as camera). With several shadowing lights
  the one chosen is used for all of them. That quad cuts the drawn quad (they face different ways), which would shadow part of
  the billboard itself (a dark diagonal on parity scene mat_billboard), so the shadow object is moved behind the drawn one along
  the light by its bounding radius; the shadow on the ground slides by that much. Godot's own handling of this is unverified.
* The sky probe's lobes are fixed Phong approximations of GGX (exponents over the levels 81, 16, 1) on a 64 texel cube: mirror reflections of a
  detailed panorama are softer than a 256 texel PMREM, and sun discs are not reflected.
* Layer masks are not applied: the camera cull mask is not part of the frame contract (applied "if sent" once it is).

## Export

The .NET export plugin (`ExportPlugin.CopyBorealis`, Windows, Linux and macOS) copies the editor's `GodotSharp/Borealis` folder into
the publish output, so it ships beside the game's assemblies:

```
game.x86_64, game.pck
data_<Project>_linuxbsd_x86_64/          (macOS: Contents/Resources/data_...)
  <Project>.dll, GodotSharp.dll, <runtime>...
  Borealis/
    Iron.Borealis.dll, Borealis*.dll, ...  the managed renderer and the vendored assemblies
    game/                                  content root: core/ iron/ shaders, thirdpartylegalnotices
    game/bin/linuxsteamrt64/               Slang libraries (win64, osxarm64 on the other platforms)
```

With `dotnet/embed_build_outputs` the same tree is packed in the pck (`res://.iron/mono/publish/<arch>/Borealis/...`) and extracted
with the assemblies to `<cache>/data_<Project>_<platform>_<arch>` on the first run (Borealis needs real files), so the lookup is the same.
At run time `GDMono::_register_borealis_backend()` looks in `<exe dir>/GodotSharp/Borealis` (editor), `<Resources>/GodotSharp/Borealis`
(macOS), then `<data folder>/Borealis`. The shader cache is written to `user://.borealis` (never into the game folder).
The template needs nothing special: `scons target=template_debug` (or release) with the module mono on registers the same backend; none
of the loading code is `TOOLS_ENABLED` only. The Slang libraries copied are those of the editor's own platform, so a cross-platform export
needs that platform's `game/bin/<native>` folder put in the editor's `GodotSharp/Borealis` first.

A template without the .NET module, a game without its data folder, or a missing or unloadable `Borealis` folder does not crash: the
game runs, and `RasterizerSceneBorealis` prints one `ERROR:` ("no 3D renderer backend is registered") at the first 3D render.

`python3 misc/iron/test_borealis_export.py [--template <template_debug binary>] [--embed] [--check-missing]
[--rendering-driver vulkan --env LIBGL_ALWAYS_SOFTWARE=1]` writes a C# project with the scene of `run_borealis_render_test.py`, exports it
with the headless editor (private NuGet cache, needs nuget.org for the self-contained runtime pack), runs the exported game under Xvfb with a
relative `--write-movie` path (resolved against the working directory), a second run whose movie path cannot be opened (it must fail with no material errors) and asserts the same pixels, the export layout and no errors. It prints SKIP and exits 0 when there is no template (build one as above, or set `IRON_TEMPLATE`).
Verified on llvmpipe/lavapipe: non-embedded, embedded, `--check-missing`, and Zink.

## Verification status

Integration (all branches merged, real engine, Mesa llvmpipe + lavapipe under Xvfb, no GPU):

* `python3 misc/iron/run_borealis_render_test.py` (sky, floor, three objects and a shadow, checked by pixel colours): passes on
  `--rendering-driver opengl3` and on `vulkan` (Zink, `--env LIBGL_ALWAYS_SOFTWARE=1 --expect-output "Vulkan (Zink)"`). The floor,
  sky, box and sphere colours match the reference render made with the former renderer (floor (147, 149, 153) in both).
* `python3 misc/iron/test_borealis_particles.py` checks rendered pixels for local and world-space particles
  as their parent moves, including two mesh draw passes on the local emitter.
* `python3 misc/iron/test_particle_emission.py` checks manual emissions, slot reuse, custom shader inputs and captured bounds.
* `python3 misc/iron/test_borealis_decals.py` checks projection, layer changes, orientation, distance and depth fading, emission and removal.
* `python3 misc/iron/test_particle_subemitters.py` checks start, end, collision and constant bursts, coordinates
  across simulation spaces, and custom shader requests with rotation, velocity, color and custom data.
* `python3 misc/iron/test_particle_fields.py` checks sphere and box collisions and attraction through particle shader
  output, including mask changes, hiding, moving and removing fields.
* `python3 misc/iron/test_borealis_editor.py`: opens the editor on a 3D project, selects a mesh through the scene tree and checks
  a screenshot (sky, objects, shadows, grid, selection outline, gizmos, no `ERROR:` in the log). About one minute, most of it the
  first Borealis shader compile.
* `python3 misc/iron/test_rendering_drivers.py` (32 checks) and the doctest suite pass (the only failing doctest is
  `[IP] resolve_hostname`, IPv6 localhost in the sandbox, unrelated).
* With `VK_DRIVER_FILES=/nonexistent` Borealis cannot create its Vulkan device (it does not go through Zink): 3D is not drawn and
  the engine says so once; the engine itself keeps running.

Found by running in the engine (the harness could not): the engine hosts .NET without an application path, so
`AppContext.BaseDirectory` is empty (`Host.Register` sets it to the folder of Iron.Borealis.dll); GodotSharp is not resolvable by
name from Iron.Borealis (`BorealisBridge` hands it out); material parameters arrive as `PackedFloat32Array` (`FrameReader`).
Exported games carry the renderer, see "Export" below (verified with `misc/iron/test_borealis_export.py`).
Shaders are precompiled at build time (see "Shader precompile" below), so a fresh user folder renders real materials from the
first frame; only a shader the build did not cover (a project's own, a variant the build skipped) compiles at run time, drawing
stand-ins meanwhile, and is cached afterwards in the cache dir.


The harness (`tests/Iron.Borealis.Harness`, `--frames` for the FrameData scenes) drives `SceneRenderer` directly and checks
pixels. Combine `--frames --materials --geometry --environment --shaders` to run all five suites in separate processes.
This isolates device resources and material caches between suites. A failure in any suite returns a nonzero exit code.
On llvmpipe before Mesa 26, Iron caps anisotropy at 1 and uses CPU draw submission. Mesa 25.0.7
produced nonfinite pixels on constant UVs and lost the Vulkan device during GPU-driven surface draws.
Mesa 26.1.6 passed the same checks with the default settings. Hardware adapters retain their defaults.

`--soak FRAMES [--resize]` (`SoakSuite.cs`) renders one scene for many frames and prints the process memory, to tell
renderer-side native memory growth from the engine's (see "Resident memory under software Vulkan"). `FrameReader`, `Host` and `GodotPlugins.InitializeBorealis` need GodotSharp; they compile against it (define
`IRON_GODOT`) but have not been run against a live engine.

`--environment` (`EnvironmentSuite.cs`, 104 checks, all passing with Mesa lavapipe) checks pixels: clear and custom colour, alpha 0
for transparent, procedural sky gradient above the horizon and the ground below against `SkyModel`, sun discs, the physical sky,
the panorama's bands, rotation and HDR values, ambient-only lighting for each source, fog growing with distance in both modes,
tone passthrough, and sky churn (version changes and frees leave GPU memory stable). Sky probe checks (`--environment`, "sky probe"): directional ambient from a panorama (left, front, rotated), the drawn sky and the ambient turn together, metal
spheres reflecting the zenith and near the horizon, reflection source disabled, ambient energy, background energy and sky contribution.
Not verified: real windowed GPUs (only lavapipe).

Resident memory under software Vulkan (issue 273): in the engine on lavapipe/llvmpipe, RSS climbs by tens of KiB per rendered
frame to about 1.4 GB and then flattens. It is not a leak. The live malloc heap is flat (heaptrack, 600 versus 1500 frames: 487.34
versus 487.20 MiB live), the managed heap is not involved (a 16 MiB gen0 budget and a 256 MiB heap limit change nothing), the
renderer alone reaches the same plateau within 250 frames (`--soak 3000`: anonymous memory 1360 MiB at frame 250, 1409 MiB from
frame 500, RSS +9 MiB between frames 500 and 3000; it does not show the engine's slow climb, only that the plateau is the same and
nothing grows past it), the growth is new 64 MiB glibc thread arenas, and
`malloc_trim(0)` called on the running engine returned 252 MiB at once (1698 to 1446 MiB). The memory is freed but
kept by glibc's per-thread arenas (not verified on a hardware driver). The harness shows no growth past the plateau; it does not
prove Borealis retains nothing below it.

## Shader precompile

Cold compiles of Borealis' Slang shaders take 25 to 45 s on llvmpipe (one `standard.shader` surface, the GPU-driven, shadow and
light culling passes, the sky). `modules/mono/build_scripts/build_assemblies.py` therefore compiles them at build time:
`drivers/borealis/tools/Iron.Borealis.Precompile` (`ShaderPrecompiler`, which calls Borealis' own `OfflineShaders.CompileAll` plus
`CompileGameShaderAsync` for `game/iron/shaders`, adding the `BOREALIS_NO_VERTEX_WAVES` vertex variants lavapipe asks for) writes a
`.shader_c` file beside every surface and pass module in `bin/GodotSharp/Borealis/game/{core,iron}/shaders` (about 7.6 MB, four to
five minutes the first time on a loaded 4 core machine, seconds when nothing changed: the previous outputs are kept across the
copy of the folder and an output that is current is skipped). Exports copy the folder whole, so they carry them.

The precompiler writes `game/iron-shaders.complete` after every core and Iron shader succeeds.
Borealis uses the compiled archives for surfaces and passes together. A skipped, interrupted or failed
precompile leaves the marker absent, so both paths use the bundled Slang compiler. Rebuild the
assemblies after changing shader sources to refresh the archives. Set `IRON_BOREALIS_SKIP_PRECOMPILE=1`
for a development build that compiles shaders at runtime.

* Variants only known at run time: Vulkan pipelines (built from the SPIR-V per material state, cached in `<cache>/pipeline`) and
  anything a project adds. Their builds still count in `ShadersPending`. A capture or test must not record stand-ins, so the
  renderer waits for them: `--write-movie` runs wait for every frame (up to 180 s a frame, 10 minutes in all, then one warning and
  stand-ins), `IRON_BOREALIS_WAIT_SHADERS=<seconds>` does the same with its own bound (0 never waits), and anything else (the
  editor, a game) waits for its first three frames only, at most 5 s each, so the editor never opens on stand-ins and never
  freezes for long. Only the draw repeats while it waits (resources are not upserted again); see `SceneRenderer.WaitForShaders`.
  Code that keeps what it draws offscreen (mount thumbnails, `MountThumbnails`) asks `Iron.Rendering.Renderer3DStatus.ShadersPending`
  (GodotSharp; `Host` sets it to `BorealisDevice.HasPendingShaderWork` while the renderer runs) and draws again until it is false.

### Slang load robustness

`SlangApi.Load` (vendored, patch 0008) used to check `File.Exists` and throw "The engine's Slang isn't at <path>" on false; the
check is false for any `stat` failure, not only a missing file, and the throw happened on whichever compile thread loaded first
(1 run in about 50 under load; afterwards no StandardMaterial3D surface drew for the whole run, because `SurfaceShaders` kept the
failed compile as a null program, and `CompileCache.Identity` cached the Slang build tag as "none"). Now `BorealisDevice` loads
Slang in its constructor (`SlangCompiler.RequireSlang`: the failure is `initialize()` returning false with the reasons, reported
once, never a silently blank scene), `Load` loads directly and tries five times with growing pauses, the message carries the file,
folder and memory state, `SurfaceShaders.Start` retries compiles that failed for a file or loader reason, and `Host` logs a Slang
load failure as an error. `misc/iron/stress_borealis_startup.py` runs N cold starts (fresh user folder, optional parallelism and
CPU load) and counts failures.

Measured with it (4 shared cores at load 20 or more, `--load 3`): 32 cold starts after the change, 0 Slang failures and 0 stand-in frames; the
original 1 in about 52 could not be reproduced before the change in a feasible number of runs, so the fix rests on the cause above, not on a
before/after count. (A few runs were killed by the machine's out-of-memory killer while other builds ran; they are not counted.)

## Shaders

Iron's own shaders are in `drivers/borealis/shaders` (MIT, Iron contributors), found by `BorealisDevice` as an extra content
root (`ExtraContentDirs`, and `<game>/iron/shaders` in built games): `iron_vertex_color.shader` (the twin of a material whose albedo
is the mesh's vertex colour: lit or unshaded, opaque or translucent, cull and alpha scissor as the material says; it derives from the
standard surface and adds the colour from `Varyings`; it has the standard shader's emission and occlusion uv switches (`emission_on_uv2`, `ao_on_uv2`) and its detail texture and mask (`DetailMode`, `UseSecondaryUvForDetailTexture`, `UseSecondaryUvForDetailMask`), checked by the harness's materials and shaders suites. Iron also selects this shader for StandardMaterial3D and ORMMaterial3D detail layers. The layer uses the first or second UV set with its scale and offset. The red channel of the mask on UV1 multiplies detail albedo alpha. This weight controls Mix, Add, Subtract or Multiply and blends the tangent-space normals. Detail normals use the same retained pixels and normal packing as base maps. Triplanar mapping remains unsupported. Run `python3 misc/iron/test_borealis_detail.py` for an engine-level pixel check.)
`iron_sky_panorama.shader` (equirectangular or cube sky) and `iron_sky_godot.shader` (Godot's procedural and physical skies). The vendored shader tree is trimmed to what the harness suites open
(see "Licence trim" in `thirdparty/README.md`); the renderer therefore has no glass, foliage, fur, skin, eye, terrain, water, sprite,
post-processing, SSR, GTAO, anti-aliasing or FSR1 shaders, no skinning or meshlet compute passes, and no error or copy-texture shader.
Game surfaces use the game vocabulary (`[Feature]` alone, `[ShaderFlagOf]`, `[Blend]`, `[TwoSided]`, `[AlphaTest]`), not the legacy
`[Feature("F_X")]` of the core shaders. Surface shaders compile lazily and draw stand-ins meanwhile: the shader suite forces the compile and fails on any surface error.
