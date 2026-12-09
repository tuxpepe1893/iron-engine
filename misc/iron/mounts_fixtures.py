"""Generates the small binary fixtures test_mounts.py serves from its test mount: models (GLB, glTF with embedded data,
OBJ with MTL), DDS textures (BC1, BC3, BC5, BC7 and uncompressed), TGA and BMP images. Everything is written from nothing,
so there are no third-party files to license; the Ogg Vorbis and MP3 fixtures are in mounts_tests/fixtures (see the README
there for how they were made).

Pixel values are chosen so the test can check what the engine decoded: BC1 is solid red, BC3 is solid red with alpha 200,
BC5 has red 255 and green 128, the uncompressed images have a known first pixel.
"""

import base64
import json
import re
import struct
import zlib
from pathlib import Path


def png(width, height, rgba):
    """A PNG of one color."""
    raw = b"".join(b"\x00" + bytes(rgba) * width for _ in range(height))

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
        + chunk(b"IDAT", zlib.compress(raw))
        + chunk(b"IEND", b"")
    )


def tga(width, height, bgra):
    """An uncompressed 32 bit TGA of one color (stored B, G, R, A)."""
    header = struct.pack("<BBBHHBHHHHBB", 0, 0, 2, 0, 0, 0, 0, 0, width, height, 32, 0x28)  # top left origin, 8 alpha bits
    return header + bytes(bgra) * (width * height)


def bmp(width, height, rgb):
    """A 24 bit BMP of one color."""
    row = (bytes((rgb[2], rgb[1], rgb[0])) * width)
    row += b"\x00" * (-len(row) % 4)
    pixels = row * height
    return (
        b"BM"
        + struct.pack("<IHHI", 54 + len(pixels), 0, 0, 54)
        + struct.pack("<IiiHHIIiiII", 40, width, height, 1, 24, 0, len(pixels), 2835, 2835, 0, 0)
        + pixels
    )


# ----- DDS -----

DDS_FLAGS = 0x1 | 0x2 | 0x4 | 0x1000
DDS_MIPS = 0x20000


def dds(width, height, data, mips=1, fourcc=None, dxgi=None, pf_flags=0, bits=0, masks=(0, 0, 0, 0)):
    header = bytearray(128 + (20 if dxgi else 0))

    def put(offset, value):
        struct.pack_into("<I", header, offset, value)

    put(0, 0x20534444)
    put(4, 124)
    put(8, DDS_FLAGS | (DDS_MIPS if mips > 1 else 0))
    put(12, height)
    put(16, width)
    put(28, mips if mips > 1 else 0)
    put(76, 32)
    if dxgi:
        put(80, 0x4)
        header[84:88] = b"DX10"
        put(128, dxgi)
        put(132, 3)  # 2D texture
        put(140, 1)  # array size
    elif fourcc:
        put(80, 0x4)
        header[84:88] = fourcc.encode()
    else:
        put(80, pf_flags)
        put(88, bits)
        for offset, mask in zip((92, 96, 100, 104), masks):
            put(offset, mask)
    put(108, 0x1000 | (0x400008 if mips > 1 else 0))
    return bytes(header) + data


def _mip_sizes(width, height, block_bytes):
    sizes = []
    w, h = width, height
    while True:
        sizes.append(max(1, (w + 3) // 4) * max(1, (h + 3) // 4) * block_bytes)
        if w == 1 and h == 1:
            return sizes
        w, h = max(1, w // 2), max(1, h // 2)


def _chain(width, height, block):
    return b"".join(block * (size // len(block)) for size in _mip_sizes(width, height, len(block)))


def dds_bc1_red(width=8, height=8):
    """BC1 (DXT1), solid red, with the whole mip chain."""
    block = struct.pack("<HHI", 0xF800, 0xF800, 0)
    return dds(width, height, _chain(width, height, block), mips=len(_mip_sizes(width, height, 8)), fourcc="DXT1")


def dds_bc3_red_alpha(width=4, height=4):
    """BC3 (DXT5), solid red with alpha 200, one level."""
    block = bytes([200, 200]) + bytes(6) + struct.pack("<HHI", 0xF800, 0xF800, 0)
    return dds(width, height, block, fourcc="DXT5")


def dds_bc5(width=4, height=4):
    """BC5 (ATI2), red 255 and green 128, one level."""
    block = bytes([255, 255]) + bytes(6) + bytes([128, 128]) + bytes(6)
    return dds(width, height, block, fourcc="ATI2")


def dds_bc7(width=8, height=8):
    """BC7 through the DX10 header, with the mip chain. The blocks are mode 6 with all-zero endpoints: black, not meant to be seen."""
    block = bytes([0x40]) + bytes(15)
    return dds(width, height, _chain(width, height, block), mips=len(_mip_sizes(width, height, 16)), dxgi=98)


def dds_rgba8_dx10(width=4, height=2):
    """R8G8B8A8_UNORM through the DX10 header. First pixel (10, 20, 30, 40), the rest (200, 100, 50, 255)."""
    pixels = bytes((10, 20, 30, 40)) + bytes((200, 100, 50, 255)) * (width * height - 1)
    return dds(width, height, pixels, dxgi=28)


def dds_bgra8_legacy(width=4, height=2):
    """32 bit BGRA with bit masks (no DX10 header). First pixel RGBA (10, 20, 30, 40), the rest (200, 100, 50, 255)."""
    pixels = bytes((30, 20, 10, 40)) + bytes((50, 100, 200, 255)) * (width * height - 1)
    return dds(width, height, pixels, pf_flags=0x41, bits=32, masks=(0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000))


def dds_bgr8_legacy(width=2, height=2):
    """24 bit BGR with bit masks. Every pixel RGB (200, 100, 50)."""
    pixels = bytes((50, 100, 200)) * (width * height)
    return dds(width, height, pixels, pf_flags=0x40, bits=24, masks=(0x00FF0000, 0x0000FF00, 0x000000FF, 0))


def dds_a8(width=2, height=2):
    """8 bit alpha only, every pixel 77."""
    return dds(width, height, bytes([77]) * (width * height), pf_flags=0x2, bits=8)


# ----- glTF -----


def _gltf(embed_buffer, texture_png):
    """A model with two triangles in two primitives (two materials), the first textured. Returns (json dict, binary buffer)."""
    buffer = bytearray()
    views, accessors = [], []

    def add(data, component, kind, count, target=None, minmax=None):
        while len(buffer) % 4:
            buffer.append(0)
        views.append({"buffer": 0, "byteOffset": len(buffer), "byteLength": len(data), **({"target": target} if target else {})})
        buffer.extend(data)
        accessor = {"bufferView": len(views) - 1, "componentType": component, "count": count, "type": kind}
        if minmax:
            accessor["min"], accessor["max"] = minmax
        accessors.append(accessor)
        return len(accessors) - 1

    def triangle(z, uv):
        positions = struct.pack("<9f", 0, 0, z, 1, 0, z, 0, 1, z)
        normals = struct.pack("<9f", 0, 0, 1, 0, 0, 1, 0, 0, 1)
        uvs = struct.pack("<6f", *uv)
        indices = struct.pack("<3H", 0, 1, 2)
        return {
            "attributes": {
                "POSITION": add(positions, 5126, "VEC3", 3, 34962, ([0, 0, z], [1, 1, z])),
                "NORMAL": add(normals, 5126, "VEC3", 3, 34962),
                "TEXCOORD_0": add(uvs, 5126, "VEC2", 3, 34962),
            },
            "indices": add(indices, 5123, "SCALAR", 3, 34963),
        }

    first = triangle(0.0, (0, 0, 1, 0, 0, 1))
    second = triangle(1.0, (0, 0, 1, 0, 0, 1))
    first["material"], second["material"] = 0, 1

    image_view = None
    if texture_png:
        while len(buffer) % 4:
            buffer.append(0)
        views.append({"buffer": 0, "byteOffset": len(buffer), "byteLength": len(texture_png)})
        buffer.extend(texture_png)
        image_view = len(views) - 1

    document = {
        "asset": {"version": "2.0", "generator": "iron mounts test"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"name": "Tris", "mesh": 0}],
        "meshes": [{"name": "TwoTris", "primitives": [first, second]}],
        "materials": [
            {"name": "red", "pbrMetallicRoughness": {"baseColorFactor": [1, 0, 0, 1], "metallicFactor": 0.0, "baseColorTexture": {"index": 0}} if image_view is not None else {"baseColorFactor": [1, 0, 0, 1], "metallicFactor": 0.0}},
            {"name": "green", "pbrMetallicRoughness": {"baseColorFactor": [0, 1, 0, 1], "metallicFactor": 0.0}},
        ],
        "bufferViews": views,
        "accessors": accessors,
        "buffers": [{"byteLength": len(buffer)}],
    }
    if image_view is not None:
        document["images"] = [{"bufferView": image_view, "mimeType": "image/png"}]
        document["textures"] = [{"source": 0}]
    if embed_buffer:
        document["buffers"][0]["uri"] = "data:application/octet-stream;base64," + base64.b64encode(bytes(buffer)).decode()
    return document, bytes(buffer)


def glb():
    """A GLB with two single-triangle primitives (materials red, textured with a 2x2 PNG, and green)."""
    document, buffer = _gltf(False, png(2, 2, (255, 255, 255, 255)))
    text = json.dumps(document, separators=(",", ":")).encode()
    text += b" " * (-len(text) % 4)
    buffer += b"\x00" * (-len(buffer) % 4)
    total = 12 + 8 + len(text) + 8 + len(buffer)
    return (
        struct.pack("<4sII", b"glTF", 2, total)
        + struct.pack("<I4s", len(text), b"JSON")
        + text
        + struct.pack("<I4s", len(buffer), b"BIN\x00")
        + buffer
    )


def gltf_embedded():
    """The same model as a .gltf with the buffer in a data: URI (no external files)."""
    document, _ = _gltf(True, None)
    return json.dumps(document).encode()


# ----- OBJ -----

OBJ = """# a quad and a triangle with two materials
mtllib cube.mtl
o parts
v 0 0 0
v 1 0 0
v 1 1 0
v 0 1 0
v 0 0 1
vt 0 0
vt 1 0
vt 1 1
vt 0 1
vn 0 0 1
usemtl red
f 1/1/1 2/2/1 3/3/1 4/4/1
usemtl blue
f 1 2 5
"""

MTL = """newmtl red
Kd 1 0 0
map_Kd ../tex/pic.png
newmtl blue
Kd 0 0 1
"""


def write_all(directory):
    """Write every fixture below `directory` (the folder the test mount serves)."""
    directory = Path(directory)
    files = {
        "models/two_triangles.glb": glb(),
        "models/two_triangles.gltf": gltf_embedded(),
        "models/parts.obj": OBJ.encode(),
        "models/cube.mtl": MTL.encode(),
        "tex/bc1.dds": dds_bc1_red(),
        "tex/bc3.dds": dds_bc3_red_alpha(),
        "tex/bc5.dds": dds_bc5(),
        "tex/bc7.dds": dds_bc7(),
        "tex/rgba8.dds": dds_rgba8_dx10(),
        "tex/bgra8_legacy.dds": dds_bgra8_legacy(),
        "tex/bgr8_legacy.dds": dds_bgr8_legacy(),
        "tex/alpha8.dds": dds_a8(),
        "tex/pic.tga": tga(4, 2, (30, 20, 10, 255)),
        "tex/pic.bmp": bmp(4, 2, (10, 20, 30)),
    }
    for name, data in files.items():
        path = directory / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    return sorted(files)


def stage_mount_files(project):
    """What a project ships for the test mount in res://mounts/tmount: thumbnails (a blue 64x32 one for the model quad.model, a
    green 16x16 one for the texture tex/pic.png, which could also be generated) and the third-party notices."""
    folder = Path(project) / "mounts" / "tmount"
    (folder / "thumbs" / "models").mkdir(parents=True)
    (folder / "thumbs" / "tex").mkdir(parents=True)
    (folder / "thumbs" / "models" / "quad.model.png").write_bytes(png(64, 32, (0, 0, 255, 255)))
    (folder / "thumbs" / "tex" / "pic.png.png").write_bytes(png(16, 16, (0, 255, 0, 255)))
    (folder / "ThirdPartyNotices.txt").write_text("Libfoo 1.2, MIT licence.\nLibbar 3.4, BSD 3-Clause.\n")


# What the engine prints at exit when something was not freed: RID allocations that were leaked, ObjectDB instances that were
# leaked, resources still in use, and the text server's font and shaped text RIDs.
LEAK_PATTERN = re.compile(r"leaked|resources still in use|RID allocations|ObjectDB instances|text server.*(leak|not freed)", re.IGNORECASE)


def problems(lines, ignore=()):
    """The lines of an engine run's output that are an error, a failed error report ("While attempting to print an error") or an
    exit-time leak report, except those that contain a string of `ignore` (errors a test provokes on purpose)."""
    found = []
    for line in lines:
        if line.startswith(("MNT_OK", "MNT_EDITOR_OK")):
            continue
        bad = line.startswith(("ERROR:", "SCRIPT ERROR:", "USER ERROR:", "Unhandled exception")) or "While attempting to print an error" in line or LEAK_PATTERN.search(line)
        if bad and not any(text in line for text in ignore):
            found.append(line)
    return found
