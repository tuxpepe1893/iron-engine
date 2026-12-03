# Panorama

A Source 2-style UI system: layouts in XML or an HTML dialect, CSS styling and JavaScript, shown by `PanoramaView`
and drawn through the engine's 2D renderer. It is an independent implementation of publicly documented Panorama
behaviour and contains no Valve code. It also ships a ready-made game menu kit and the `PanoramaGameMenu` node.

The classes are documented in `doc_classes/` (`PanoramaView`, `PanoramaPanel`, `PanoramaServer`, `PanoramaGameMenu`).

## Layout

| Path | What |
| --- | --- |
| `panorama_document.cpp`, `panorama_html.cpp` | Parse XML layouts and the HTML dialect into panels. |
| `panorama_style.{h,cpp}` | CSS parsing, selectors, cascade and transitions. |
| `panorama_layout.cpp`, `panorama_render.cpp`, `panorama_input.cpp` | Flow layout, drawing, mouse/keyboard/gamepad input and focus. |
| `panorama_panel.{h,cpp}`, `panorama_view.{h,cpp}` | The panel tree and the `PanoramaView` control. |
| `panorama_script.{h,cpp}` | The JavaScript host: one QuickJS context per layout and the native bridge. |
| `panorama_server.{h,cpp}` | `PanoramaServer` singleton: layout cache, `install_menu_kit()`. |
| `panorama_files.cpp` | File lookup, including project overrides of menu kit files. |
| `panorama_game_menu.{h,cpp}`, `panorama_menu_settings.{h,cpp}` | `PanoramaGameMenu` and the settings it reads and writes natively. |
| `dom/dom.js` | DOM layer (`document`, element APIs, DOM events, timers) for HTML layouts. |
| `menu_kit/` | The menu kit: `main_menu.html`, `pause_menu.html`, `settings.html`, `loading.html`, `credits.html`, `theme.css`, `menu.js`. |
| `panorama_builders.py`, `SCsub` | Build step that embeds `menu_kit/*` and `dom/dom.js` into the binary as byte arrays. Rebuild after editing them. |
| `editor/` | Editor plugin: layout editing, syntax highlighters and the "Install Panorama Menu Kit..." tool menu item. |
| `tests/test_panorama.h` | doctest unit tests. |

QuickJS-ng is not compiled here: it comes from `drivers/quickjs` (sources in `thirdparty/quickjs/`), shared with the
three.js renderer in `drivers/three`.

## Menu kit

The kit is embedded in the engine. `PanoramaGameMenu` shows one screen of it and handles the standard actions
(`play`, `quit`, `resume`, `navigate`, settings...) natively; other actions arrive through the
`action_requested` signal. See `doc_classes/PanoramaGameMenu.xml`.

To customize it, copy the editable files into the project with any of:

* the editor's "Install Panorama Menu Kit..." tool menu item,
* `PanoramaServer.install_menu_kit(target_dir, overwrite)`,
* the CLI: `iron ui install-menus [dir] [--overwrite]`.

The default target is `res://ui/menus`. A file there replaces the embedded kit file of the same name, so you can
restyle `theme.css`, edit a screen, or delete the files you do not change.

## Tests

* Unit tests: build with `tests=yes`, then `bin/<editor binary> --headless --test --test-case="*Panorama*"`.
* `python3 misc/iron/run_panorama_tests.py`: starts the editor headless with the MCP server on a throwaway project,
  loads a layout, clicks a button and checks its JavaScript and events (`--game` and `--render` add a running game
  and a PNG capture).
* `python3 misc/iron/run_panorama_menu_tests.py`: runs every kit menu in a real binary, checks navigation, the
  confirm dialog, the settings screen and the Play and pause flow (`--render` captures each menu to a PNG).

Both scripts take the editor binary with `--engine` or the `IRON_ENGINE` environment variable.
