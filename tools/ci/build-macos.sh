#!/usr/bin/env bash
set -euo pipefail

# shellcheck source=tools/ci/common.sh
source "$(cd -P "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

export MACOSX_DEPLOYMENT_TARGET=11.0
export PATH="${PATH}:/opt/homebrew/bin:/usr/local/bin"

WORK_DIR="$(canonical_dir "${WORK_DIR:-$PWD/ci-work-macos}")"
OUT_DIR="$(canonical_dir "${OUT_DIR:-$REPO_DIR/dist}")"
NATIVE_CACHE_ROOT="$(canonical_dir "${NATIVE_CACHE_ROOT:-$WORK_DIR/native-cache}")"
MACOS_RIDS="${MACOS_RIDS:-osx-arm64,osx-x64}"

SRC_DIR="$WORK_DIR/src"
CORES="$(sysctl -n hw.ncpu)"
FFMPEG_LIBS=(libavcodec.61.dylib libavformat.61.dylib libavutil.59.dylib libswscale.8.dylib)

prepare_all_repos "$SRC_DIR"
NATIVE_SIG="$(compute_native_sig macos "$SRC_DIR")"

CMAKE_GEN=(-G "Unix Makefiles")
command -v ninja >/dev/null 2>&1 && CMAKE_GEN=(-G Ninja)

PY_BIN="/usr/bin/python3"
[ -x "$PY_BIN" ] || PY_BIN="python3"

build_native_arch() {
    local rid="$1" arch="$2"
    local outdir="$NATIVE_CACHE_ROOT/$rid"
    mkdir -p "$outdir"

    if native_cache_valid "$outdir" "$NATIVE_SIG" libSDL3.dylib libosu_audio.dylib "${FFMPEG_LIBS[@]}"; then
        echo "=== [macos/$rid] Reusing cached native libraries from $outdir (${NATIVE_SIG:0:12}) ==="
        return 0
    fi

    echo "=== [macos/$rid] Compiling native libraries ($arch) ==="
    rm -f "$outdir/.sig"
    build_sdl "$SRC_DIR" "$arch" "$CORES" "${CMAKE_GEN[@]}" \
        -DCMAKE_OSX_ARCHITECTURES="$arch" \
        -DCMAKE_OSX_DEPLOYMENT_TARGET="$MACOSX_DEPLOYMENT_TARGET"
    cp -fL "$WORK_DIR/build-sdl-$arch/libSDL3.dylib" "$outdir/libSDL3.dylib"
    strip -x "$outdir/libSDL3.dylib"

    clang -std=c11 -O3 -Wall -Wextra -fvisibility=hidden \
        -arch "$arch" -mmacosx-version-min="$MACOSX_DEPLOYMENT_TARGET" \
        -dynamiclib -install_name @rpath/libosu_audio.dylib \
        -I"$SRC_DIR/osu-framework/osu.Framework.NativeLibs/native/osu_audio" \
        -o "$outdir/libosu_audio.dylib" \
        "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/native/osu_audio/osu_audio.c" -lm
    strip -x "$outdir/libosu_audio.dylib"

    mkdir -p "$WORK_DIR/ffmpeg"
    (cd "$WORK_DIR/ffmpeg" && arch="$arch" bash "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/scripts/ffmpeg/build-macOS.sh")
    for lib in "${FFMPEG_LIBS[@]}"; do
        cp -fL "$WORK_DIR/ffmpeg/macOS-$arch/$lib" "$outdir/$lib"
    done

    for dylib in "$outdir"/*.dylib; do
        codesign --force --sign - "$dylib"
        codesign --verify --strict "$dylib"
        if ! lipo -verify_arch "$arch" "$dylib"; then
            echo "ERROR: $dylib architecture mismatch (expected $arch)" >&2
            exit 1
        fi
        if otool -L "$dylib" | grep -E '/opt/homebrew|/usr/local'; then
            echo "ERROR: forbidden Homebrew/usr/local dependency in $dylib" >&2
            exit 1
        fi
    done

    if [ "$arch" = "arm64" ] || arch -x86_64 true 2>/dev/null; then
        arch -"$arch" "$PY_BIN" - "$outdir" <<'PY'
import ctypes, os, sys
d = sys.argv[1]
sdl = ctypes.CDLL(os.path.join(d, "libSDL3.dylib"))
sdl.SDL_GetVersion.restype = ctypes.c_int
sdl.SDL_GetRevision.restype = ctypes.c_char_p
print(f"  dlopen OK ({os.path.basename(d)}): SDL {sdl.SDL_GetVersion()} {sdl.SDL_GetRevision().decode()}")
for name in ["libosu_audio.dylib", "libavutil.59.dylib", "libswscale.8.dylib", "libavcodec.61.dylib", "libavformat.61.dylib"]:
    ctypes.CDLL(os.path.join(d, name))
PY
    fi
    printf '%s\n' "$NATIVE_SIG" > "$outdir/.sig"
}

package_rid() {
    local rid="$1"
    local pub_dir="$WORK_DIR/pub/$rid"
    local stage_dir="$WORK_DIR/pkg/$rid"

    publish_desktop "$rid" "$SRC_DIR" "$NATIVE_CACHE_ROOT/$rid" "$pub_dir"

    echo "=== [macos/$rid] Packaging .app ZIP ==="
    local artifact="$OUT_DIR/lazer-but-fast-$rid.zip"
    rm -rf "$stage_dir" "$artifact"
    mkdir -p "$stage_dir"
    cp -a "$REPO_DIR/tools/packaging/osx/lazer-but-fast.app" "$stage_dir/"
    local app="$stage_dir/lazer-but-fast.app"
    mkdir -p "$app/Contents/MacOS"
    cp -a "$pub_dir/." "$app/Contents/MacOS/"
    chmod +x "$app/Contents/MacOS/lazer"
    ln -sf libSDL3.dylib "$app/Contents/MacOS/libSDL3.0.dylib"
    cp "$REPO_DIR/LICENSE" "$REPO_DIR/THIRD_PARTY_LICENSES.txt" "$app/Contents/Resources/"
    cp "$REPO_DIR/LICENSE" "$REPO_DIR/THIRD_PARTY_LICENSES.txt" "$stage_dir/"

    (cd "$stage_dir" && zip -ryq -9 "$artifact" lazer-but-fast.app LICENSE THIRD_PARTY_LICENSES.txt)
    unzip -tq "$artifact"

    ls -lh "$artifact"
}

IFS=',' read -r -a RID_ARR <<< "$MACOS_RIDS"
for rid in "${RID_ARR[@]}"; do
    case "$rid" in
        osx-arm64) arch="arm64" ;;
        osx-x64)   arch="x86_64" ;;
        *)
            echo "ERROR: unsupported macOS RID '$rid'" >&2
            exit 1
            ;;
    esac
    build_native_arch "$rid" "$arch"
    package_rid "$rid"
done
