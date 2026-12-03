#!/usr/bin/env python3
"""Check the license banner at the top of source files.

Inherited banners (GODOT ENGINE, REDOT ENGINE) and Iron Engine banners are never rewritten: only their file name line
is updated when a file was renamed. Files ported from s&box keep the leading comment that names their s&box sources
and Facepunch's copyright notice, and are left as they are. A file without a license banner (or with a bare file name
box) is reported, or given the Iron Engine banner with --iron. Never use --iron for files ported from Godot, Redot or
s&box: restore their original banner or notice instead.
"""

import os
import sys

BORDER = "/**************************************************************************/"

iron_header = """\
/**************************************************************************/
/*  $filename                                                             */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/
"""

LICENSED_BANNERS = ("GODOT ENGINE", "REDOT ENGINE", "IRON ENGINE")

# Copyright notices of upstream projects whose files are ported with a leading line comment instead of a banner.
INHERITED_NOTICES = ("Copyright (c) 2025 Facepunch Studios Ltd",)


def filename_line(name):
    """The second banner line, aligned like the upstream Godot script does."""
    template = "/*  $filename                                                             */"
    placeholder = "$filename"
    if len(name) < len(placeholder):
        return template.replace(placeholder, name + " " * (len(placeholder) - len(name)))
    return template.replace(placeholder + " " * (len(name) - len(placeholder)), name)


def process(path, iron):
    """Return an error message, or None when the file is (or was made) compliant."""
    with open(path, "r", encoding="utf-8") as stream:
        lines = stream.read().splitlines(keepends=True)

    start = 0
    while start < len(lines) and lines[start].strip() == "":
        start += 1
    end = start
    if start < len(lines) and lines[start].startswith("/**********"):
        while end < len(lines) and lines[end].startswith("/*"):
            end += 1
    banner = "".join(lines[start:end])
    name = os.path.basename(path)

    if any(product in banner for product in LICENSED_BANNERS):
        # Keep the inherited or existing license text as it is; only follow renames.
        if (
            end - start > 1
            and lines[start + 1].startswith("/*  ")
            and lines[start + 1].rstrip("\n") != filename_line(name)
        ):
            lines[start + 1] = filename_line(name) + "\n"
            with open(path, "w", encoding="utf-8", newline="\n") as stream:
                stream.write("".join(lines))
        return None

    leading_comment = []
    for line in lines[start:]:
        if not line.startswith("//"):
            break
        leading_comment.append(line)
    if any(notice in "".join(leading_comment) for notice in INHERITED_NOTICES):
        return None

    if not iron:
        return f"{path}: no license banner (use --iron for a file written for Iron Engine)"

    # Replace a bare file name box, if any, and keep everything after it.
    rest = lines[end:]
    while rest and rest[0].strip() == "":
        rest = rest[1:]
    text = iron_header.replace(iron_header.splitlines()[1], filename_line(name)) + "\n" + "".join(rest)
    with open(path, "w", encoding="utf-8", newline="\n") as stream:
        stream.write(text)
    return None


def main(arguments):
    iron = "--iron" in arguments
    files = [argument for argument in arguments if argument != "--iron"]
    if not files:
        print("Invalid usage of copyright_headers.py, it should be called with a path to one or multiple files.")
        return 1
    errors = [error for error in (process(path.strip(), iron) for path in files) if error]
    for error in errors:
        print(error)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
