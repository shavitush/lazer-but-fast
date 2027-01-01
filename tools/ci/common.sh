#!/usr/bin/env bash
set -euo pipefail

REPO_DIR="$(cd -P "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

canonical_dir() {
    mkdir -p "$1"
    (cd -P "$1" && pwd)
}

sha256_hash() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$@" | awk '{print $1}'
    else
        shasum -a 256 "$@" | awk '{print $1}'
    fi
}

parse_base_sha() {
    local repo_slug="$1"
    local sha
    sha="$(grep -oE "https://github\\.com/${repo_slug}/tree/[0-9a-f]{40}" "$REPO_DIR/README.md" | head -n 1 | awk -F/ '{print $NF}')"
    if [ -z "$sha" ]; then
        echo "ERROR: failed to parse 40-char base commit for $repo_slug from $REPO_DIR/README.md" >&2
        exit 1
    fi
    printf '%s\n' "$sha"
}

prepare_repo() {
    local slug="$1" name="${1##*/}" patch_dir="$REPO_DIR/patches/$2"
    local dest_dir="$3/$name" sha
    sha="$(parse_base_sha "$slug")"

    rm -rf "$dest_dir"
    git init -q "$dest_dir"
    git -C "$dest_dir" remote add origin "https://github.com/$slug.git"
    echo "-> Fetching $name $sha from upstream..."
    git -C "$dest_dir" fetch --depth=1 origin "$sha"
    git -C "$dest_dir" checkout -q FETCH_HEAD

    shopt -s nullglob
    local patches=("$patch_dir"/*.patch)
    shopt -u nullglob
    if [ "${#patches[@]}" -eq 0 ]; then
        echo "ERROR: no patches found in $patch_dir" >&2
        exit 1
    fi

    echo "-> Applying ${#patches[@]} patches to $name..."
    git -C "$dest_dir" -c user.name=lazer-but-fast -c user.email=build@localhost am -q "${patches[@]}"
    echo "   $name HEAD: $(git -C "$dest_dir" rev-parse --short HEAD)"
}

build_sdl() {
    local src_dir="$1" build_dir="$WORK_DIR/build-sdl-$2" jobs="$3"
    shift 3
    rm -rf "$build_dir"
    cmake -S "$src_dir/SDL" -B "$build_dir" "$@" \
        -DCMAKE_BUILD_TYPE=Release \
        -DSDL_SHARED=ON -DSDL_STATIC=OFF -DSDL_TEST_LIBRARY=OFF -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF
    cmake --build "$build_dir" --target SDL3-shared -j"$jobs"
}

prepare_all_repos() {
    local src_dir="$1"

    if [ ! -d "$src_dir/osu" ] || [ ! -d "$src_dir/osu-framework" ] || [ ! -d "$src_dir/SDL" ]; then
        prepare_repo ppy/osu-framework osu-framework "$src_dir"
        prepare_repo ppy/osu osu "$src_dir"
        prepare_repo libsdl-org/SDL sdl "$src_dir"

        python3 - "$src_dir/osu/osu.Game/osu.Game.csproj" <<'PY'
import re, sys
p = sys.argv[1]
s, n = re.subn(r'^[ \t]*<PackageReference\s+Include="ppy\.osu\.Framework"[^>]*/>\r?\n', '', open(p).read(), flags=re.M)
assert n == 1, f"expected 1 ppy.osu.Framework PackageReference in {p}, found {n}"
open(p, 'w').write(s.replace(
    '</Project>',
    '  <ItemGroup Label="Project References">\n'
    '    <ProjectReference Include="..\\..\\osu-framework\\osu.Framework\\osu.Framework.csproj" />\n'
    '  </ItemGroup>\n'
    '</Project>',
    1,
))
PY
    fi

    git config --global --add safe.directory "$src_dir/SDL" 2>/dev/null || true
}

native_cache_valid() {
    local dir="$1" sig="$2"
    shift 2
    [ "${FORCE_NATIVE:-0}" -eq 0 ] || return 1
    [ "$(cat "$dir/.sig" 2>/dev/null || true)" = "$sig" ] || return 1
    local f
    for f in "$@"; do
        [ -s "$dir/$f" ] || return 1
    done
}

strip_resources_dll() {
    local input_dll="$1" output_dll="$2"
    local tmp_out="${output_dll}.tmp"
    local build_root="$WORK_DIR/strip-resources-src"
    mkdir -p "$build_root"
    cp -f "$REPO_DIR/tools/strip-resources/strip-resources.csproj" "$REPO_DIR/tools/strip-resources/Program.cs" "$build_root/"
    dotnet run --project "$build_root/strip-resources.csproj" -c Release -- "$input_dll" "$tmp_out"
    mv -f "$tmp_out" "$output_dll"
}

publish_desktop() {
    local rid="$1" src_dir="$2" native_dir="$3" pub_dir="$4"
    local sdl_lib bad_expr=(-iname '*bass*' -o -iname '*avcodec*58*' -o -iname '*avformat*58*' -o -iname '*avutil*56*' -o -iname '*swscale*5*' -o -name '*.pdb')
    case "$rid" in
        linux-*) sdl_lib="libSDL3.so";    bad_expr+=(-o -iname 'SDL3.dll' -o -iname 'osu_audio.dll' -o -iname 'avcodec-*.dll' -o -iname '*.dylib') ;;
        win-*)   sdl_lib="SDL3.dll";      bad_expr+=(-o -name '*.so' -o -name '*.so.*' -o -name '*.dylib') ;;
        osx-*)   sdl_lib="libSDL3.dylib"; bad_expr+=(-o -name '*.so' -o -name '*.so.*' -o -iname 'SDL3.dll' -o -iname 'osu_audio.dll' -o -iname 'avcodec-*.dll') ;;
        *) echo "ERROR: unsupported desktop RID '$rid'" >&2; exit 1 ;;
    esac

    echo "=== [$rid] Publishing osu.Desktop ==="
    rm -rf "$pub_dir"
    dotnet publish "$src_dir/osu/osu.Desktop/osu.Desktop.csproj" \
        -c Release -r "$rid" --self-contained true \
        -p:IncludeSourceRevisionInInformationalVersion=false \
        -p:DebugType=None -p:DebugSymbols=false \
        -p:NativeLibsRid="$rid" \
        -p:FFmpegNativeDir="$native_dir" \
        -p:OsuAudioNativeDir="$native_dir" \
        -o "$pub_dir"

    cp -f "$native_dir/$sdl_lib" "$pub_dir/$sdl_lib"
    [ "$sdl_lib" = "libSDL3.so" ] && chmod 755 "$pub_dir/$sdl_lib"

    echo "=== [$rid] Stripping commercial resources from osu.Game.Resources.dll ==="
    strip_resources_dll "$pub_dir/osu.Game.Resources.dll" "$pub_dir/osu.Game.Resources.dll"

    local bad
    bad="$(find "$pub_dir" \( "${bad_expr[@]}" \) -print -quit)"
    if [ -n "$bad" ]; then
        echo "ERROR: forbidden file in $rid: $bad" >&2
        exit 1
    fi
}

compute_native_sig() {
    local platform="$1" src_dir="$2"
    local nl_dir="$src_dir/osu-framework/osu.Framework.NativeLibs"
    local files=("$REPO_DIR/patches/sdl"/*.patch)

    if [ "$platform" != "android-sdl" ]; then
        files+=(
            "$nl_dir/native/osu_audio/osu_audio.h"
            "$nl_dir/native/osu_audio/osu_audio.c"
            "$nl_dir/scripts/build-common.sh"
            "$nl_dir/scripts/ffmpeg/common.sh"
        )
    fi
    case "$platform" in
        linux|win)
            files+=("$nl_dir/scripts/audio/ensure-osu-audio.sh" "$nl_dir/scripts/ffmpeg/ensure-ffmpeg.sh" "$nl_dir/scripts/ffmpeg/build-$platform.sh")
            ;;
        macos)
            files+=("$nl_dir/scripts/ffmpeg/build-macOS.sh")
            ;;
        android-sdl)
            ;;
        *)
            echo "ERROR: unknown platform '$platform'" >&2
            exit 1
            ;;
    esac

    {
        printf '%s\n%s\n' "$platform" "$(parse_base_sha 'libsdl-org/SDL')"
        sha256_hash "${files[@]}"
    } | sha256_hash
}
