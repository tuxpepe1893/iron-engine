#!/usr/bin/env python3
"""Generate the small glTF fixtures that GltfMeshopt.cs imports.

The output is committed next to this script, so running this is only needed to change the fixtures:

    python3 -m venv venv && venv/bin/pip install numpy meshoptimizer
    venv/bin/python misc/iron/gltf_meshopt_tests/generate_assets.py

Every file is a single self-contained .gltf (data: URI buffers). The "plain" file holds the reference mesh without
any extension; the other files carry the same mesh through KHR_mesh_quantization and KHR_meshopt_compression.
"""

import base64
import json
import math
from pathlib import Path

import meshoptimizer
import numpy as np

OUT = Path(__file__).resolve().parent / "assets"
GRID = 21  # 441 vertices, so the meshopt vertex codec works on more than one block.
ARRAY_BUFFER = 34962
ELEMENT_ARRAY_BUFFER = 34963
FLOAT, SHORT, UBYTE, BYTE, USHORT, UINT = 5126, 5122, 5121, 5120, 5123, 5125


def surface():
    """A bumpy grid in [-1, 1]^3 with smooth normals and UVs, plus triangle and line indices."""
    ys, xs = np.mgrid[0:GRID, 0:GRID]
    u = xs / (GRID - 1)
    v = ys / (GRID - 1)
    px = u * 2 - 1
    py = v * 2 - 1
    pz = 0.5 * np.sin(px * 3.0) * np.cos(py * 2.0)
    # Normal of z = f(x, y) is (-df/dx, -df/dy, 1) normalized.
    dzdx = 0.5 * 3.0 * np.cos(px * 3.0) * np.cos(py * 2.0)
    dzdy = -0.5 * 2.0 * np.sin(px * 3.0) * np.sin(py * 2.0)
    normals = np.stack([-dzdx, -dzdy, np.ones_like(dzdx)], axis=-1)
    normals /= np.linalg.norm(normals, axis=-1, keepdims=True)
    # A third of the normals point away from +z so that the octahedral fold is exercised.
    flip = (xs + ys) % 3 == 0
    normals[flip] = -normals[flip]
    positions = np.stack([px, py, pz], axis=-1).reshape(-1, 3).astype(np.float32)
    normals = normals.reshape(-1, 3).astype(np.float32)
    uvs = np.stack([u, v], axis=-1).reshape(-1, 2).astype(np.float32)
    triangles = []
    for y in range(GRID - 1):
        for x in range(GRID - 1):
            a, b, c, d = y * GRID + x, y * GRID + x + 1, (y + 1) * GRID + x, (y + 1) * GRID + x + 1
            triangles += [a, c, b, b, c, d]
    lines = []
    for x in range(GRID - 1):
        lines += [x, x + 1]
    # 7-bit colour channels in steps of four, which the YCoCg colour filter represents without rounding.
    colors = np.stack([((xs * 6) % 32) * 4, ((ys * 6) % 32) * 4, ((xs * ys) % 32) * 4, np.full_like(xs, 127)], axis=-1)
    return positions, normals, uvs, np.array(triangles, np.uint16), np.array(lines, np.uint32), colors.reshape(-1, 4)


def oct_encode(normals):
    """8-bit octahedral encoding as meshopt_decodeFilterOct expects it: x, y, then z=127 (1.0), then a spare byte."""
    n = normals / np.abs(normals).sum(axis=-1, keepdims=True)
    x, y = n[:, 0].copy(), n[:, 1].copy()
    fold = n[:, 2] < 0
    x[fold] = (1 - np.abs(n[fold, 1])) * np.where(n[fold, 0] >= 0, 1, -1)
    y[fold] = (1 - np.abs(n[fold, 0])) * np.where(n[fold, 1] >= 0, 1, -1)
    out = np.zeros((len(n), 4), np.int8)
    out[:, 0] = np.round(x * 127)
    out[:, 1] = np.round(y * 127)
    out[:, 2] = 127
    return out


def exp_encode(values):
    """Exponential filter: 8-bit exponent (here fixed at -16) and 24-bit signed mantissa per 32-bit word."""
    mantissa = np.round(values.astype(np.float64) * 65536).astype(np.int64)
    assert np.abs(mantissa).max() < (1 << 23)
    words = ((np.int64(-16) & 0xFF) << 24) | (mantissa & 0xFFFFFF)
    return words.astype(np.uint32)


def color_encode(rgba):
    """YCoCg colour filter with 8-bit storage: RGB use 7 bits, alpha 7 bits."""
    r, g, b, a = (rgba[:, i].astype(np.int32) for i in range(4))
    y = np.round((r + 2 * g + b) / 4).astype(np.int32)
    co = np.round((r - b) / 2).astype(np.int32)
    cg = np.round((2 * g - r - b) / 4).astype(np.int32)
    out = np.zeros((len(r), 4), np.uint8)
    out[:, 0], out[:, 1], out[:, 2], out[:, 3] = y, co & 0xFF, cg & 0xFF, a
    return out


def quat_encode(quaternions):
    """meshopt_decodeFilterQuat input: three components in a rotated order plus (scale | index of the fourth)."""
    out = np.zeros((len(quaternions), 4), np.int16)
    s = 32767
    for i, q in enumerate(quaternions):
        q = np.asarray(q, np.float64)
        qc = int(np.argmax(np.abs(q)))
        if q[qc] < 0:
            q = -q
        for slot, comp in enumerate(((qc + 1) & 3, (qc + 2) & 3, (qc + 3) & 3)):
            out[i, slot] = round(q[comp] * s * math.sqrt(2))
        out[i, 3] = (s & ~3) | qc
    return out


class Gltf:
    def __init__(self, required=(), used=()):
        self.views, self.accessors = [], []
        self.required, self.used = list(required), list(used)
        self.data = bytearray()
        self.fallback = 0  # Total uncompressed bytes of the compressed views.

    def view(self, raw, target=None, stride=None, name=None):
        """An uncompressed buffer view."""
        while len(self.data) % 4:
            self.data.append(0)
        view = {"buffer": 0, "byteOffset": len(self.data), "byteLength": len(raw)}
        if target:
            view["target"] = target
        if stride:
            view["byteStride"] = stride
        self.data += raw
        self.views.append(view)
        return len(self.views) - 1

    def packed_view(self, array, mode, count, stride, extension, target=None, filter_name="NONE", encoded=None):
        """A buffer view stored as a meshopt stream in buffer 0; the view itself describes the fallback in buffer 1."""
        while len(self.data) % 4:
            self.data.append(0)
        ext = {
            "buffer": 0,
            "byteOffset": len(self.data),
            "byteLength": len(encoded),
            "byteStride": stride,
            "mode": mode,
            "count": count,
        }
        if filter_name != "NONE":
            ext["filter"] = filter_name
        self.data += encoded
        view = {"buffer": 1, "byteOffset": self.fallback, "byteLength": count * stride, "extensions": {extension: ext}}
        if target:
            view["target"] = target
        if mode == "ATTRIBUTES":
            view["byteStride"] = stride
        self.fallback += count * stride
        self.views.append(view)
        return len(self.views) - 1

    def accessor(self, view, component, count, kind, normalized=False, minmax=None):
        entry = {"bufferView": view, "componentType": component, "count": count, "type": kind}
        if normalized:
            entry["normalized"] = True
        if minmax:
            entry["min"], entry["max"] = minmax
        self.accessors.append(entry)
        return len(self.accessors) - 1

    def document(self, meshes, nodes, animations=None, extension=None):
        buffers = [
            {
                "byteLength": len(self.data),
                "uri": "data:application/octet-stream;base64," + base64.b64encode(bytes(self.data)).decode(),
            }
        ]
        if self.fallback:
            buffers.append({"byteLength": self.fallback, "extensions": {extension: {"fallback": True}}})
        doc = {
            "asset": {"version": "2.0", "generator": "iron gltf_meshopt_tests/generate_assets.py"},
            "scene": 0,
            "scenes": [{"nodes": list(range(len(nodes)))}],
            "nodes": nodes,
            "meshes": meshes,
            "buffers": buffers,
            "bufferViews": self.views,
            "accessors": self.accessors,
        }
        if animations:
            doc["animations"] = animations
        if self.used:
            doc["extensionsUsed"] = self.used
        if self.required:
            doc["extensionsRequired"] = self.required
        return doc


def mesh_doc(kind, extension="KHR_meshopt_compression"):
    positions, normals, uvs, triangles, lines, colors = surface()
    count = len(positions)
    if kind == "plain":
        g = Gltf()
        v_pos = g.view(positions.tobytes(), ARRAY_BUFFER, 12)
        v_nrm = g.view(normals.tobytes(), ARRAY_BUFFER, 12)
        v_uv = g.view(uvs.tobytes(), ARRAY_BUFFER, 8)
        v_tri = g.view(triangles.tobytes(), ELEMENT_ARRAY_BUFFER)
        v_lin = g.view(lines.tobytes(), ELEMENT_ARRAY_BUFFER)
        pos = g.accessor(v_pos, FLOAT, count, "VEC3", minmax=[positions.min(0).tolist(), positions.max(0).tolist()])
        attributes = {
            "POSITION": pos,
            "NORMAL": g.accessor(v_nrm, FLOAT, count, "VEC3"),
            "TEXCOORD_0": g.accessor(v_uv, FLOAT, count, "VEC2"),
        }
        tri = g.accessor(v_tri, USHORT, len(triangles), "SCALAR")
        lin = g.accessor(v_lin, UINT, len(lines), "SCALAR")
    elif kind == "quantized":
        # KHR_mesh_quantization without compression: normalized integers for every attribute.
        g = Gltf(required=["KHR_mesh_quantization"], used=["KHR_mesh_quantization"])
        qpos = np.zeros((count, 4), np.int16)
        qpos[:, :3] = np.round(positions * 32767)
        qnrm = np.zeros((count, 4), np.int8)
        qnrm[:, :3] = np.round(normals * 127)
        quv = np.round(uvs * 65535).astype(np.uint16)
        v_pos = g.view(qpos.tobytes(), ARRAY_BUFFER, 8)
        v_nrm = g.view(qnrm.tobytes(), ARRAY_BUFFER, 4)
        v_uv = g.view(quv.tobytes(), ARRAY_BUFFER, 4)
        v_tri = g.view(triangles.tobytes(), ELEMENT_ARRAY_BUFFER)
        v_lin = g.view(lines.tobytes(), ELEMENT_ARRAY_BUFFER)
        pos = g.accessor(v_pos, SHORT, count, "VEC3", True, [[-32767] * 3, [32767] * 3])
        attributes = {
            "POSITION": pos,
            "NORMAL": g.accessor(v_nrm, BYTE, count, "VEC3", True),
            "TEXCOORD_0": g.accessor(v_uv, USHORT, count, "VEC2", True),
        }
        tri = g.accessor(v_tri, USHORT, len(triangles), "SCALAR")
        lin = g.accessor(v_lin, UINT, len(lines), "SCALAR")
    else:
        g = Gltf(required=[extension], used=[extension])
        if kind == "meshopt":
            # Lossless: every attribute keeps its plain encoding, only the bytes are compressed.
            v_pos = g.packed_view(
                positions,
                "ATTRIBUTES",
                count,
                12,
                extension,
                ARRAY_BUFFER,
                encoded=meshoptimizer.encode_vertex_buffer(positions, count, 12),
            )
            v_nrm = g.packed_view(
                normals,
                "ATTRIBUTES",
                count,
                12,
                extension,
                ARRAY_BUFFER,
                encoded=meshoptimizer.encode_vertex_buffer(normals, count, 12),
            )
            v_uv = g.packed_view(
                uvs,
                "ATTRIBUTES",
                count,
                8,
                extension,
                ARRAY_BUFFER,
                encoded=meshoptimizer.encode_vertex_buffer(uvs, count, 8),
            )
            pos = g.accessor(v_pos, FLOAT, count, "VEC3", minmax=[positions.min(0).tolist(), positions.max(0).tolist()])
            attributes = {
                "POSITION": pos,
                "NORMAL": g.accessor(v_nrm, FLOAT, count, "VEC3"),
                "TEXCOORD_0": g.accessor(v_uv, FLOAT, count, "VEC2"),
            }
        else:  # "filtered": every attribute goes through a meshopt filter and a quantized accessor type.
            g.required.append("KHR_mesh_quantization")
            g.used.append("KHR_mesh_quantization")
            words = exp_encode(positions)
            v_pos = g.packed_view(
                positions,
                "ATTRIBUTES",
                count,
                12,
                extension,
                ARRAY_BUFFER,
                "EXPONENTIAL",
                meshoptimizer.encode_vertex_buffer(words, count, 12),
            )
            v_nrm = g.packed_view(
                normals,
                "ATTRIBUTES",
                count,
                4,
                extension,
                ARRAY_BUFFER,
                "OCTAHEDRAL",
                meshoptimizer.encode_vertex_buffer(oct_encode(normals), count, 4),
            )
            v_uv = g.packed_view(
                uvs,
                "ATTRIBUTES",
                count,
                8,
                extension,
                ARRAY_BUFFER,
                encoded=meshoptimizer.encode_vertex_buffer(uvs, count, 8),
            )
            v_col = g.packed_view(
                colors,
                "ATTRIBUTES",
                count,
                4,
                extension,
                ARRAY_BUFFER,
                "COLOR",
                meshoptimizer.encode_vertex_buffer(color_encode(colors), count, 4),
            )
            pos = g.accessor(v_pos, FLOAT, count, "VEC3", minmax=[positions.min(0).tolist(), positions.max(0).tolist()])
            attributes = {
                "POSITION": pos,
                "NORMAL": g.accessor(v_nrm, BYTE, count, "VEC3", True),
                "TEXCOORD_0": g.accessor(v_uv, FLOAT, count, "VEC2"),
                "COLOR_0": g.accessor(v_col, UBYTE, count, "VEC4", True),
            }
        v_tri = g.packed_view(
            triangles,
            "TRIANGLES",
            len(triangles),
            2,
            extension,
            ELEMENT_ARRAY_BUFFER,
            encoded=meshoptimizer.encode_index_buffer(triangles, len(triangles), count),
        )
        v_lin = g.packed_view(
            lines,
            "INDICES",
            len(lines),
            4,
            extension,
            ELEMENT_ARRAY_BUFFER,
            encoded=meshoptimizer.encode_index_sequence(lines, len(lines), count),
        )
        tri = g.accessor(v_tri, USHORT, len(triangles), "SCALAR")
        lin = g.accessor(v_lin, UINT, len(lines), "SCALAR")
    meshes = [
        {
            "primitives": [
                {"attributes": attributes, "indices": tri, "mode": 4},
                {"attributes": {"POSITION": pos}, "indices": lin, "mode": 1},
            ]
        }
    ]
    return g.document(meshes, [{"mesh": 0}], extension=extension)


ROTATIONS = [
    [0.0, 0.0, 0.0, 1.0],
    [0.5, 0.5, 0.5, 0.5],
    [0.0, 0.7071068, 0.0, 0.7071068],
    [-0.4, 0.2, 0.1, 0.8888194],
    [0.1, 0.2, 0.9, 0.3741657],
]
ROTATIONS = [list(np.array(q) / np.linalg.norm(q)) for q in ROTATIONS]


def quaternion_doc(extension="KHR_meshopt_compression"):
    g = Gltf(required=[extension], used=[extension])
    times = np.arange(len(ROTATIONS), dtype=np.float32) * 0.25
    encoded = quat_encode(ROTATIONS)
    v_time = g.view(times.tobytes())
    v_rot = g.packed_view(
        encoded,
        "ATTRIBUTES",
        len(ROTATIONS),
        8,
        extension,
        None,
        "QUATERNION",
        meshoptimizer.encode_vertex_buffer(encoded, len(ROTATIONS), 8),
    )
    time = g.accessor(v_time, FLOAT, len(times), "SCALAR", minmax=[[0.0], [float(times[-1])]])
    rot = g.accessor(v_rot, SHORT, len(ROTATIONS), "VEC4", True)
    animation = {
        "samplers": [{"input": time, "output": rot, "interpolation": "LINEAR"}],
        "channels": [{"sampler": 0, "target": {"node": 0, "path": "rotation"}}],
    }
    doc = g.document([], [{"name": "Spinner"}], [animation], extension=extension)
    return doc


def write(name, doc):
    (OUT / name).write_text(json.dumps(doc, indent=1) + "\n")
    print("wrote", name, (OUT / name).stat().st_size, "bytes")


def corrupt(doc):
    doc = json.loads(json.dumps(doc))
    uri = doc["buffers"][0]["uri"]
    raw = bytearray(base64.b64decode(uri.split(",", 1)[1]))
    for i in range(0, 16):
        raw[i] = 0xFF  # The vertex codec header must be 0xa0 | version.
    doc["buffers"][0]["uri"] = "data:application/octet-stream;base64," + base64.b64encode(bytes(raw)).decode()
    return doc


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True)
    write("plain.gltf", mesh_doc("plain"))
    write("quantized.gltf", mesh_doc("quantized"))
    write("meshopt.gltf", mesh_doc("meshopt"))
    write("meshopt_ext.gltf", mesh_doc("meshopt", "EXT_meshopt_compression"))
    write("meshopt_filters.gltf", mesh_doc("filtered"))
    write("meshopt_quaternion.gltf", quaternion_doc())
    write("meshopt_corrupt.gltf", corrupt(mesh_doc("meshopt")))
    oversized = mesh_doc("meshopt")
    oversized["bufferViews"][0]["extensions"]["KHR_meshopt_compression"]["count"] *= 4
    write("meshopt_oversized.gltf", oversized)
    # count * byteStride wraps to zero in 64-bit arithmetic, so a naive size check would pass.
    overflow = mesh_doc("meshopt")
    overflow["bufferViews"][0]["extensions"]["KHR_meshopt_compression"]["count"] = 2**62
    write("meshopt_overflow.gltf", overflow)
    unsupported = mesh_doc("plain")
    unsupported["extensionsUsed"] = unsupported["extensionsRequired"] = ["KHR_draco_mesh_compression"]
    write("unsupported_required.gltf", unsupported)
