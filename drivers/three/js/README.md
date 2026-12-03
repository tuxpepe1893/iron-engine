# Embedded JavaScript modules

Every `*.js` file in this directory is embedded into the engine binary at build time
(see `drivers/three/SCsub` and `drivers/three/three_builders.py`) and registered with the
three.js runtime as an ES module.

A module placed here is importable as `iron/<filename without .js>`:

```js
import { renderTestScene } from "iron/smoke"; // drivers/three/js/smoke.js
import * as THREE from "three";               // thirdparty/three/three.module.js
```

Notes:

- Modules can import each other with `iron/<name>` specifiers and import three.js with `"three"`.
- `iron/gl` (provided natively by the runtime) exports `texture(handle)` for wrapped external GL textures
  (see `ThreeRuntime::wrap_external_texture()`), plus `canvas` (the fake canvas) and `context` (the WebGL2 context).
- `iron/shims` installs the browser shims (`console`, `performance`, timers, `TextDecoder`, `document`, the fake canvas)
  before three.js is evaluated. `iron/smoke` is the smoke test used by `drivers/three/tests/standalone`.
- `iron/bridge` (`bridge.js`) is the entry point of the 3D scene renderer, see `drivers/three/README.md`;
  `materials.js`, `lights.js`, `environment.js`, `meshes.js` and `textures.js` are its parts.
- Modules registered at runtime with `ThreeRuntime::register_module()` are resolved the same way and take
  precedence over embedded files of the same name.
- Files are embedded as byte arrays, so there is no size limit, but keep modules small and readable:
  the renderer is meant to be edited by people and LLMs.
