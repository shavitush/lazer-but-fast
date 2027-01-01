#!/usr/bin/env bash
set -euo pipefail

# shellcheck source=tools/ci/common.sh
source "$(cd -P "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

WORK_DIR="$(canonical_dir "${WORK_DIR:-$PWD/ci-work-win}")"
OUT_DIR="$(canonical_dir "${OUT_DIR:-$REPO_DIR/dist}")"
NATIVE_CACHE_DIR="$(canonical_dir "${NATIVE_CACHE_DIR:-$WORK_DIR/native-cache/win-x64}")"

SRC_DIR="$WORK_DIR/src"
PUB_DIR="$WORK_DIR/pub/win-x64"
PKG_DIR="$WORK_DIR/pkg/win"
NATIVE_LIBS=(SDL3.dll osu_audio.dll avcodec-61.dll avformat-61.dll avutil-59.dll swscale-8.dll)

prepare_all_repos "$SRC_DIR"

NATIVE_SIG="$(compute_native_sig win "$SRC_DIR")"
if ! native_cache_valid "$NATIVE_CACHE_DIR" "$NATIVE_SIG" "${NATIVE_LIBS[@]}"; then
    if ! grep -q 'Thread model: win32' < <(x86_64-w64-mingw32-gcc -v 2>&1); then
        echo "ERROR: x86_64-w64-mingw32-gcc must use the win32 thread model (run update-alternatives --set x86_64-w64-mingw32-gcc /usr/bin/x86_64-w64-mingw32-gcc-win32)" >&2
        exit 1
    fi
    echo "=== [win] Cross-compiling native libraries (SDL3, osu_audio, FFmpeg 7.1.1) ==="
    rm -f "$NATIVE_CACHE_DIR/.sig"
    TOOLCHAIN="$WORK_DIR/mingw-x64.cmake"
    cat > "$TOOLCHAIN" <<'CMAKE'
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER x86_64-w64-mingw32-gcc)
set(CMAKE_CXX_COMPILER x86_64-w64-mingw32-g++)
set(CMAKE_RC_COMPILER x86_64-w64-mingw32-windres)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
CMAKE

    build_sdl "$SRC_DIR" win "$(nproc)" -G Ninja \
        -DCMAKE_TOOLCHAIN_FILE="$TOOLCHAIN" \
        -DCMAKE_SHARED_LINKER_FLAGS='-static-libgcc'
    cp -fL "$WORK_DIR/build-sdl-win/SDL3.dll" "$NATIVE_CACHE_DIR/SDL3.dll"
    x86_64-w64-mingw32-strip --strip-unneeded "$NATIVE_CACHE_DIR/SDL3.dll"

    bash "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/scripts/audio/ensure-osu-audio.sh" win-x64 "$NATIVE_CACHE_DIR"
    x86_64-w64-mingw32-strip --strip-unneeded "$NATIVE_CACHE_DIR/osu_audio.dll"

    bash "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/scripts/ffmpeg/ensure-ffmpeg.sh" win-x64 "$NATIVE_CACHE_DIR"

    for dll in "${NATIVE_LIBS[@]}"; do
        if x86_64-w64-mingw32-objdump -p "$NATIVE_CACHE_DIR/$dll" | grep -iE 'DLL Name:.*(libwinpthread|libgcc|libstdc\+\+|zlib)'; then
            echo "ERROR: forbidden MinGW runtime import in $dll" >&2
            exit 1
        fi
    done
    printf '%s\n' "$NATIVE_SIG" > "$NATIVE_CACHE_DIR/.sig"
else
    echo "=== [win] Reusing cached native libraries from $NATIVE_CACHE_DIR (${NATIVE_SIG:0:12}) ==="
fi

publish_desktop win-x64 "$SRC_DIR" "$NATIVE_CACHE_DIR" "$PUB_DIR"

echo "=== [win] Packaging ZIP ==="
STAGE="$PKG_DIR/lazer-but-fast-win-x64"
artifact="$OUT_DIR/lazer-but-fast-win-x64.zip"
rm -rf "$PKG_DIR" "$artifact"
mkdir -p "$STAGE"
cp -a "$PUB_DIR/." "$STAGE/"
cp "$REPO_DIR/LICENSE" "$REPO_DIR/THIRD_PARTY_LICENSES.txt" "$STAGE/"
(cd "$PKG_DIR" && zip -rq -9 "$artifact" lazer-but-fast-win-x64)
unzip -tq "$artifact"

ls -lh "$artifact"
