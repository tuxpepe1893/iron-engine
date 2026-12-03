# MCP server

`iron --headless --mcp-server` speaks MCP (JSON-RPC over stdio) so an external AI agent can drive the engine. It runs the editor headless; a game started with the `project_config` tool connects back over a local token-authenticated TCP bridge.

## Tools

Every tool with an `action` argument declares it as a JSON-schema enum; an unknown action is an `isError` result with code `unknown_action`. Failures carry `structuredContent.error {code, message}` (`not_found`, `invalid_value`, `call_failed`, `denied`, `limit`, `unavailable`, `unknown_action`).

| Tool | Purpose |
| --- | --- |
| `scene_action`, `resource_action`, `code_intel`, `project_config` | Scenes, resources, scripts, project settings and running the game |
| `game_control` | Running game: `capture`, `click`, `type`, `trigger_action`, `inspect_live`, `wait`, `input`, `wait_frames`, `pause`, `time_scale` (property get/set and method calls on the live game go through `engine_api` with `context=game`) |
| `engine_api` | Reflection and calls on any class, node, resource or autoload (see below) |
| `ui_action` | Panorama UI |
| `iron_cli` | The `iron` CLI (every command that is not `mcp_hidden`; the stateless `game` commands only with `project` naming another project); `command: "help"` returns the CLI schema |

`project_config run` takes `scene`, `render` (`auto`, `headless`, `background`, `window`), `fixed_fps`, `quit_after` and `args`, and returns `pid`, `port`, `log`, `command_line`, `render`. `auto` uses `--background` when a display exists, otherwise `--headless`. Headless games cannot `capture`. `output` supports `tail` and `since`/`next_offset`. Bridge calls accept `timeout` (seconds, default 5, max 120).

`engine_api` targets: `node:<path>`, `res://...`, `user://...`, `class:<Name>`, `autoload:<Name>`, a singleton name or a handle. Values are handles by default; pass `inline: true` for JSON-encoded values. Actions include `describe`, `get`, `set`, `call`, `tree`, `find_nodes`, `step`, `list_handles`, `release_all`. Replies larger than `max_chars` are truncated.

`MCPServer.register_tool(name, description, input_schema, handler)` (callable from C#) adds a custom tool; `unregister_tool` removes it. The handler is a `Callable` that receives the arguments dictionary.

## Resources and prompts

Resources: `iron://cli/schema`, `iron://project/info`, `iron://project/settings`, `iron://scene/{path}`, `iron://api/singletons`, `iron://api/class/{name}`, `iron://docs/agents`, `iron://docs/llms`, `iron://game/log`. Prompts: `iron_new_feature`, `iron_debug_game`, `iron_add_physics_body`, `iron_new_project`.

## Bridge and security

The MCP server hosts a loopback TCP bridge (127.0.0.1 only) and the game it starts connects back with the per-run random token in `IRON_ENGINE_MCP_BRIDGE_TOKEN`. The opposite direction, a game that listens (`--mcp-bridge-listen <port>`) so short-lived `iron game` processes can attach, is opt-in and documented in [modules/iron_cli](../iron_cli/README.md). `engine_api` and `iron_cli` give a client full local control of the engine and the project: only connect trusted clients. Stdout carries JSON-RPC only; logs go to stderr.

## Tests

`<bin> --headless --test --test-case="*MCP*"`, `misc/iron/test_redot_mcp.py`, `misc/iron/test_mcp_engine_api.py` and, under a display, `xvfb-run -a misc/iron/test_mcp_game.py --engine <bin>`.
