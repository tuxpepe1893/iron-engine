# MCP server

`iron --headless --mcp-server` speaks MCP (JSON-RPC over stdio) so an external AI agent can drive the engine. It runs the editor headless; a game started with the `project_config` tool connects back over a local token-authenticated TCP bridge.

## Tools

Every tool with an `action` argument declares it as a JSON-schema enum; an unknown action is an `isError` result with code `unknown_action`. Every failure carries `structuredContent.error {code, message}`, with a code from `not_found`, `invalid_value`, `io_error`, `call_failed`, `denied`, `limit`, `unavailable`, `timeout` and `unknown_action`; a tool that does not name its failure reports `call_failed`. A failing `iron_cli` call carries the CLI error code instead (see `iron help --json`, `error_codes`; the CLI has `denied` and `limit` too, so an `engine_api` failure keeps its code through `iron api`). JSON numbers written as integers reach the tools as integers, and integers in results stay integers.

| Tool | Purpose |
| --- | --- |
| `scene_action`, `resource_action`, `code_intel`, `project_config` | Scenes, resources, scripts, project settings and running the game. `scene_action` reads the scene file from disk, writes it back and, when the scene is open in the editor, reloads it there (unsaved editor changes to that scene are replaced); `groups` (an array of names) goes with `add` and `instance`, and `set_prop` with `property: "groups"` leaves the node in exactly those groups. `resource_action` creates, inspects, modifies and duplicates resources and reads import settings (`inspect_asset`); it does not change imports (use `iron_cli` `import`). |
| `game_control` | Running game: `capture`, `click`, `type`, `trigger_action`, `inspect_live`, `wait`, `input`, `wait_frames`, `pause`, `time_scale` (property get/set and method calls on the live game go through `engine_api` with `context=game`) |
| `engine_api` | Reflection and calls on any class, node, resource or autoload (see below) |
| `ui_action` | Panorama UI |
| `mapping_action` | Brush geometry in the open 3D scene with the editor's mapping tools (see below) |
| `iron_cli` | The `iron` CLI: every command that is not `mcp_hidden` (`api` and `exec` are, and `shell`, `batch` and `mcp` are refused too); the stateless `game` commands run only with `project` naming another project; `command: "help"` returns the CLI schema |

`project_config run` takes `scene`, `render` (`auto`, `headless`, `background`, `window`), `fixed_fps`, `quit_after` and `args`, and returns `pid`, `port`, `log`, `command_line`, `render`. `auto` uses `--background` when a display exists, otherwise `--headless`. Headless games cannot `capture` (they answer with an `unavailable` error). `fixed_fps` removes the frame pacing, so the game runs as fast as it can and reaches `quit_after` (a frame count) within seconds. A bridge call fails at once with `Game disconnected` when the game exits while it waits. `output` supports `tail` and `since`/`next_offset`. Bridge calls accept `timeout` (seconds, default 5, max 120).

### Screenshots

`--mcp-server` itself runs headless, so the editor process cannot render; a screenshot comes from the game. `render=background` (the `auto` choice whenever a display exists) starts the game with `--background --audio-driver Dummy`: a real renderer, no input focus and no audio, so `game_control capture` returns an actual PNG as MCP image content (and writes it to `path` when given) and `ui_action capture` with `context=game` renders the Panorama panel. `window` renders the same way in a normal window. `headless` draws nothing, and `capture` then fails with a message that says how to start a rendering game.

Rendering needs a display server on Linux (X11 or Wayland); `auto` looks at `DISPLAY` and `WAYLAND_DISPLAY`, and with neither it falls back to `headless`. Under CI without a display, wrap the server in a virtual one: `xvfb-run -a iron --headless --mcp-server --path <project>` (the server stays headless, the game it starts inherits `DISPLAY` and renders). Windows and macOS always have a display. The engine has no display-less renderer, so without a display the game stays headless.

`engine_api` targets: `node:<path>`, `res://...`, `user://...`, `class:<Name>`, `autoload:<Name>`, a singleton name or a handle. Values are handles by default; pass `inline: true` for JSON-encoded values. Actions include `describe`, `get`, `set`, `call`, `tree`, `find_nodes`, `step`, `list_handles`, `release_all`. Replies larger than `max_chars` are truncated. `free` and `queue_free` are refused with `denied` for objects the engine owns (the editor, its nodes, singletons); only objects created with `create` can be freed.

`MCPServer.register_tool(name, description, input_schema, handler)` (callable from C#) adds a custom tool; `unregister_tool` removes it. The handler is a `Callable` that receives the arguments dictionary.

### Mapping

`mapping_action` is the scripted side of the [mapping editor](../../editor/scene/3d/mapping/README.md), like s&box's HammerTools MCP toolset. It needs a 3D scene open in the editor (`engine_api` `call` `EditorInterface.open_scene_from_path`; `save_scene` writes it) and switches the Mapping tools on by itself. Meshes are addressed by their path from the scene root; vectors are `[x, y, z]` in world space. Every edit is an undo step of the scene, as with the panel's buttons. A rejected call (bad mode, element id, `params` key or value, `sides`, `wall`) changes nothing: selection, tool and panel fields are validated before they are touched, and `params` are put back after the run.

| `action` | Does |
| --- | --- |
| `status`, `list_meshes`, `mesh_info` | The selection and tool, every mesh with its counts and bounds, one mesh's faces (index, material, normal, center, area, texture scale and offset), a hash of everything the mesh holds (`data_hash`) and optionally its vertices |
| `list_primitives`, `create_primitive` | Box, Room, Wedge, Cylinder, Cone, Sphere, Stairs, Arch, Doorway, Plane, Torus fitted to `mins` and `maxs`, with `sides` (integer, 3 to 128), `wall` (positive) and `material` |
| `create_mesh` | A mesh from `vertices` and `faces` (index lists, counter-clockwise from the front, or `{vertices, material}`) |
| `select` | `node` or `nodes`, a `mode` (`object`, `vertex`, `edge`, `face`, `texture`) and `vertices`, `edges` (vertex pairs) or `faces`, with `add` to extend the selection |
| `run` | One `operation` on the selection (`node`, `mode` and the selection arguments of `select` may come along): the selection commands, vertex, edge, face, texture and object operations of the panel, named like its buttons (`face_extrude`, `edge_bevel`, `face_bridge`, `texture_fit`, `object_union`, ...). `params` sets the fields the buttons read (`distance`, `segments`, `width`, `scale_u`, ...). Bevel and bridge are applied at once with the params. A failing edit is a `call_failed` error with the editor's message |
| `set_material` | Paints the current selection, the `faces` of a `node`, or all faces of a `node` with a material path |
| `clip` | Cuts `node` or `nodes` with the world plane `point`, `normal`, keeping `front`, `back` or `both` (a second node), with a `cap` |
| `analyze` | `cost` (faces, triangles and area per mesh and material), `hidden_faces` (faces buried in other geometry) or `nodraw_hidden` (also painted nodraw) |
| `undo`, `redo` | The scene's history, through the editor's undo manager so Edit > Undo and Redo and the saved marker follow; `status` reports `can_undo` and `can_redo` |

Not scripted: what needs a viewport or a file dialog (the block, wall, cable, mirror, path extrude and edge cut tools, brushes, the pivot and move modes, face copy and paste, mesh export and import).

## Resources and prompts

Resources: `iron://cli/schema`, `iron://project/info`, `iron://project/settings`, `iron://scene/{path}`, `iron://api/singletons`, `iron://api/class/{name}`, `iron://docs/agents` (listed only when the project has an `AGENTS.md`), `iron://docs/llms` (only with an `LLMS.md`), `iron://game/log`. Prompts: `iron_new_feature`, `iron_debug_game`, `iron_add_physics_body`, `iron_new_project`.

## Bridge and security

The MCP server hosts a loopback TCP bridge (127.0.0.1 only) and the game it starts connects back with the per-run random token in `IRON_ENGINE_MCP_BRIDGE_TOKEN`. The opposite direction, a game that listens (`--mcp-bridge-listen <port>`) so short-lived `iron game` processes can attach, is opt-in and documented in [modules/iron_cli](../iron_cli/README.md). `engine_api` and `iron_cli` give a client full local control of the engine and the project: only connect trusted clients. Stdout carries JSON-RPC only; logs go to stderr.

## Tests

`<bin> --headless --test --test-case="*MCP*"`, `misc/iron/test_redot_mcp.py`, `misc/iron/test_mcp_engine_api.py`, `misc/iron/test_mcp_mapping.py` (mapping_action against a headless editor) and, under a display, `xvfb-run -a misc/iron/test_mcp_game.py --engine <bin>`.
