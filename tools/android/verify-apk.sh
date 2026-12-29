#!/bin/bash
set -euo pipefail
export LC_ALL=C

if [ $# -lt 2 ]; then
    echo "Usage: $0 <apk-path> <arm64-v8a|x86_64>" >&2
    exit 1
fi

APK="$1"
ABI="$2"
SDK_ROOT="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Android/Sdk}}"
BUILD_TOOLS="$(ls -1d "$SDK_ROOT/build-tools/"* | sort -V | tail -n 1)"
NDK_ROOT="${ANDROID_NDK_ROOT:-$(ls -1d "$SDK_ROOT/ndk/"* | sort -V | tail -n 1)}"
if [ -z "${HOST_TAG:-}" ]; then
    case "$(uname -s):$(uname -m)" in
        Linux:x86_64) HOST_TAG="linux-x86_64" ;;
        Linux:aarch64|Linux:arm64)
            if [ -d "$NDK_ROOT/toolchains/llvm/prebuilt/linux-arm64" ]; then
                HOST_TAG="linux-arm64"
            else
                HOST_TAG="linux-aarch64"
            fi
            ;;
        Darwin:x86_64) HOST_TAG="darwin-x86_64" ;;
        Darwin:arm64|Darwin:aarch64)
            if [ -d "$NDK_ROOT/toolchains/llvm/prebuilt/darwin-arm64" ]; then
                HOST_TAG="darwin-arm64"
            else
                HOST_TAG="darwin-x86_64"
            fi
            ;;
        *)
            echo "FAIL: unsupported host platform '$(uname -s)/$(uname -m)'; set HOST_TAG explicitly" >&2
            exit 1
            ;;
    esac
fi
LLVM_NM="$NDK_ROOT/toolchains/llvm/prebuilt/$HOST_TAG/bin/llvm-nm"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PARENT_DIR="$(cd "$SCRIPT_DIR/../../.." && pwd)"
FFMPEG_FUNCS_CS="${FFMPEG_FUNCS_CS:-${PARENT_DIR%/}/osu-framework/osu.Framework/Graphics/Video/FFmpegFuncs.cs}"
if [ ! -f "$FFMPEG_FUNCS_CS" ]; then
    echo "FAIL: FFmpegFuncs.cs not found at '$FFMPEG_FUNCS_CS'; set FFMPEG_FUNCS_CS to osu.Framework/Graphics/Video/FFmpegFuncs.cs" >&2
    exit 1
fi

case "$ABI" in
    arm64-v8a)
        EXPECTED_MACHINE="AArch64"
        NDK_TRIPLE="aarch64-linux-android"
        ;;
    x86_64)
        EXPECTED_MACHINE="Advanced Micro Devices X86-64"
        NDK_TRIPLE="x86_64-linux-android"
        ;;
    *) echo "Unsupported ABI: $ABI" >&2; exit 1 ;;
esac
NDK_API24_LIBS="$NDK_ROOT/toolchains/llvm/prebuilt/$HOST_TAG/sysroot/usr/lib/$NDK_TRIPLE/24"

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

echo "=== Verifying APK: $APK ($ABI) ==="

echo "[1/6] Checking native library listing..."
LIB_LIST="$(unzip -Z1 "$APK" 'lib/*' || true)"
if [ -z "$LIB_LIST" ]; then
    echo "FAIL: no lib/ entries found in APK" >&2
    exit 1
fi

for forbidden in 'libbass' 'libmobileffmpeg' 'libavdevice' 'libswresample' 'libcpufeatures' 'libc++_shared' 'libSDL2' '\.so\.[0-9]' '\.dylib$' '\.dll$' '^lib/armeabi-v7a/' '^lib/x86/'; do
    if printf '%s\n' "$LIB_LIST" | grep -Eq "$forbidden"; then
        echo "FAIL: forbidden entry matched '$forbidden':" >&2
        printf '%s\n' "$LIB_LIST" | grep -E "$forbidden" >&2
        exit 1
    fi
done

REQUIRED=(libSDL3.so libosu_audio.so libavcodec.so libavformat.so libavutil.so libswscale.so libshaderc_shared.so)
if [ "$ABI" = "arm64-v8a" ]; then
    REQUIRED+=(libstbi.so)
fi

for req in "${REQUIRED[@]}"; do
    if ! printf '%s\n' "$LIB_LIST" | grep -Fxq "lib/$ABI/$req"; then
        echo "FAIL: missing required native library lib/$ABI/$req" >&2
        exit 1
    fi
done

echo "[2/6] Extracting lib/$ABI/*.so and verifying ELF headers, SONAME, NEEDED, TEXTREL, and 16 KB alignment..."
unzip -q "$APK" "lib/$ABI/*" -d "$TMP_DIR"

for so in "$TMP_DIR/lib/$ABI/"*.so; do
    base="$(basename "$so")"
    machine="$(readelf -h "$so" | awk -F: '/Machine:/ {gsub(/^[ \t]+/, "", $2); print $2}')"
    if [ "$machine" != "$EXPECTED_MACHINE" ]; then
        echo "FAIL: $base machine '$machine' != '$EXPECTED_MACHINE'" >&2
        exit 1
    fi

    if readelf -d "$so" | grep -q "TEXTREL"; then
        echo "FAIL: $base has TEXTREL" >&2
        exit 1
    fi

    soname="$(readelf -d "$so" | sed -n 's/.*(SONAME).*Library soname: \[\(.*\)\]/\1/p')"
    case "$base" in
        libav*.so|libswscale.so|libshaderc_shared.so|libSDL3.so|libosu_audio.so|libstbi.so)
            if [ -n "$soname" ] && [ "$soname" != "$base" ]; then
                echo "FAIL: $base SONAME '$soname' != '$base'" >&2
                exit 1
            fi
            ;;
    esac

    while IFS= read -r needed; do
        [ -z "$needed" ] && continue
        if echo "$needed" | grep -Eq 'libc\.so\.6|libstdc\+\+\.so\.6|libgcc_s\.so'; then
            echo "FAIL: $base depends on desktop glibc/libstdc++ '$needed'" >&2
            exit 1
        fi
        if [ ! -f "$TMP_DIR/lib/$ABI/$needed" ] && [ ! -f "$NDK_API24_LIBS/$needed" ] && [ "$needed" != "libaaudio.so" ]; then
            echo "FAIL: $base has unresolved NEEDED '$needed'" >&2
            exit 1
        fi
    done < <(readelf -d "$so" | sed -n 's/.*(NEEDED).*Shared library: \[\(.*\)\]/\1/p')

    bad_align="$(readelf -lW "$so" | awk '$1 == "LOAD" { align = strtonum($NF); if (align < 16384) print $0 }')"
    if [ -n "$bad_align" ]; then
        echo "FAIL: $base has PT_LOAD segment with alignment < 16 KB:" >&2
        echo "$bad_align" >&2
        exit 1
    fi
done

echo "[3/6] Checking FFmpeg symbol coverage and MediaCodec decoders..."
ALL_SYMS="$TMP_DIR/ffmpeg_syms.txt"
"$LLVM_NM" -D --defined-only \
    "$TMP_DIR/lib/$ABI/libavutil.so" \
    "$TMP_DIR/lib/$ABI/libavcodec.so" \
    "$TMP_DIR/lib/$ABI/libavformat.so" \
    "$TMP_DIR/lib/$ABI/libswscale.so" \
    | awk '{print $NF}' | sed 's/@@.*//' | sort -u > "$ALL_SYMS"

REQUIRED_SYMS="$(sed -n 's/.*nameof(\([a-z0-9_]*\)).*/\1/p' "$FFMPEG_FUNCS_CS" | sort -u)"
for sym in $REQUIRED_SYMS av_jni_set_java_vm; do
    if ! grep -Fxq "$sym" "$ALL_SYMS"; then
        echo "FAIL: missing FFmpeg symbol '$sym'" >&2
        exit 1
    fi
done

if ! grep -Fxq "av_mediacodec_alloc_context" "$ALL_SYMS" || ! grep -aFq "h264_mediacodec" "$TMP_DIR/lib/$ABI/libavcodec.so"; then
    echo "FAIL: MediaCodec decoder support missing in libavcodec.so" >&2
    exit 1
fi

echo "[4/6] Checking 16 KB zipalign..."
"$BUILD_TOOLS/zipalign" -c -P 16 4 "$APK"

echo "[5/6] Checking APK signature..."
"$BUILD_TOOLS/apksigner" verify "$APK"

echo "[6/6] Checking manifest badging and branding..."
BADGING="$("$BUILD_TOOLS/aapt2" dump badging "$APK")"
echo "$BADGING" | grep -q "package: name='it.shav.lazer.fast'" || { echo "FAIL: unexpected package name" >&2; exit 1; }
echo "$BADGING" | grep -q "application-label:'lazer'" || { echo "FAIL: unexpected application label" >&2; exit 1; }
echo "$BADGING" | grep -Eq "(minSdkVersion|sdkVersion):'24'" || { echo "FAIL: minSdkVersion != 24" >&2; exit 1; }
echo "$BADGING" | grep -q "targetSdkVersion:'36'" || { echo "FAIL: targetSdkVersion != 36" >&2; exit 1; }

XML_TREE="$("$BUILD_TOOLS/aapt2" dump xmltree "$APK" --file AndroidManifest.xml)"
echo "$XML_TREE" | grep -q "E: profileable" || { echo "FAIL: missing <profileable> element" >&2; exit 1; }
if echo "$XML_TREE" | grep -q "sh.ppy.osulazer"; then
    echo "FAIL: found forbidden sh.ppy.osulazer reference in merged manifest" >&2
    exit 1
fi

echo "PASS: all static APK, ELF, symbol, alignment, signature, and branding checks succeeded."
