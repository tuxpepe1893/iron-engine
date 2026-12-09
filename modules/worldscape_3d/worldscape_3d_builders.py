"""Functions used to generate source files during build time"""

import os

import methods


def make_brush_header(target, source, env):
    """Embeds a terrain brush EXR image as `<name>_len` and `<name>` (the raw file bytes)."""
    src = str(source[0])
    name = os.path.splitext(os.path.basename(src))[0]
    buffer = methods.get_buffer(src)
    with methods.generated_wrapper(str(target[0])) as file:
        file.write(f"""\
// Terrain3D Godot plugin: Copyright © 2025 Cory Petkovsek, Roope Palmroos, and Contributors.

constexpr unsigned int {name}_len = {len(buffer)};
constexpr unsigned char {name}[{name}_len] = {{
	{methods.format_buffer(buffer, 1)}
}};
""")
