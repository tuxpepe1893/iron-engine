#!/usr/bin/env python3
"""Generate the Iron Engine icons, splashes and logos of every platform from the master art.

Master art, in misc/iron/branding:
- IronEngine.icns: the packaged macOS icon (the Icon Composer rendering, up to 256 px). It is the source of the
  embedded editor and project icons and of every raster icon up to 256 px.
- IronEngine.icon: the Icon Composer document. Its 1024 px light layer is the source of larger renditions, of the
  glyph-only Android adaptive and monochrome layers, and of the compiled macOS asset catalog.

The marketing logos in misc/logo (icon, and icon with the "iron" wordmark, plain and outlined) are drawn too when
fontTools and the Inter font are installed.

Raster outputs keep the pixel size of the file they replace, except the macOS .icns files, which get every size from
16 to 1024 px. Run with Pillow (WebP support required), then review and commit the regenerated files.

The script runs on Linux, macOS and Windows. .icns files are read and written in Python (no iconutil). The only step
that needs macOS is compiling the Liquid Glass asset catalog misc/dist/macos_tools.app/Contents/Resources/Assets.car
with `xcrun actool`: elsewhere it is skipped with a message. The catalog is not committed until it has been built on a
Mac: without it the editor bundle carries no CFBundleIconName and macOS uses IronEngine.icns. Once Assets.car exists,
platform/macos/platform_macos_builders.py adds CFBundleIconName=IronEngine to the editor Info.plist.
Run `python3 misc/iron/sync_branding.py --rebuild-catalog` on a Mac, then commit Assets.car (also after changing
IronEngine.icon).
"""

import argparse
import base64
import hashlib
import io
import json
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[2]
BRANDING = ROOT / "misc/iron/branding"
ICNS = BRANDING / "IronEngine.icns"
ICON_DOCUMENT = BRANDING / "IronEngine.icon"
LIGHT_LAYER = ICON_DOCUMENT / "Assets/IronLight.png"

# Glyph colour of the light layer, used for the Android foreground layer.
GLYPH_COLOR = (40, 47, 57)

ANDROID_RES = ROOT / "platform/android/java/lib/src/main/res"
ANDROID_DENSITIES = ("mipmap", "mipmap-mdpi", "mipmap-hdpi", "mipmap-xhdpi", "mipmap-xxhdpi", "mipmap-xxxhdpi")

# Area of the upstream logo on the project document icon, in 1024 px units, for the large (64 px and up),
# small (32 px) and extra small (16 px) artwork.
DOCUMENT_LOGO = {"large": (283, 326, 741, 758), "small": (283, 360, 741, 792), "extra_small": (216, 320, 808, 879)}


# .icns entry types per pixel size, like iconutil writes them (16 and 32 px at 1x, then the @2x and larger sizes).
ICNS_TYPES = {
    16: ("ic04",),
    32: ("ic05", "ic11"),
    64: ("ic12",),
    128: ("ic07",),
    256: ("ic08", "ic13"),
    512: ("ic09", "ic14"),
    1024: ("ic10",),
}
ICNS_SIZES = {kind: size for size, kinds in ICNS_TYPES.items() for kind in kinds}
ARGB_TYPES = ("ic04", "ic05")


def _pack_rle(data):
    out = bytearray()
    position = 0
    while position < len(data):
        run = 1
        while position + run < len(data) and run < 130 and data[position + run] == data[position]:
            run += 1
        if run >= 3:
            out += bytes((run + 125, data[position]))
            position += run
            continue
        end = position
        while (
            end < len(data)
            and end - position < 128
            and not (end + 2 < len(data) and data[end] == data[end + 1] == data[end + 2])
        ):
            end += 1
        end = max(end, position + 1)
        out += bytes((end - position - 1,)) + data[position:end]
        position = end
    return bytes(out)


def _argb_entry(image):
    channels = image.convert("RGBA").split()
    planes = (channels[3], channels[0], channels[1], channels[2])
    return b"ARGB" + b"".join(_pack_rle(plane.tobytes()) for plane in planes)


def _decode_argb(data, size):
    count = size * size
    body = data[4:]
    planes = []
    position = 0
    for _ in range(4):
        # Decode plane by plane: the decoder stops at `count` bytes, so find where its input ended.
        plane = bytearray()
        while len(plane) < count:
            control = body[position]
            position += 1
            if control < 128:
                plane += body[position : position + control + 1]
                position += control + 1
            else:
                plane += body[position : position + 1] * (control - 125)
                position += 1
        planes.append(Image.frombytes("L", (size, size), bytes(plane[:count])))
    alpha, red, green, blue = planes
    return Image.merge("RGBA", (red, green, blue, alpha))


def read_icns(icns):
    """Return {pixel size: RGBA image} of an .icns file with PNG and ARGB entries."""
    data = Path(icns).read_bytes()
    if data[:4] != b"icns":
        raise ValueError(f"{icns} is not an icns file")
    renditions = {}
    position = 8
    while position + 8 <= len(data):
        kind = data[position : position + 4].decode("latin-1")
        length = struct.unpack(">I", data[position + 4 : position + 8])[0]
        payload = data[position + 8 : position + length]
        position += length
        size = ICNS_SIZES.get(kind)
        if size is None or size in renditions:
            continue
        if payload[:4] == b"ARGB":
            renditions[size] = _decode_argb(payload, size)
        else:
            renditions[size] = Image.open(io.BytesIO(payload)).convert("RGBA")
    return renditions


def write_icns(renditions, output):
    """Write an .icns file with the entries `iconutil` writes for the given {pixel size: image} (no "info" entry)."""
    entries = []
    for size in sorted(renditions):
        image = renditions[size]
        if size not in ICNS_TYPES or image.size != (size, size):
            raise ValueError(f"No icns entry for a {image.width}x{image.height} px rendition ({size})")
        for kind in ICNS_TYPES[size]:
            payload = _argb_entry(image) if kind in ARGB_TYPES else png_bytes(image)
            entries.append(kind.encode("ascii") + struct.pack(">I", len(payload) + 8) + payload)
    body = b"".join(entries)
    Path(output).write_bytes(b"icns" + struct.pack(">I", len(body) + 8) + body)


def has_macos_tools():
    return sys.platform == "darwin" and shutil.which("xcrun") is not None


class Art:
    def __init__(self, renditions):
        self.renditions = renditions
        self.light = Image.open(LIGHT_LAYER).convert("RGBA")
        self._master = None
        self._glyph = None

    def master(self):
        """The rounded app icon at 1024 px, matching the geometry of the packaged macOS icon."""
        if self._master is None:
            big = 2048
            side = round(big * 824 / 1024)
            offset = (big - side) // 2
            mask = Image.new("L", (big, big), 0)
            ImageDraw.Draw(mask).rounded_rectangle(
                (offset, offset, offset + side - 1, offset + side - 1), radius=round(side * 0.225), fill=255
            )
            tile = Image.new("RGBA", (big, big), (0, 0, 0, 0))
            tile.paste(self.light.resize((side, side), Image.LANCZOS), (offset, offset))
            tile.putalpha(mask)
            shadow = Image.new("RGBA", (big, big), (0, 0, 0, 0))
            blurred = mask.point(lambda value: round(value * 0.3)).filter(ImageFilter.GaussianBlur(big * 0.012))
            shadow.putalpha(ImageChops.offset(blurred, 0, round(big * 0.008)))
            self._master = Image.alpha_composite(shadow, tile).resize((1024, 1024), Image.LANCZOS)
        return self._master

    def icon(self, size):
        """The rounded app icon with its transparent margin, `size` px square."""
        if size in self.renditions:
            return self.renditions[size].copy()
        larger = [rendition for rendition in self.renditions if rendition > size]
        source = self.renditions[min(larger)] if larger and size <= 256 else self.master()
        return source.resize((size, size), Image.LANCZOS)

    def glyph_alpha(self, size):
        """Coverage of the "Z" glyph of the light layer (full bleed art), `size` px square.

        The glyph is its dark area plus every lighter spot inside it, so the specular highlight on the glyph stays
        opaque (a luminance ramp made it partly transparent). The background around the glyph is lighter than 150.
        """
        if self._glyph is None:
            big = 2048
            luminance = self.light.convert("L").resize((big, big), Image.BICUBIC)
            mask = luminance.point(lambda value: 255 if value < 150 else 0)
            ImageDraw.floodfill(mask, (0, 0), 128)
            self._glyph = mask.point(lambda value: 0 if value == 128 else 255)
        # Box filtering the 2048 px mask gives each pixel its exact coverage, without ringing outside the glyph.
        return self._glyph.resize((size, size), Image.BOX)

    def background(self, size):
        """The light layer without its glyph, as a smooth gradient, `size` px square."""
        alpha = self.glyph_alpha(1024)
        weight = ImageChops.invert(alpha)
        rgb = self.light.convert("RGB")
        weighted = ImageChops.multiply(rgb, Image.merge("RGB", (weight, weight, weight)))
        # Normalized convolution: blur the glyph-free colour and its coverage alike and divide, which fills the
        # glyph with the surrounding gradient.
        small = 128
        colour = weighted.resize((small, small), Image.BOX).filter(ImageFilter.GaussianBlur(12))
        coverage = weight.resize((small, small), Image.BOX).filter(ImageFilter.GaussianBlur(12))
        pixels = colour.load()
        cover = coverage.load()
        for y in range(small):
            for x in range(small):
                total = max(cover[x, y], 1)
                pixels[x, y] = tuple(min(255, round(channel * 255 / total)) for channel in pixels[x, y])
        smooth = colour.resize((size, size), Image.BICUBIC).filter(ImageFilter.GaussianBlur(size / 128))
        return smooth.convert("RGBA")


def png_bytes(image):
    stream = io.BytesIO()
    image.save(stream, format="PNG", optimize=True)
    return stream.getvalue()


def embedded_svg(image, size):
    encoded = base64.b64encode(png_bytes(image)).decode("ascii")
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" '
        f'width="{size}" height="{size}" viewBox="0 0 {size} {size}">'
        f'<image width="{size}" height="{size}" xlink:href="data:image/png;base64,{encoded}"/></svg>\n'
    )


def save_raster(image, path):
    if path.suffix == ".webp":
        image.save(path, format="WEBP", lossless=True, quality=100, method=6)
    else:
        image.save(path, format="PNG", optimize=True)


def centered(image, size):
    canvas = Image.new("RGBA", size, (0, 0, 0, 0))
    canvas.alpha_composite(image, ((size[0] - image.width) // 2, (size[1] - image.height) // 2))
    return canvas


def console_badge(icon):
    """Overlay a terminal prompt badge on the bottom right corner, like the upstream console executable icon."""
    size = 1024
    badge = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(badge)
    box = (500, 560, 980, 960)
    draw.rounded_rectangle(box, radius=48, fill=(31, 35, 41, 255), outline=(224, 224, 224, 255), width=24)
    draw.line([(590, 660), (690, 760), (590, 860)], fill=(224, 224, 224, 255), width=44, joint="curve")
    draw.line([(730, 860), (890, 860)], fill=(224, 224, 224, 255), width=44)
    return Image.alpha_composite(icon.resize((size, size), Image.LANCZOS), badge)


def write_existing_outputs(art):
    """The engine's embedded icons: raster copies of the 256 px icon and SVG wrappers around it."""
    image = art.icon(256)
    for target in ("icon.png", "logo.png", "main/app_icon.png", "main/splash.png", "main/splash_editor.png"):
        save_raster(image, ROOT / target)
    encoded = base64.b64encode(png_bytes(image)).decode("ascii")
    for target, size in (
        ("icon.svg", 256),
        ("logo.svg", 256),
        ("platform/android/java/app/src/instrumented/assets/icon.svg", 256),
        ("editor/icons/DefaultProjectIcon.svg", 128),
        ("editor/icons/IronEngine.svg", 16),
        ("editor/icons/IronEngineMonochrome.svg", 16),
    ):
        (ROOT / target).write_text(
            f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" '
            f'width="{size}" height="{size}" viewBox="0 0 {size} {size}">'
            f'<image width="{size}" height="{size}" xlink:href="data:image/png;base64,{encoded}"/></svg>\n'
        )
    # Editor logos with their own embedded raster size: (file, pixel size of the embedded icon, svg size).
    for target, pixels, size in (
        ("editor/icons/IronEngineFile.svg", 64, 64),
        ("editor/icons/Logo.svg", 128, 64),
        ("editor/icons/TitleBarLogo.svg", 64, 24),
    ):
        (ROOT / target).write_text(embedded_svg(art.icon(pixels), size))
    write_instrumented_import(image)


def write_instrumented_import(image):
    """Refresh the committed import cache of the instrumented test project's icon.svg (a lossless WebP texture)."""
    assets = ROOT / "platform/android/java/app/src/instrumented/assets"
    cache = next((assets / ".godot/imported").glob("icon.svg-*.ctex"), None)
    if cache is None:
        return
    stream = io.BytesIO()
    image.save(stream, format="WEBP", lossless=True, quality=100, method=6)
    webp = stream.getvalue()
    old = cache.read_bytes()
    # CompressedTexture2D header: "GST2", version, width, height, flags and mipmap count, then the data format
    # (2 = WebP), 16 bit width and height, mipmap count, pixel format, and the size of the WebP stream that follows.
    header = bytearray(old[:52])
    struct.pack_into("<II", header, 8, image.width, image.height)
    struct.pack_into("<HH", header, 40, image.width, image.height)
    cache.write_bytes(bytes(header) + struct.pack("<I", len(webp)) + webp)
    md5 = cache.with_name(cache.name.rsplit(".", 1)[0] + ".md5")
    source = hashlib.md5((assets / "icon.svg").read_bytes()).hexdigest()
    md5.write_text(f'source_md5="{source}"\ndest_md5="{hashlib.md5(cache.read_bytes()).hexdigest()}"\n')


def write_windows(art):
    sizes = (16, 32, 48, 64, 128, 256)
    console = console_badge(art.master())
    for target, source in (("platform/windows/iron.ico", None), ("platform/windows/iron_console.ico", console)):
        images = [art.icon(size) if source is None else source.resize((size, size), Image.LANCZOS) for size in sizes]
        images[-1].save(ROOT / target, format="ICO", sizes=[(size, size) for size in sizes], append_images=images[:-1])
    (ROOT / "misc/dist/windows/icon_console.svg").write_text(
        embedded_svg(console.resize((256, 256), Image.LANCZOS), 256)
    )


def catalog_has_app_icon(path):
    if not path.is_file():
        return False
    info = subprocess.run(["xcrun", "assetutil", "--info", str(path)], check=True, capture_output=True, text=True)
    return any(entry.get("Name") == "IronEngine" for entry in json.loads(info.stdout) if isinstance(entry, dict))


def compile_catalog(resources, directory):
    """Compile IronEngine.icon into Assets.car (native light/dark Liquid Glass renditions). Needs Xcode."""
    catalog = Path(directory) / "catalog"
    catalog.mkdir()
    # Same catalog as misc/iron/package_macos.py: native light/dark Liquid Glass renditions named "IronEngine".
    subprocess.run(
        [
            "xcrun",
            "actool",
            str(ICON_DOCUMENT),
            "--compile",
            str(catalog),
            "--output-format",
            "human-readable-text",
            "--lightweight-asset-runtime-mode",
            "enabled",
            "--app-icon",
            "IronEngine",
            "--include-all-app-icons",
            "--enable-on-demand-resources",
            "NO",
            "--development-region",
            "en",
            "--target-device",
            "mac",
            "--minimum-deployment-target",
            "26",
            "--platform",
            "macosx",
            "--output-partial-info-plist",
            str(catalog / "partial.plist"),
        ],
        check=True,
        stdout=subprocess.DEVNULL,
        timeout=120,
    )
    shutil.copy2(catalog / "Assets.car", resources / "Assets.car")


def write_macos(art, directory, rebuild_catalog):
    resources = ROOT / "misc/dist/macos_tools.app/Contents/Resources"
    # The packaged icon stops at 256 px: add the 32, 512 and 1024 px renditions that Finder and the Dock use on Retina
    # displays (exported games without an icon of their own use the template icon).
    icns = {size: art.icon(size) for size in (16, 32, 64, 128, 256, 512, 1024)}
    write_icns(icns, resources / "IronEngine.icns")
    write_icns(icns, ROOT / "misc/dist/macos_template.app/Contents/Resources/icon.icns")
    # actool output differs on every run (UUIDs, timestamps), so only rebuild the catalog when asked to or when it
    # does not hold the Iron app icon yet. It needs Xcode: elsewhere the catalog is left as it is.
    if not has_macos_tools():
        catalog = resources / "Assets.car"
        print(
            "SKIPPED (needs macOS with Xcode): misc/dist/macos_tools.app/Contents/Resources/Assets.car "
            + (
                "keeps the art of the last macOS run"
                if catalog.is_file()
                else "is not committed, macOS uses IronEngine.icns"
            )
            + ". Run `python3 misc/iron/sync_branding.py --rebuild-catalog` on a Mac to refresh it."
        )
    elif rebuild_catalog or not catalog_has_app_icon(resources / "Assets.car"):
        compile_catalog(resources, directory)

    # Project document icon: the page and its "PROJECT" label stay, the logo becomes the Iron icon.
    project = resources / "Project.icns"
    renditions = read_icns(project)
    changed = False
    for size, image in renditions.items():
        kind = "extra_small" if size <= 16 else "small" if size <= 32 else "large"
        left, top, right, bottom = (round(value * size / 1024) for value in DOCUMENT_LOGO[kind])
        patched = image.copy()
        ImageDraw.Draw(patched).rectangle((left, top, right - 1, bottom - 1), fill=(255, 255, 255, 255))
        side = min(right - left, bottom - top)
        patched.alpha_composite(art.icon(side), (left + (right - left - side) // 2, top + (bottom - top - side) // 2))
        # The small .icns entries are stored with a lossy encoding: ignore its rounding so reruns are stable.
        if max(high for _, high in ImageChops.difference(patched, image).getextrema()) > 4:
            renditions[size] = patched
            changed = True
    if changed:
        write_icns(renditions, project)


def write_document_svgs(art):
    for name, width in (("project", 1024), ("project_small", 32), ("project_extra_small", 16)):
        path = ROOT / f"misc/dist/document_icons/{name}.svg"
        text = path.read_text()
        kind = name.removeprefix("project_") if name != "project" else "large"
        left, top, right, bottom = (value * width / 1024 for value in DOCUMENT_LOGO[kind])
        side = min(right - left, bottom - top)
        x, y = left + (right - left - side) / 2, top + (bottom - top - side) / 2
        encoded = base64.b64encode(png_bytes(art.icon(256 if width > 32 else 64))).decode("ascii")
        element = (
            f'<image id="iron-logo" x="{x:g}" y="{y:g}" width="{side:g}" height="{side:g}" '
            f'xlink:href="data:image/png;base64,{encoded}"/>'
        )
        text, count = re.subn(r'<g stroke-width="\.32">.*?</g>|<image id="iron-logo"[^>]*/>', element, text, flags=re.S)
        if count != 1:
            raise RuntimeError(f"Cannot find the logo of {path}")
        path.write_text(text)


# The wordmark of the marketing logos in misc/logo: Inter (SIL OFL, also in thirdparty/fonts) in a 1024 x 414 canvas.
LOGO_FONT_DIRECTORIES = (
    Path("/usr/share/fonts/opentype/inter"),
    Path("/Library/Fonts"),
    Path.home() / "Library/Fonts",
    Path.home() / ".fonts",
    Path("C:/Windows/Fonts"),
)
LOGO_TITLE = {"text": "iron", "font": "Inter-Bold.otf", "size": 250, "x": 424, "baseline": 230, "fill": "#282f39"}
LOGO_SUBTITLE = {
    "text": "Game engine",
    "font": "Inter-Regular.otf",
    "size": 80,
    "x": 430,
    "baseline": 330,
    "fill": "#6d6e71",
}
LOGO_ICON = {"x": 0, "y": 7, "size": 400}
LOGO_OUTLINE_WIDTH = 16


def find_logo_font(name):
    for directory in LOGO_FONT_DIRECTORIES:
        if (directory / name).is_file():
            return directory / name
    raise RuntimeError(f"Cannot find the font {name} for the logos (install the Inter font family)")


def glyph_runs(line):
    """Lay out `line` without kerning: the SVG path of its outline and the (character, x) pairs, in canvas units."""
    from fontTools.pens.svgPathPen import SVGPathPen
    from fontTools.pens.transformPen import TransformPen
    from fontTools.ttLib import TTFont

    font = TTFont(find_logo_font(line["font"]))
    glyphs = font.getGlyphSet()
    cmap = font.getBestCmap()
    scale = line["size"] / font["head"].unitsPerEm
    path = SVGPathPen(glyphs, ntos=lambda value: f"{value:.2f}".rstrip("0").rstrip("."))
    positions = []
    x = float(line["x"])
    for character in line["text"]:
        name = cmap[ord(character)]
        positions.append((character, x))
        glyphs[name].draw(TransformPen(path, (scale, 0, 0, -scale, x, line["baseline"])))
        x += glyphs[name].width * scale
    return path.getCommands(), positions


def draw_logo_text(canvas, line, positions, scale):
    draw = ImageDraw.Draw(canvas)
    font = ImageFont.truetype(str(find_logo_font(line["font"])), round(line["size"] * scale))
    for character, x in positions:
        draw.text((x * scale, line["baseline"] * scale), character, font=font, fill=line["fill"], anchor="ls")


def outlined_icon(icon, margin):
    """`icon` on a white halo that extends `margin` px around its silhouette."""
    pad = margin * 2
    canvas = Image.new("RGBA", (icon.width + pad, icon.height + pad), (0, 0, 0, 0))
    canvas.alpha_composite(icon, (margin, margin))
    mask = canvas.getchannel("A").point(lambda value: 255 if value > 24 else 0)
    mask = mask.filter(ImageFilter.MaxFilter(margin * 2 + 1)).filter(ImageFilter.GaussianBlur(0.75))
    halo = Image.new("RGBA", canvas.size, (255, 255, 255, 0))
    halo.putalpha(mask)
    return Image.alpha_composite(halo, canvas)


def image_element(image, x, y, width, height):
    encoded = base64.b64encode(png_bytes(image)).decode("ascii")
    return f'<image x="{x:g}" y="{y:g}" width="{width:g}" height="{height:g}" xlink:href="data:image/png;base64,{encoded}"/>'


def write_logos(art):
    """The marketing logos of misc/logo: the icon, and the icon with the "iron" wordmark, plain and with a white outline.

    The outlined variants are for dark backgrounds. The SVGs keep the wordmark as paths, so they do not need the font.
    Needs fontTools and the Inter font, and is skipped without them.
    """
    try:
        import fontTools  # noqa: F401

        title_path, title_positions = glyph_runs(LOGO_TITLE)
        subtitle_path, subtitle_positions = glyph_runs(LOGO_SUBTITLE)
    except (ImportError, RuntimeError) as error:
        print(f"Skipping misc/logo: {error}")
        return
    header = '<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="{w}" height="{h}" viewBox="0 0 {w} {h}">'
    logo_dir = ROOT / "misc/logo"

    # Icon: a 1024 unit canvas that embeds the 512 px rendition.
    source = art.icon(512)
    margin = 24
    (logo_dir / "icon.svg").write_text(
        header.format(w=1024, h=1024) + image_element(source, 0, 0, 1024, 1024) + "</svg>\n"
    )
    save_raster(art.icon(256), logo_dir / "icon.png")
    outlined = outlined_icon(source, margin)
    (logo_dir / "icon_outlined.svg").write_text(
        header.format(w=outlined.width * 2, h=outlined.height * 2)
        + image_element(outlined, 0, 0, outlined.width * 2, outlined.height * 2)
        + "</svg>\n"
    )
    save_raster(outlined.resize((256, 256), Image.LANCZOS), logo_dir / "icon_outlined.png")

    # Icon and wordmark.
    icon = LOGO_ICON
    for outline in (False, True):
        art_icon = art.icon(512)
        scale = 4
        canvas = Image.new("RGBA", (1024 * scale, 414 * scale), (0, 0, 0, 0))
        svg = [header.format(w=1024, h=414)]
        if outline:
            ring = round(LOGO_OUTLINE_WIDTH / 2 * 512 / icon["size"])
            halo = outlined_icon(art_icon, ring)
            offset = round(ring * icon["size"] / 512)
            side = halo.width * icon["size"] / 512
            svg.append(image_element(halo, icon["x"] - offset, icon["y"] - offset, side, side))
            canvas.alpha_composite(
                halo.resize((round(side * scale), round(side * scale)), Image.LANCZOS),
                ((icon["x"] - offset) * scale, (icon["y"] - offset) * scale),
            )
            for path, line in ((title_path, LOGO_TITLE), (subtitle_path, LOGO_SUBTITLE)):
                svg.append(
                    f'<path fill="none" stroke="#fff" stroke-linejoin="round" stroke-width="{LOGO_OUTLINE_WIDTH}" d="{path}"/>'
                )
            stroke = Image.new("RGBA", canvas.size, (0, 0, 0, 0))
            for line, positions in ((LOGO_TITLE, title_positions), (LOGO_SUBTITLE, subtitle_positions)):
                draw_logo_text(stroke, dict(line, fill="#ffffff"), positions, scale)
            grown = stroke.getchannel("A").filter(ImageFilter.MaxFilter(LOGO_OUTLINE_WIDTH * scale // 2 * 2 + 1))
            white = Image.new("RGBA", canvas.size, (255, 255, 255, 0))
            white.putalpha(grown)
            canvas = Image.alpha_composite(white, canvas)
        else:
            svg.append(image_element(art_icon, icon["x"], icon["y"], icon["size"], icon["size"]))
            canvas.alpha_composite(
                art_icon.resize((icon["size"] * scale,) * 2, Image.LANCZOS), (icon["x"] * scale, icon["y"] * scale)
            )
        for line, path, positions in (
            (LOGO_TITLE, title_path, title_positions),
            (LOGO_SUBTITLE, subtitle_path, subtitle_positions),
        ):
            svg.append(f'<path fill="{line["fill"]}" d="{path}"/>')
            draw_logo_text(canvas, line, positions, scale)
        svg.append("</svg>\n")
        name = "logo_outlined" if outline else "logo"
        (logo_dir / f"{name}.svg").write_text("".join(svg))
        save_raster(canvas.resize((512, 207), Image.LANCZOS), logo_dir / f"{name}.png")


def write_web(art):
    encoded = base64.b64encode(png_bytes(art.icon(512))).decode("ascii")
    (ROOT / "misc/dist/html/logo.svg").write_text(
        '<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" '
        'width="1024" height="414" viewBox="0 0 1024 414">'
        f'<image x="0" y="0" width="414" height="414" xlink:href="data:image/png;base64,{encoded}"/>'
        '<text x="440" y="242" fill="#e0e0e0" font-family="system-ui, -apple-system, \'Segoe UI\', Roboto, sans-serif" '
        'font-size="100" font-weight="700">Iron Engine</text></svg>\n'
    )


def write_android(art):
    for density in ANDROID_DENSITIES:
        directory = ANDROID_RES / density
        size = Image.open(directory / "icon.webp").width
        save_raster(art.icon(size), directory / "icon.webp")
        layer = Image.open(directory / "icon_foreground.webp").width
        # Adaptive icon layers are 108 dp, of which the launcher shows the 72 dp center: draw the glyph at the size
        # it has on the full icon.
        glyph = round(layer * 72 / 108)
        alpha = art.glyph_alpha(glyph)
        foreground = Image.new("RGBA", (glyph, glyph), GLYPH_COLOR + (255,))
        foreground.putalpha(alpha)
        save_raster(centered(foreground, (layer, layer)), directory / "icon_foreground.webp")
        monochrome = Image.new("RGBA", (glyph, glyph), (255, 255, 255, 255))
        monochrome.putalpha(alpha)
        save_raster(centered(monochrome, (layer, layer)), directory / "icon_monochrome.webp")
        save_raster(art.background(layer), directory / "icon_background.webp")
    # Android 12+ splash icon: shown inside a circle of two thirds of its size, so the whole rounded icon fits.
    splash = ANDROID_RES / "drawable/splash_icon.webp"
    size = Image.open(splash).width
    save_raster(centered(art.icon(round(size * 290 / 432)), (size, size)), splash)
    for path in (ROOT / "platform/android/java/editor/src").glob("*/assets/vr_splash.png"):
        save_raster(centered(art.icon(256), Image.open(path).size), path)


def write_apple_embedded(art):
    imageset = ROOT / "misc/dist/apple_embedded_xcode/godot_apple_embedded/Images.xcassets/SplashImage.imageset"
    for path in sorted(imageset.glob("splash@*.png")):
        save_raster(centered(art.icon(256), Image.open(path).size), path)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument(
        "--rebuild-catalog",
        action="store_true",
        help="Recompile misc/dist/macos_tools.app/Contents/Resources/Assets.car (macOS only; after changing IronEngine.icon)",
    )
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="iron-branding-") as directory:
        art = Art(read_icns(ICNS))
        write_existing_outputs(art)
        write_windows(art)
        write_macos(art, directory, args.rebuild_catalog)
        write_document_svgs(art)
        write_web(art)
        write_logos(art)
        write_android(art)
        write_apple_embedded(art)


if __name__ == "__main__":
    main()
