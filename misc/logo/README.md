# Iron Engine logo art: what is known

This file records what the repository itself shows about the Iron Engine logo and brand art. Anything the repository
does not show is marked "to be confirmed by the maintainer" and is not guessed.

## Files

| Files | What they are |
|---|---|
| `icon.svg`, `icon.png`, `icon_outlined.svg`, `icon_outlined.png` | The Iron "r" glyph icon, plain and with a white outline for dark backgrounds. |
| `logo.svg`, `logo.png`, `logo_outlined.svg`, `logo_outlined.png` | The icon next to the wordmark "iron" and the subtitle "Game engine", plain and outlined. |

The `.svg` files are not hand-drawn vector artwork. Each holds one embedded raster PNG (`<image xlink:href="data:image/png;base64,...">`)
of the glyph. Only the "iron" wordmark and the "Game engine" subtitle in `logo.svg` and `logo_outlined.svg` are vector
`<path>` outlines (and the white outline stroke of `logo_outlined.svg`). The icon-only files hold no vector shapes.
`misc/dist/html/logo.svg` (Web editor), `editor/icons/{IronEngine,IronEngineFile,IronEngineMonochrome,Logo,TitleBarLogo}.svg`,
`platform/android/java/app/src/instrumented/assets/icon.svg` and `misc/dist/windows/icon_console.svg` follow the same raster-in-SVG pattern.

## Master art

`misc/iron/branding/IronEngine.icns` (the packaged macOS icon) and `misc/iron/branding/IronEngine.icon/` (an Apple Icon
Composer document with the layers `Assets/IronLight.png` and `Assets/IronDark.png`) are the master art. Every other Iron
icon, splash, document icon and logo in the repository is rendered from them by `misc/iron/sync_branding.py`
(`python3 misc/iron/sync_branding.py`), which is also what produces the files listed above. The script's
docstring says so, and the regenerated outputs keep the pixel size of the file they replace.

The wordmark text is set by the script in Inter Bold ("iron") and Inter Regular ("Game engine"), read from the Inter font
files (SIL Open Font License 1.1, copy in `thirdparty/fonts/`). Inter appears only in the wordmark of `logo*.svg` and
`logo*.png`; the glyph icon itself does not use it.

## Provenance in the repository history

* The master art and `sync_branding.py` entered the repository in the first commit, `d2c57ce` ("Iron Engine", 2026-12-03),
  committed by David Tatikashvili. The history before that commit is not part of this repository.
* The commit messages and the script name no artist, no drawing tool, no creation date of the glyph and no source file
  outside the repository.
* No Godot or Redot logo file is part of this repository (see `THIRD_PARTY_NOTICES.md`). The script's `DOCUMENT_LOGO`
  constant and `write_document_svgs` replace the logo drawing that the inherited Godot document icons
  (`misc/dist/document_icons/*.svg`) carried with the Iron glyph. The page shapes of those icons are Godot Engine files
  under the Expat licence, as covered by the `Files: *` stanza of `COPYRIGHT.txt`.

## To be confirmed by the maintainer

* Who created the Iron "r" glyph, and when.
* With which tool it was made, and whether any generative model took part in making it or its `IronLight`/`IronDark` layers.
  If part of it was machine generated, copyright in that part may be uncertain; state it here.
* That the glyph is the original work of the persons named in `COPYRIGHT.txt` and may be released under the Expat
  (MIT) licence of this repository. `COPYRIGHT.txt` currently applies that licence to `misc/logo/*` on that basis.
* Whether the name and logo are meant to be a trademark of the project, and under which terms third parties may use them
  (the MIT licence grants the files, not a trademark licence).
* Whether a true vector master of the glyph exists, to replace the embedded PNGs.
