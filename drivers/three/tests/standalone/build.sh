#!/bin/bash
# Builds and runs the standalone headless three.js runtime harness (no Godot core, no CMake).
#
# Usage: build.sh [--no-run]
# Environment: BUILD_DIR (default: ./build next to this script), CC/CXX (default: clang/clang++).
#
# Runs the harness twice: desktop GL 3.3 core and GLES 3.0 (EGL surfaceless platform, Mesa llvmpipe).

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../../../.." && pwd)"
OUT="${BUILD_DIR:-$HERE/build}"
CC="${CC:-clang}"
CXX="${CXX:-clang++}"
CCACHE=""
if command -v ccache >/dev/null 2>&1; then
	CCACHE="ccache"
fi

mkdir -p "$OUT/gen/drivers/three" "$OUT/obj"

# Generate the embedded JS header with the same builder the engine build uses.
python3 -I - "$ROOT" "$OUT/gen/drivers/three/three_embedded.gen.h" <<'EOF'
import glob
import sys

root, target = sys.argv[1], sys.argv[2]
sys.path.insert(0, root)
sys.path.insert(0, root + "/drivers/three")
import three_builders  # noqa: E402

sources = [root + "/thirdparty/three/three.core.js", root + "/thirdparty/three/three.module.js"]
sources += sorted(glob.glob(root + "/drivers/three/js/*.js"))
three_builders.make_embedded_js([target], sources, None)
EOF

CFLAGS="-O2 -g -D_GNU_SOURCE -w"
CXXFLAGS="-std=c++17 -O1 -g -Wall -Wextra -Wno-unused-parameter -DTHREE_STANDALONE"
LDFLAGS=""
if [ -n "${SANITIZE:-}" ]; then
	# SANITIZE=1 build.sh: AddressSanitizer + UBSan (use a separate BUILD_DIR to keep the normal build).
	CFLAGS="$CFLAGS -fsanitize=address"
	CXXFLAGS="$CXXFLAGS -fsanitize=address,undefined"
	LDFLAGS="-fsanitize=address,undefined"
fi
INCLUDES=(-I"$OUT/gen" -I"$ROOT" -I"$ROOT/thirdparty/quickjs" -I"$ROOT/drivers/three/runtime" -idirafter "$ROOT/thirdparty/glad")

objs=()
compile_c() {
	local src="$1" obj="$OUT/obj/$(basename "$1" .c).o"
	shift
	if [ ! -f "$obj" ] || [ "$src" -nt "$obj" ]; then
		echo "CC  $(basename "$src")"
		$CCACHE "$CC" $CFLAGS "$@" -c "$src" -o "$obj"
	fi
	objs+=("$obj")
}
compile_cxx() {
	local src="$1" obj="$OUT/obj/$(basename "$1" .cpp).o"
	echo "CXX $(basename "$src")"
	$CCACHE "$CXX" $CXXFLAGS "${INCLUDES[@]}" -c "$src" -o "$obj"
	objs+=("$obj")
}

for f in quickjs libregexp libunicode dtoa; do
	compile_c "$ROOT/thirdparty/quickjs/$f.c"
done
compile_c "$ROOT/thirdparty/glad/gl.c" -DGLAD_GLES2 -I"$ROOT/thirdparty/glad"
compile_c "$ROOT/thirdparty/glad/egl.c" -DGLAD_GLES2 -I"$ROOT/thirdparty/glad"

compile_cxx "$ROOT/drivers/three/runtime/webgl2_binding.cpp"
compile_cxx "$ROOT/drivers/three/runtime/three_host.cpp"
compile_cxx "$HERE/main.cpp"

echo "LINK three_standalone"
"$CXX" $LDFLAGS "${objs[@]}" -o "$OUT/three_standalone" -lEGL -lm -lpthread -ldl

if [ "${1:-}" = "--no-run" ]; then
	exit 0
fi

cd "$OUT"
export EGL_PLATFORM=surfaceless
status=0
echo "=== desktop GL 3.3 core ==="
./three_standalone --out out_gl33.ppm --test "$HERE/binding_test.js" || status=1
./three_standalone --test "$HERE/bridge_test.js" || status=1
echo "=== GLES 3.0 ==="
./three_standalone --gles --out out_gles3.ppm --test "$HERE/binding_test.js" || status=1
./three_standalone --gles --test "$HERE/bridge_test.js" || status=1
cp -f out_gl33.ppm out.ppm 2>/dev/null || true
exit $status
