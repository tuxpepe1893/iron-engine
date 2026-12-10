# Iron CLI

`iron <command>` (the launcher `misc/iron/cli/iron`, or `<engine binary> --headless --cli <command>`) is the agent-first command line. Every command prints one JSON envelope `{ok, command, result, error, logs?}` on stdout; engine output goes to stderr; exit codes are stable (`iron help --json` lists them with every command, its arguments and examples). `iron shell` and `iron batch` run many commands in one warm process (needed for `api` handles).

The CLI is editor-build only. The MCP server runs every command that is not `mcp_hidden` through its `iron_cli` tool (the `game` commands only for another project, via its `project` argument: they are `mcp_other_project_only`, and the server's own game belongs to `project_config` and `game_control`); `misc/iron/cli_mcp_parity.json` maps each CLI command and each MCP action to its counterpart and `misc/iron/test_cli_mcp_parity.py` fails on unmapped ones.

## Reaching the engine

- `api call|get|set|describe|create|release|singletons|step|tree|find`: the MCP `engine_api` reflection tool. Targets are singletons, `SceneTree`, `node:/root/Path`, `autoload:Name`, `res://` resources, static classes and `value:N` handles. Failures carry the `engine_api` error code. `--context game` runs the call inside a running game (below).
- `render <scene> <out.png>`: screenshot of a 2D or 3D scene from a hidden `--background` child. Needs a display and GL context, else `unavailable` (on Linux use `xvfb-run -a`). `result.uniform` tells an agent that nothing was drawn. `result.backend` and `adapter` name the renderer that drew it (for example `Vulkan (Zink)`); `--rendering-driver vulkan|metal|opengl3|...` (also on `ui render`, `run` and `game start`) picks the driver, and `result.fell_back` with `warnings` reports a fallback to another driver.
- `export preset add <name> <platform> [--export-path F] [--runnable]`, `export preset remove <name>`, `export templates install <file.tpz>`: set up an export without the editor. They use the engine's own `EditorExport` and `ExportTemplateManager` classes, so presets get the platform's default options and templates land where the Export Template Manager puts them. Presets keep options of editor plugins this process does not load. Creating the presets starts the editor settings (they are written on first use). Downloading templates is not supported.
- `script new|list|reload`: C# scripts from the editor's templates (the class name is the file name; an existing file is never overwritten), the project's script classes, and a reload that only a long-lived engine (the MCP `iron_cli` tool) can do.

- `mounts list|mount|unmount|thumbs`: game content mounts (`modules/mono/README.md`, Mounts). Mounts are C#, so each runs a child engine on the built project with the `--mount`, `--unmount`, `--mounts-list` and `--mounts-thumbs` flags and reads the `IRON_MOUNTS` line it prints. `mount` and `unmount` are remembered in `user://mounts.json`; `thumbs` needs a display for models.

## Driving a running game: `iron game`

`game start [--scene S] [--render auto|headless|background|window] [--fixed-fps N] [--quit-after N] [-- args]` starts the project's game detached and returns once its bridge answers. Later, separate `iron` processes attach to it: `game status|stop|log|capture <png>|input|tree|wait`, and `api ... --context game`. `--render background` (the `auto` default when a display exists) is needed for `capture`.

Security model of the bridge:

- The game listens only because `--mcp-bridge-listen <port>` was passed (opt-in) and only on `127.0.0.1`.
- Every peer must send the random 256-bit token first; others are disconnected. The token travels in the `IRON_ENGINE_MCP_BRIDGE_TOKEN` environment variable (the game removes it from its own environment, and refuses to start without one of at least 16 characters) and is stored in `<project>/.iron/game.json`, created with mode 0600 on Unix.
- Whoever can read that file or the game's environment can run engine code in the game (`engine_api` is full local access). Keep `.iron/` out of version control and do not run untrusted programs as the same user.
- One controller at a time; a new authenticated one replaces the old.

## Tests

`<bin> --headless --test --test-case="*IronCLI*"`, `misc/iron/test_iron_cli.py --engine <bin>`, `misc/iron/test_cli_stdout_clean.py`, `xvfb-run -a misc/iron/test_cli_game.py --engine <bin>`, `misc/iron/test_cli_mcp_parity.py --engine <bin>`.
