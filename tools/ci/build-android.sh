#!/usr/bin/env bash
set -euo pipefail

# shellcheck source=tools/ci/common.sh
source "$(cd -P "$(dirname "${BASH_SOURCE[0]}")" && pwd)/common.sh"

WORK_DIR="$(canonical_dir "${WORK_DIR:-$PWD/ci-work-android}")"
OUT_DIR="$(canonical_dir "${OUT_DIR:-$REPO_DIR/dist}")"
ANDROID_SDL_CACHE="$(canonical_dir "${ANDROID_SDL_CACHE:-$WORK_DIR/native-cache/android-arm64-sdl}")"

ANDROID_SDK="${ANDROID_HOME:-${ANDROID_SDK_ROOT:?ANDROID_HOME or ANDROID_SDK_ROOT must be set}}"
ANDROID_NDK="${ANDROID_NDK_ROOT:-$(find "$ANDROID_SDK/ndk" -mindepth 1 -maxdepth 1 -type d | sort -V | tail -n 1)}"
JAVA_SDK="${JAVA_HOME:?JAVA_HOME must be set}"

SRC_DIR="$WORK_DIR/src"
prepare_all_repos "$SRC_DIR"

if [ -n "${ANDROID_NATIVE_OBJ_CACHE:-}" ]; then
    ANDROID_NATIVE_OBJ_CACHE="$(canonical_dir "$ANDROID_NATIVE_OBJ_CACHE")"
    [ "${FORCE_NATIVE:-0}" -eq 1 ] && rm -rf "${ANDROID_NATIVE_OBJ_CACHE:?}"/*
    NATIVELIBS_OBJ="$SRC_DIR/osu-framework/osu.Framework.NativeLibs/obj"
    rm -rf "$NATIVELIBS_OBJ"
    ln -s "$ANDROID_NATIVE_OBJ_CACHE" "$NATIVELIBS_OBJ"
fi

SDL_SIG="$(compute_native_sig android-sdl "$SRC_DIR")"
if ! native_cache_valid "$ANDROID_SDL_CACHE" "$SDL_SIG" libSDL3.so; then
    echo "=== [android] Compiling patched arm64-v8a libSDL3.so ==="
    rm -f "$ANDROID_SDL_CACHE/.sig"
    build_sdl "$SRC_DIR" android "$(nproc)" -G Ninja \
        -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK/build/cmake/android.toolchain.cmake" \
        -DANDROID_ABI=arm64-v8a \
        -DANDROID_PLATFORM=android-24 \
        -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-z,max-page-size=16384"
    cp -fL "$WORK_DIR/build-sdl-android/libSDL3.so" "$ANDROID_SDL_CACHE/libSDL3.so"
    "$ANDROID_NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-strip" --strip-unneeded "$ANDROID_SDL_CACHE/libSDL3.so"
    printf '%s\n' "$SDL_SIG" > "$ANDROID_SDL_CACHE/.sig"
else
    echo "=== [android] Reusing cached arm64-v8a libSDL3.so from $ANDROID_SDL_CACHE (${SDL_SIG:0:12}) ==="
fi

echo "=== [android] Restoring NuGet packages and stripping osu.Game.Resources.dll ==="
dotnet restore "$SRC_DIR/osu/osu.Android/osu.Android.csproj" \
    -r android-arm64 \
    -p:AndroidSdkDirectory="$ANDROID_SDK" \
    -p:JavaSdkDirectory="$JAVA_SDK"

RES_VERSION="$(python3 - "$SRC_DIR/osu/osu.Game/osu.Game.csproj" <<'PY'
import re, sys
s = open(sys.argv[1]).read()
m = re.search(r'<PackageReference\s+Include="ppy\.osu\.Game\.Resources"\s+Version="([^"]+)"', s)
assert m, f"ppy.osu.Game.Resources PackageReference not found in {sys.argv[1]}"
print(m.group(1))
PY
)"
ORIG_RES_DLL="$(find "${NUGET_PACKAGES:-$HOME/.nuget/packages}/ppy.osu.game.resources/$RES_VERSION/lib" -maxdepth 2 -name 'osu.Game.Resources.dll' | sort | tail -n 1)"
if [ ! -f "$ORIG_RES_DLL" ]; then
    echo "ERROR: osu.Game.Resources.dll not found for ppy.osu.Game.Resources $RES_VERSION" >&2
    exit 1
fi
STRIPPED_RES_DLL="$WORK_DIR/override-res/osu.Game.Resources.dll"
strip_resources_dll "$ORIG_RES_DLL" "$STRIPPED_RES_DLL"

OVERRIDE_TARGETS="$WORK_DIR/override.targets"
cat > "$OVERRIDE_TARGETS" <<TARGETS
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <PropertyGroup>
    <_LazerOverrideResDll>${STRIPPED_RES_DLL}</_LazerOverrideResDll>
    <_LazerOverrideSdlSo>${ANDROID_SDL_CACHE}/libSDL3.so</_LazerOverrideSdlSo>
  </PropertyGroup>
  <Target Name="_LazerOverrideInputsBeforePublish"
          AfterTargets="ResolveReferences"
          BeforeTargets="ComputeFilesToPublish;PrepareForILLink;ILLink"
          Condition="'\$(MSBuildProjectName)' == 'osu.Android'">
    <ItemGroup>
      <_OrigResCopyLocal Include="@(ReferenceCopyLocalPaths)"
                         Condition="'%(Filename)%(Extension)' == 'osu.Game.Resources.dll' and Exists('\$(_LazerOverrideResDll)')" />
      <ReferenceCopyLocalPaths Remove="@(_OrigResCopyLocal)" />
      <ReferenceCopyLocalPaths Include="@(_OrigResCopyLocal->'\$(_LazerOverrideResDll)')" />

      <_OrigResRuntime Include="@(RuntimeCopyLocalItems)"
                       Condition="'%(Filename)%(Extension)' == 'osu.Game.Resources.dll' and Exists('\$(_LazerOverrideResDll)')" />
      <RuntimeCopyLocalItems Remove="@(_OrigResRuntime)" />
      <RuntimeCopyLocalItems Include="@(_OrigResRuntime->'\$(_LazerOverrideResDll)')" />

      <_OrigSdlNative Include="@(NativeCopyLocalItems)"
                      Condition="'\$(RuntimeIdentifier)' == 'android-arm64' and '%(Filename)%(Extension)' == 'libSDL3.so' and Exists('\$(_LazerOverrideSdlSo)')" />
      <NativeCopyLocalItems Remove="@(_OrigSdlNative)" />
      <NativeCopyLocalItems Include="@(_OrigSdlNative->'\$(_LazerOverrideSdlSo)')" />
    </ItemGroup>
  </Target>
  <Target Name="_LazerOverrideResolvedFilesToPublish"
          AfterTargets="ComputeFilesToPublish"
          BeforeTargets="_ComputeFilesToPublishForRuntimeIdentifiers"
          Condition="'\$(MSBuildProjectName)' == 'osu.Android'">
    <ItemGroup>
      <_OrigResPublish Include="@(ResolvedFileToPublish)"
                       Condition="'%(Filename)%(Extension)' == 'osu.Game.Resources.dll' and '%(FullPath)' != '\$(_LazerOverrideResDll)' and !\$([System.String]::Copy('%(FullPath)').Contains('/linked/')) and Exists('\$(_LazerOverrideResDll)')" />
      <ResolvedFileToPublish Remove="@(_OrigResPublish)" />
      <ResolvedFileToPublish Include="@(_OrigResPublish->'\$(_LazerOverrideResDll)')" />

      <_OrigSdlPublish Include="@(ResolvedFileToPublish)"
                       Condition="'\$(RuntimeIdentifier)' == 'android-arm64' and '%(Filename)%(Extension)' == 'libSDL3.so' and '%(FullPath)' != '\$(_LazerOverrideSdlSo)' and Exists('\$(_LazerOverrideSdlSo)')" />
      <ResolvedFileToPublish Remove="@(_OrigSdlPublish)" />
      <ResolvedFileToPublish Include="@(_OrigSdlPublish->'\$(_LazerOverrideSdlSo)')" />
    </ItemGroup>
  </Target>
</Project>
TARGETS

SIGN_ARGS=()
if [ -n "${ANDROID_KEYSTORE_PATH:-}" ]; then
    SIGN_ARGS+=(
        -p:AndroidKeyStore=true
        "-p:AndroidSigningKeyStore=$ANDROID_KEYSTORE_PATH"
        "-p:AndroidSigningStorePass=${ANDROID_KEYSTORE_PASS:?ANDROID_KEYSTORE_PASS required}"
        "-p:AndroidSigningKeyAlias=${ANDROID_KEY_ALIAS:?ANDROID_KEY_ALIAS required}"
        "-p:AndroidSigningKeyPass=${ANDROID_KEY_PASS:?ANDROID_KEY_PASS required}"
    )
fi

echo "=== [android] Building and signing arm64 APK ==="
dotnet build "$SRC_DIR/osu/osu.Android/osu.Android.csproj" \
    -c Release -f net10.0-android -r android-arm64 \
    -p:NativeLibsRid=android-arm64 \
    -p:AndroidPackageFormat=apk \
    -p:AndroidSdkDirectory="$ANDROID_SDK" \
    -p:JavaSdkDirectory="$JAVA_SDK" \
    -p:CustomAfterMicrosoftCommonTargets="$OVERRIDE_TARGETS" \
    "${SIGN_ARGS[@]}" \
    -t:SignAndroidPackage -v minimal

artifact="$OUT_DIR/lazer-but-fast-android-arm64.apk"
cp -f "$SRC_DIR/osu/osu.Android/bin/Release/net10.0-android/android-arm64/it.shav.lazer.fast-Signed.apk" "$artifact"

echo "=== [android] Verifying APK ==="
ANDROID_HOME="$ANDROID_SDK" ANDROID_NDK_ROOT="$ANDROID_NDK" \
    FFMPEG_FUNCS_CS="$SRC_DIR/osu-framework/osu.Framework/Graphics/Video/FFmpegFuncs.cs" \
    bash "$REPO_DIR/tools/android/verify-apk.sh" "$artifact" arm64-v8a

ls -lh "$artifact"
