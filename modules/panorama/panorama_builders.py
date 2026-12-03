"""Functions used to generate source files during build time"""

import os

import methods


def make_menu_kit(target, source, env):
    """Embeds the menu kit (menu_kit/*) and the DOM prelude (dom/dom.js) as byte arrays.

    dom.js is stored as "@dom.js" (internal: never installed into a project).
    """
    entries = []
    for node in source:
        path = str(node)
        name = os.path.basename(path)
        if name == "dom.js":
            name = "@dom.js"
        entries.append((name, methods.get_buffer(path)))
    entries.sort(key=lambda e: e[0])
    with methods.generated_wrapper(str(target[0])) as file:
        for i, (_, data) in enumerate(entries):
            file.write(
                f"static const unsigned char panorama_kit_data_{i}[] = {{\n\t{methods.format_buffer(data, 1)}\n}};\n\n"
            )
        file.write("static const PanoramaKitFile panorama_kit_table[] = {\n")
        for i, (name, data) in enumerate(entries):
            file.write(f'\t{{ "{name}", panorama_kit_data_{i}, {len(data)} }},\n')
        file.write("};\n")
