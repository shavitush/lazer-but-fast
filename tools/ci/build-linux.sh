#!/usr/bin/env bash
set -euo pipefail

# shellcheck source=tools/ci/common.sh
source "$(cd -P "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

APPIMAGE_RUNTIME_URL="https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64"
APPIMAGE_RUNTIME_SHA256="2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d"

WORK_DIR="$(canonical_dir "${WORK_DIR:-$PWD/ci-work-linux}")"
OUT_DIR="$(canonical_dir "${OUT_DIR:-$REPO_DIR/dist}")"
NATIVE_CACHE_DIR="$(canonical_dir "${NATIVE_CACHE_DIR:-$WORK_DIR/native-cache/linux-x64}")"
APPIMAGE_RUNTIME="$WORK_DIR/appimage-runtime"

SRC_DIR="$WORK_DIR/src"
PUB_DIR="$WORK_DIR/pub/linux-x64"
PKG_DIR="$WORK_DIR/pkg/linux"
NATIVE_LIBS=(libSDL3.so libosu_audio.so libavcodec.so.61 libavformat.so.61 libavutil.so.59 libswscale.so.8)

prepare_all_repos "$SRC_DIR"

NATIVE_SIG="$(compute_native_sig linux "$SRC_DIR")"
if ! native_cache_valid "$NATIVE_CACHE_DIR" "$NATIVE_SIG" "${NATIVE_LIBS[@]}"; then
    echo "=== [linux] Compiling native libraries (SDL3, osu_audio, FFmpeg 7.1.1) ==="
    rm -f "$NATIVE_CACHE_DIR/.sig"
    build_sdl "$SRC_DIR" linux "$(nproc)" -G Ninja \
        -DSDL_PIPEWIRE=ON -DSDL_PIPEWIRE_SHARED=ON \
        -DSDL_PULSEAUDIO=ON -DSDL_PULSEAUDIO_SHARED=ON \
        -DSDL_ALSA=ON -DSDL_ALSA_SHARED=ON \
        -DSDL_WAYLAND=ON -DSDL_WAYLAND_SHARED=ON \
        -DSDL_WAYLAND_LIBDECOR=ON -DSDL_WAYLAND_LIBDECOR_SHARED=ON \
        -DSDL_X11=ON -DSDL_X11_SHARED=ON \
        -DSDL_VULKAN=ON -DSDL_DBUS=ON -DSDL_LIBUDEV=ON -DSDL_HIDAPI=ON -DSDL_HIDAPI_LIBUSB=OFF
    cp -fL "$WORK_DIR/build-sdl-linux/libSDL3.so" "$NATIVE_CACHE_DIR/libSDL3.so"
    strip --strip-unneeded "$NATIVE_CACHE_DIR/libSDL3.so"

    bash "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/scripts/audio/ensure-osu-audio.sh" linux-x64 "$NATIVE_CACHE_DIR"
    strip --strip-unneeded "$NATIVE_CACHE_DIR/libosu_audio.so"

    bash "$SRC_DIR/osu-framework/osu.Framework.NativeLibs/scripts/ffmpeg/ensure-ffmpeg.sh" linux-x64 "$NATIVE_CACHE_DIR"

    needed="$(readelf -d "$NATIVE_CACHE_DIR/libSDL3.so" | sed -n 's/.*(NEEDED).*\[\(.*\)\]/\1/p' | sort | tr '\n' ' ')"
    echo "  libSDL3.so NEEDED: $needed"
    if [ "$needed" != 'libc.so.6 libm.so.6 ' ]; then
        echo "ERROR: unexpected libSDL3.so NEEDED: $needed" >&2
        exit 1
    fi

    for f in "${NATIVE_LIBS[@]}"; do
        max_glibc="$(readelf -V "$NATIVE_CACHE_DIR/$f" | grep -oE 'GLIBC_[0-9.]+' | sort -Vu | tail -n 1)"
        echo "  $f: max=$max_glibc"
        if [ "$(printf '%s\nGLIBC_2.35\n' "$max_glibc" | sort -V | tail -n 1)" != 'GLIBC_2.35' ]; then
            echo "ERROR: $f exceeds GLIBC_2.35 ($max_glibc)" >&2
            exit 1
        fi
    done
    printf '%s\n' "$NATIVE_SIG" > "$NATIVE_CACHE_DIR/.sig"
else
    echo "=== [linux] Reusing cached native libraries from $NATIVE_CACHE_DIR (${NATIVE_SIG:0:12}) ==="
fi

publish_desktop linux-x64 "$SRC_DIR" "$NATIVE_CACHE_DIR" "$PUB_DIR"

echo "=== [linux] Packaging AppImage ==="
if [ ! -s "$APPIMAGE_RUNTIME" ] || [ "$(sha256_hash "$APPIMAGE_RUNTIME")" != "$APPIMAGE_RUNTIME_SHA256" ]; then
    echo "-> Downloading AppImage type2-runtime (20251108)..."
    curl -fsSL -o "${APPIMAGE_RUNTIME}.tmp" "$APPIMAGE_RUNTIME_URL"
    got="$(sha256_hash "${APPIMAGE_RUNTIME}.tmp")"
    if [ "$got" != "$APPIMAGE_RUNTIME_SHA256" ]; then
        echo "ERROR: AppImage runtime SHA-256 mismatch (got $got, expected $APPIMAGE_RUNTIME_SHA256)" >&2
        rm -f "${APPIMAGE_RUNTIME}.tmp"
        exit 1
    fi
    mv -f "${APPIMAGE_RUNTIME}.tmp" "$APPIMAGE_RUNTIME"
fi

APPDIR="$PKG_DIR/AppDir"
SQUASHFS="$PKG_DIR/lazer-but-fast.squashfs"
rm -rf "$APPDIR" "$SQUASHFS"
mkdir -p "$APPDIR/usr/bin"
cp -a "$REPO_DIR/tools/packaging/appimage/." "$APPDIR/"
cp -a "$PUB_DIR/." "$APPDIR/usr/bin/"
chmod +x "$APPDIR/AppRun" "$APPDIR/usr/bin/lazer"
cp "$REPO_DIR/LICENSE" "$REPO_DIR/THIRD_PARTY_LICENSES.txt" "$APPDIR/"

mksquashfs "$APPDIR" "$SQUASHFS" -root-owned -noappend -comp zstd -Xcompression-level 6 -quiet
artifact="$OUT_DIR/lazer-but-fast-x86_64.AppImage"
cat "$APPIMAGE_RUNTIME" "$SQUASHFS" > "$artifact"
chmod +x "$artifact"

ls -lh "$artifact"
