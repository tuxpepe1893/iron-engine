"""Functions used to generate source files during build time"""

import os.path

import methods


def embedded_module_name(path: str) -> str:
    """Module name under which an embedded JS file is importable.

    The vendored three.js files keep their file names (three.module.js imports ./three.core.js),
    every file in drivers/three/js is importable as `iron/<filename without .js>`.
    """
    parent = os.path.dirname(path)
    if os.path.basename(parent) == "three" and os.path.basename(os.path.dirname(parent)) == "thirdparty":
        return os.path.basename(path)
    return "iron/" + os.path.splitext(os.path.basename(path))[0]


def make_embedded_js(target, source, env):
    """Embeds JS files as `static const unsigned char[]` arrays (string literals are capped at 64 KB on MSVC)
    plus a name -> (data, size) table. Every array is followed by a NUL byte that is not counted in `size`, so the
    data can be handed to JS_Eval() directly."""
    paths = sorted((str(s) for s in source), key=embedded_module_name)
    modules = [(embedded_module_name(p), methods.get_buffer(p)) for p in paths]
    with methods.generated_wrapper(str(target[0])) as file:
        file.write("#include <cstddef>\n\n")
        file.write("struct ThreeEmbeddedModule {\n")
        file.write("\tconst char *name;\n\tconst unsigned char *data;\n\tsize_t size;\n};\n\n")
        for i, (name, buffer) in enumerate(modules):
            data = methods.format_buffer(buffer + b"\0", 1)
            file.write(f"// {name}\n")
            file.write(f"static const unsigned char three_embedded_module_{i}[] = {{\n\t{data}\n}};\n\n")
        file.write("static const ThreeEmbeddedModule three_embedded_modules[] = {\n")
        for i, (name, buffer) in enumerate(modules):
            file.write(f'\t{{ "{name}", three_embedded_module_{i}, {len(buffer)} }},\n')
        file.write("};\n\n")
        file.write(f"static const int three_embedded_module_count = {len(modules)};\n")
