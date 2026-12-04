# three.js renderer

Iron Engine renders 3D with [three.js](https://threejs.org) (vendored in `thirdparty/three/`, run by QuickJS-ng).
The 2D renderer, the GLES3 storage (textures, meshes, materials, lights, render targets) and the window/blit path
are the engine's OpenGL "Compatibility" code in `drivers/gles3`. The 3D scene renderer is plain JavaScript.

```
RenderingServer ──> RasterizerSceneThree (C++, drivers/three/scene)      thin data pump
                        │  one call per rendered viewport: iron/bridge.render(frame)
                        ▼
                    drivers/three/js/*.js                                scene logic, edit this
                        │  three.js WebGLRenderer on the engine's GL context
                        ▼
                    ThreeRuntime (drivers/three/runtime)                 QuickJS + native WebGL2 binding
```

## Layout

| Path | What |
| --- | --- |
| `runtime/` | `ThreeRuntime`: QuickJS host, browser shims, WebGL2 binding over the current GL context. Contract: `runtime/three_runtime.h`. |
| `scene/rasterizer_scene_three.{h,cpp}` | `RasterizerSceneThree : RendererSceneRender`. Keeps ids, change detection and hands data to JS. No scene logic. |
| `js/bridge.js` | `iron/bridge`: entry point (`render(frame)`), the protocol documentation, the tables of meshes, materials, instances, skeletons. |
| `js/materials.js` | Engine material (shader code, render modes, parameters) to three.js material. |
| `js/meshes.js` | Mesh surfaces to `BufferGeometry`, instance objects (`Mesh`, `SkinnedMesh`, `InstancedMesh`, lines, points). |
| `js/lights.js` | Directional / omni / spot lights, shadow maps. |
| `js/environment.js` | Background, sky shaders, PMREM reflections and ambient light, fog, tone mapping. |
| `js/textures.js` | Engine GL textures as three.js `ExternalTexture`s. |
| `js/shims.js`, `js/smoke.js` | Runtime support and the runtime smoke test. |

SCons embeds every `js/*.js` file as an ES module importable as `iron/<name>` and resolves the vendored library as
`three`. Rebuild after editing these files. The native `iron/gl` module supplies `texture(handle)` for external GL
textures, plus the fake canvas and its WebGL2 context. Modules registered with `ThreeRuntime::register_module()`
take precedence over embedded modules of the same name.

## Protocol (C++ to JS)

Plain objects, typed arrays and integer ids. No versioning, both sides are built from the same sources. The
authoritative description is the comment at the top of `js/bridge.js`; in short:

* `RasterizerSceneThree::render_scene()` builds a `frame` dictionary and calls `iron/bridge` `render(frame)`:
  the camera (`Transform3D` and `Projection` as column-major 16 float arrays), the render size and region, the clear
  color, the environment, the ids of the visible geometry instances, the light instances, and the resources that
  changed since the last render. `frame.debug` carries the viewport debug draw mode (`RenderingServer.ViewportDebugDraw`).
* `render(frame)` returns the statistics of the render (draw calls and primitives of the main pass and of the shadow passes,
  from `renderer.info`); `RasterizerSceneThree` stores them in `RenderInfo`, so `RenderingServer.viewport_get_render_info`
  and the render monitors of `Performance` work for 3D (objects = visible instances; shadow objects = shadow casters per
  shadowed light).
* Resources are **upserts**, sent only when their version changed (`Mesh::version`, `Material::version`,
  `MultiMesh::version`, `Skeleton::version`; the GLES3 storage classes bump them) and kept in JS tables until
  freed: `meshes` (decoded typed arrays per surface: positions, normals, tangents, colors, uvs, bones, weights,
  indices, blend shapes), `materials` (shader code, render modes, parameter values, textures as GL handles),
  `multimeshes` (instance buffer), `skeletons` (bone matrices), `instances` (mesh, materials, skeleton, transform).
  Moving an instance only sends its new transform.
* Instances can belong to different scenarios: only the ids in `visible` are drawn by a render.
* Shadows: three.js renders its own shadow maps, so the engine keeps no shadow atlas or cascade data. `RendererSceneCull`
  only collects, once per light and when the light or an object it can shadow changed, the instances that can cast
  a shadow (`RenderShadowData`: one list per light, all the faces of a cube shadow map together, the whole view range
  for a directional light); `RasterizerSceneThree` sends them as `frame.shadowCasters`. A viewport whose positional
  shadow atlas is empty (size 0 or every quadrant disabled) has no positional light shadows.
* Skinning and blend shapes: 3D mesh instances only keep the blend shape weights and the skeleton (bone transforms
  in `GLES3::Skeleton::data`), nothing is skinned on the GPU. The GPU skinning (`skeleton.glsl`) only serves 2D
  skeletons (`Polygon2D`, `MeshInstance2D`) drawn by the canvas renderer.
* Textures are never copied: `ThreeRuntime::wrap_external_texture()` wraps the GL texture name and JS binds it.
  Sampling state (filter, repeat) is set on the GL texture by the C++ side through the engine's `Texture` state.
* The render target: `ThreeRuntime::set_default_framebuffer()` is set to the framebuffer chosen by
  `RenderSceneBuffersGLES3::get_render_fbo()` (internal and MSAA buffers included); after the JS render C++ resolves
  MSAA and 3D scaling with `glBlitFramebuffer` and calls `ThreeRuntime::reset_gl_state()`.
* Color: the render target holds sRGB encoded values (what the 2D renderer and the window blit expect), so three.js renders with
  `outputColorSpace = SRGBColorSpace` and the environment's tone mapper.
* The engine renders upside down (the render target is flipped when blitted): the JS side flips the projection Y and
  the triangle winding.

## Changing the renderer

* A material looks wrong: `js/materials.js`. `BaseMaterial3D` shaders are recognized by their generated code and
  mapped to `MeshStandardMaterial` / `MeshPhysicalMaterial` / `MeshBasicMaterial`; other shaders fall back to a
  color / texture / vertex color material. `IronMaterial.update(desc)` receives everything the C++ side knows.
* Lighting or shadows: `js/lights.js`. Godot energy 1 on a white surface facing the light is a three.js intensity of PI.
* Sky, ambient light, fog, tone mapping: `js/environment.js`. Sky shaders (`ProceduralSkyMaterial`,
  `PhysicalSkyMaterial`, `PanoramaSkyMaterial`) are GLSL ports; reflections and ambient light come from a PMREM
  of the sky, regenerated only when the sky or the sun lights change.
* Post processing (glow, SSAO...): add an `EffectComposer`-like pass in `render()` of `js/bridge.js`.
* New data from the engine (for example a new light parameter): add it to the dictionary built in
  `RasterizerSceneThree::_build_lights()` / `_build_environment()` / `_material_to_dictionary()` and document it in
  `js/bridge.js`.

## Project settings

Read once when the renderer is created (restart required) and sent in `frame.settings`:

| Setting | Default | Effect |
| --- | --- | --- |
| `rendering/three/shadow_filter` | `PCF` | Shadow map type: `Basic` (hard), `PCF`, `VSM` (not supported by omni lights, three.js warns and falls back). three.js r187 removed `PCFSoftShadowMap`. |
| `rendering/three/max_shadowed_directional_lights` | 2 | Directional lights that cast shadows (1 to 4); the others render without shadow. |
| `rendering/three/pmrem_resolution` | 256 | Size of the reflection cube map generated from the sky (256 to 2048, rounded down to a power of two). |

Together with `rendering/lights_and_shadows/directional_shadow/size`, `rendering/lights_and_shadows/use_physical_light_units`
and `rendering/anti_aliasing/quality/msaa_3d`, these are the renderer's configuration.

## Detecting unsupported features

`RenderingServer.get_renderer_features()` (C#: `RenderingServer.GetRendererFeatures()`) returns a `Dictionary` of
feature name to `bool`: `true` for the "Supported" list below, `false` for every entry of "Not supported" (the calls that
configure them are accepted and ignored), and all `true` entries are `false` under the headless display server and the `dummy`
rendering method, which use the dummy rasterizer and draw nothing. Names are snake case: `lights_directional`, `shadows_positional`, `sky_physical`, `mesh_skinning`, `multimesh`,
`cpu_particles_3d`... and `gpu_particles_3d`, `sdfgi`, `voxel_gi`, `lightmaps`, `decals`, `reflection_probes`, `glow`, `ssao`,
`ssr`, `depth_of_field`, `screen_texture`, `shader_material_translation`... Check it instead of guessing from a blank frame.

## Testing

`tests/standalone/build.sh` builds the QuickJS host and runs, headless on Mesa (desktop GL 3.3 and GLES 3.0), the WebGL2
binding tests and `bridge_test.js`, which feeds synthetic frames to `iron/bridge` (lit and shadowed geometry, sky,
reflections, fog, transparent background, flipped output, lines, multimesh, skinning, blend shapes, overrides). That is
the fast way to iterate on the JS: no engine build. In the engine, render a scene under Xvfb with
`--rendering-driver opengl3 --write-movie out.png`. The same scene renders on the Vulkan backend (GL ES 3 over Mesa Zink; with
lavapipe in this container): `--rendering-driver vulkan`, with `LIBGL_ALWAYS_SOFTWARE=1` on a machine without a GPU. The three.js
runtime alone runs on Zink with `MESA_LOADER_DRIVER_OVERRIDE=zink tests/standalone/build.sh`.

`misc/iron/run_three_render_test.py` automates that engine check: it renders a known scene (sky, floor, three objects, a
cast shadow) under Xvfb and asserts the pixel colors of each region (`--engine` picks the binary, `--out` keeps the frame,
`--rendering-driver vulkan --env LIBGL_ALWAYS_SOFTWARE=1 --expect-output "Vulkan (Zink)"` runs it on Zink and checks the backend in the
engine log). `misc/iron/test_rendering_drivers.py` tests the driver selection and fallbacks.

## Supported

What `js/*.js` implements today:

* Lights (`js/lights.js`): directional (shadow map fitted to the view, at most `rendering/three/max_shadowed_directional_lights` shadowed directional lights, default 2), omni and spot
  lights with shadow maps, shadow bias, normal bias, blur and opacity, light color and energy.
* Environment (`js/environment.js`): clear color, canvas and sky backgrounds (`ProceduralSkyMaterial`,
  `PhysicalSkyMaterial`, `PanoramaSkyMaterial`), ambient light (color, sky or background sourced), reflections and
  image-based ambient light from a PMREM of the sky, linear and exponential fog, tone mapping (linear, Reinhard, Filmic,
  ACES, AgX) with exposure.
* Meshes (`js/meshes.js`): surfaces with positions, normals, tangents, colors, two UV sets, indices, skinning
  (`SkinnedMesh`), blend shapes, `MultiMesh` (`InstancedMesh`), line and point primitives, and per-instance transparency.
* Materials (`js/materials.js`): `BaseMaterial3D` (`StandardMaterial3D` / `ORMMaterial3D`) with albedo, metallic,
  roughness, emission, normal, ambient occlusion, clearcoat, sheen, transmission, billboard modes and unshaded mode;
  other shaders fall back to a simple material.
* Textures (`js/textures.js`): engine GL textures wrapped without copies.
* Per-instance state (`RenderGeometryInstanceBase`): transform, layer mask, material override and overlay, surface
  materials, skeleton, blend shapes, `GeometryInstance3D.transparency`, the visibility range fade of parent instances and
  the instance's own fade range (`VISIBILITY_RANGE_FADE_SELF`, an opacity computed from the camera distance by
  `RasterizerSceneThree`). The other per-instance settings of the `RenderingServer` API (sorting offset, LOD bias, double
  sided shadows, instance shader uniforms, baked light and dynamic GI flags, teleport) are accepted and ignored: nothing in the
  engine stores them any more.

## Not supported

None of the features below cost anything: `RendererSceneCull` and the GLES3 storage do no work for them. Decal, reflection
probe, lightmap, VoxelGI, fog volume and particle collider instances keep only their base (no instance data, no spatial
index entry, no pairing, no per-frame processing), the `RenderingServer` calls that configure them are accepted and
ignored, and `GPUParticles3D` is neither simulated on the GPU nor does it request a redraw (the node shows a
configuration warning; use `CPUParticles3D`). The GPU particle simulation of `ParticlesStorage` only exists for
`GPUParticles2D`, which the canvas renderer draws. Project settings for these features do not exist any more.

SDFGI, VoxelGI (`VoxelGI.bake` and the SDF baking of `GPUParticlesCollisionSDF3D` are gone, the nodes load old scenes and report that they have no effect), lightmaps (and lightmap baking, `bake_render_uv2`), decals, reflection probes, fog volumes and volumetric
fog, GPU particles (`GPUParticles3D`: CPU particles work through MultiMesh), particle collision heightfields,
`render_material`, sky and environment panorama baking, area lights, light projectors, glow, SSAO, SSIL, SSR,
screen-space effects and the screen/depth textures of shaders, `ShaderMaterial` translation (arbitrary spatial shaders
fall back to a simple material), multiview/XR, TAA/FSR, occlusion culling
debug, stencil modes, alpha to coverage, per-light cull masks.

Screen and depth textures: the bridge has no depth copy pass and does not translate `ShaderMaterial` code, so a spatial
shader that reads `hint_screen_texture` or `hint_depth_texture` falls back to a simple material. The shipped modules do not
use them: `WaterVolume3D` draws an animated, alpha blended `StandardMaterial3D` surface (waves displaced on the CPU) over a tinted
volume, `VolumetricSmoke3D` simulates its density grid and draws it as camera facing soft puffs (one `MultiMesh` instance per
block of cells), and `WorldScape3D.get_intersection()` always raymarches the height data (there is no GPU depth picking).
Neither water nor smoke intersects with the scene geometry (no soft shoreline, no smoke fading where it meets a wall).

Debug draw modes (`Viewport.debug_draw`): the default (normal) mode, wireframe (`js/bridge.js` draws the triangles as
lines, `frame.debug`), unshaded (`RasterizerSceneThree` skips the lights) and overdraw (approximation: the environment is
dropped from the frame). Every other mode (normal buffer, shadow atlases, SDFGI, lighting and so on) is a no-op and
renders like the default mode.

Depth of field (the `CameraAttributes` DOF blur) and auto exposure are not implemented either: the JS modules contain
no such code and the camera attributes are not sent to JS (only the environment's tone mapper and exposure are).
