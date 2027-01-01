# lazer-but-fast

This is an unofficial patchset and proof-of-concept build for osu!lazer. It is not affiliated with, endorsed by, or supported by ppy Pty Ltd. Unofficial builds cannot use online connectivity at all (whether for score submission or any online usage).

## Click [here](https://github.com/shavitush/lazer-but-fast/releases/latest) to download for Windows/Linux/macOS/Android

A patchset for osu!lazer (framework and osu) to significantly improve performance in both latency and throughput.  
They replace the old OpenGL/Vulkan/D3D renderers with new SDL_GPU based renderers (D3D12/Vulkan/Metal), cut allocations and garbage collection pauses, lower input latency, increases input polling accuracy/reliability, and eliminate stutters (even in the song select carousel!); you'll even see **massive** improvements on complex maps (think Aspire), and storyboard rendering. osu!mania also sees *incredible* improvements for more intense charts.  
[Many of the patches can be toggled in real-time via the settings menu.](https://i.imgur.com/wCbW01s.png) I highly recommend toggling them on and off to see if you can isolate what exactly improves your osu!lazer experience. Do note that many of the patches *cannot be toggled*, so you should do an ABX test vs. upstream osu!lazer if you don't feel the difference toggling them here.

## Motivation

Players were complaining that osu!lazer runs *poorly* vs. osu!stable. Constant stutters, the cursor "feels heavy", low FPS, increased input lag, and other issues. Was it all in their heads? Probably not. But it also depends on their setup, their settings, their GPU vendor, their operating system, their chosen renderer... etc. The intent here is to fix these issues in osu!lazer so that it's *at least* as performant as osu!stable, and to actually beat it.

## Disclaimers

The patches were AI-assisted, including profiling via a benchmarking harness, debugging, the brainstorming, and the implementations themselves.  
osu! doesn't accept contributions at the moment; so this patchset cannot be merged upstream anyway.  
That however, isn't to discredit the benefit of the patches here. They still do work, target real issues in the game and they're valid.  
If osu! opens to external contributors again, you're more than welcome to pick a patch (or many patches) then reimplement the ideas behind them & submit upstream.

peppy is heavily against downstream forks/patches using the osu! name trademark, especially if there's any AI use, even if there's no profit to be made. So this project is just named "lazer-but-fast" and it also includes a patch to remove the osu! branding from the game entirely. The prebuilt release is copyright-compliant, includes all licenses, and excludes every asset that is problematic. If there's any issue with any of the bundled assets/code being used, let me know instead of sending a DMCA request and I'll remove the problematic assets & replace them with free variants.

## Applying

Based on:

- [`osu-framework`](https://github.com/ppy/osu-framework/tree/5b63f685ccf45aaecb2bbd89d49f702ac2ffe022) at `5b63f685c`
- [`osu`](https://github.com/ppy/osu/tree/fbbb469a0f91864804a1bd2b1f39a03b020a8add) at `fbbb469a0f`
- [`SDL`](https://github.com/libsdl-org/SDL/tree/b733aef37d2f4f48d201a2a98603160dde8b797e) at `b733aef37d`

You might need to resolve conflicts if based on other commits.

Run:

```bash
git -C /path/to/repo am patches/repo/*.patch
```

And build normally (instructions in the osu! repo). You may skip `0013-copyright.patch` if you want to retain the upstream osu! branding and fonts, though prebuilt distributions include it for copyright reasons.

### Building for Android

Android builds require the `.NET` `android` workload, JDK 21, Android SDK platform 36 with build-tools 36, Android NDK (r29+), `cmake`, `ninja`, and `python3`. The first build compiles minimal LGPL FFmpeg 7.1.1 (with MediaCodec hardware decoders), `libosu_audio`, and `google/shaderc` `v2026.5` for the target ABI into `obj/`.

```bash
dotnet build osu.Android/osu.Android.csproj -c Release \
  -p:RuntimeIdentifier=android-arm64 \
  -p:AndroidSdkDirectory=/path/to/Android/Sdk \
  -p:JavaSdkDirectory=/path/to/jdk-21
```

Use `-p:RuntimeIdentifier=android-x64` for `x86_64` emulator builds, and run `tools/android/verify-apk.sh <apk> <arm64-v8a|x86_64>` to verify ELF headers, SONAMEs, 16 KB alignment, signatures, and branding.

## Benchmarks

Interleaved A/B results from `LazerBench` (upstream vs patched. MultiThreaded, Unlimited frame limiter, Argon skin, 2s warmup, 8s measurement). See [benchmarks/README.md](benchmarks/README.md) for more info and repro instructions.

### Linux (i9-13900K, Radeon RX 9070 XT, 1280x720, GL/OpenGL vs SdlGpu/Vulkan)

| Scene | Update | Draw | Draw p99 (ms) | Alloc (MB) |
| --- | --- | --- | --- | --- |
| `osu` | 4,377 -> 11,384 (+160%) | 2,729 -> 11,129 (+308%) | 0.65 -> 0.15 (-78%) | 28.1 -> 15.2 (-46%) |
| `taiko` | 2,455 -> 7,154 (+191%) | 2,355 -> 7,150 (+204%) | 0.73 -> 0.17 (-77%) | 29.2 -> 6.4 (-78%) |
| `catch` | 3,782 -> 7,966 (+111%) | 3,404 -> 7,962 (+134%) | 0.69 -> 0.16 (-77%) | 316.6 -> 10.2 (-97%) |
| `mania` | 2,349 -> 7,613 (+224%) | 2,119 -> 7,604 (+259%) | 0.74 -> 0.16 (-79%) | 23.6 -> 6.8 (-71%) |
| `ui-stress` | 2,727 -> 3,665 (+34%) | 1,369 -> 3,379 (+147%) | 1.06 -> 0.41 (-62%) | 0.0 -> 0.0 |
| `storyboard` | 371 -> 395,634 | 367 -> 5,861 (+1,497%) | 3.65 -> 0.23 (-94%) | 11.6 -> 0.0 (-100%) |
| `carousel` | 2,504 -> 16,527 (+560%) | 1,439 -> 12,279 (+754%) | 7.16 -> 0.15 (-98%) | 3,429.3 -> 14.2 (-99.6%) |

### macOS (Apple M4 Pro, macOS 26.6.2, 2560x1440 Retina, Veldrid/Metal vs SdlGpu/Metal)

Note: on Metal, Veldrid blocks at 120 Hz (ProMotion) even with vsync off, which severely limits draw FPS there. We use mailbox presentation for Metal which fixes that.

| Scene | Update | Draw | Draw p99 (ms) | Alloc (MB) |
| --- | --- | --- | --- | --- |
| `osu` | 5,354 -> 9,702 (+81%) | 122 -> 5,521 (+4,432%) | 12.01 -> 2.32 (-81%) | 26.1 -> 13.3 (-49%) |
| `taiko` | 3,022 -> 6,242 (+107%) | 127 -> 5,133 (+3,950%) | 11.25 -> 1.10 (-90%) | 21.2 -> 6.1 (-71%) |
| `catch` | 4,404 -> 6,991 (+59%) | 116 -> 5,841 (+4,956%) | 11.70 -> 1.05 (-91%) | 370.7 -> 9.3 (-98%) |
| `mania` | 2,927 -> 6,727 (+130%) | 122 -> 5,041 (+4,039%) | 11.35 -> 2.35 (-79%) | 24.0 -> 6.4 (-73%) |
| `ui-stress` | 3,896 -> 5,089 (+31%) | 113 -> 578 (+413%) | 12.13 -> 3.78 (-69%) | 0.1 -> 0.0 (-97%) |
| `storyboard` | 552 -> 384,860 | 127 -> 460 (+262%) | 11.25 -> 6.16 (-45%) | 11.7 -> 0.0 (-100%) |
| `carousel` | 3,568 -> 16,867 (+373%) | 118 -> 5,195 (+4,307%) | 18.00 -> 2.32 (-87%) | 855.0 -> 14.5 (-98.3%) |

Renderers:

- Windows: Direct3D 12 (now default) and Vulkan
- Linux: Vulkan
- macOS: Metal (now default) and Vulkan (MoltenVK)
- Android: Vulkan

## Patches

Every measured number came from my setup, during my profiling while running the benches mentioned before.

### osu-framework

- [0001](patches/osu-framework/0001-remove-legacy-renderers.patch) Remove the 103 legacy Veldrid, OpenGL, Deferred rendering, legacy shader compilation, and mipmap shader files replaced by `SdlGpuRenderer`.
- [0002](patches/osu-framework/0002-sdl-gpu-renderer.patch) Add `SdlGpuRenderer` across Windows (Direct3D 12 and Vulkan), Linux (Vulkan), macOS (Metal and Vulkan via MoltenVK), and Android (Vulkan), with `shaderc` SPIR-V and `SDL_shadercross` DXIL/MSL compilation, once-per-frame `g_GlobalUniforms` binding, devirtualized `Renderer` and `IVertexBatch` paths, bulk `DrawTexturedQuads` and `DrawTexturedAtlasQuads` submission, overlapping frame recording and replay, tile-GPU shader and pass optimizations, `MacOSMetalMailboxPresenter` and the macOS exclusive fullscreen minimize fix, opt-in `SDL_PROP_GPU_DEVICE_CREATE_LOW_LATENCY_BOOLEAN` VSync pacing, and `GameHost` screenshot and suspend handoff guards.
- [0003](patches/osu-framework/0003-sdl3-audio-and-ffmpeg.patch) Replace BASS (`ManagedBass`, `BassMix`, `BassFx`, `BassWasapi`) and `AsyncBufferStream` with an SDL3 stereo float audio engine, a native C real-time mixer (`libosu_audio`) with WSOLA time stretching, 8-point sinc resampling, 64-frame de-click ramps, biquad and modulation effects, 60 Hz FFT512 analysis, and monotonic track ring IDs, an FFmpeg 7.1.1 decoder matching BASS alignment with non-Xing MP3 priming delay trimming and backend output latency compensation, seqlock `AudioTrack` time publishing, deferred `AudioSampleChannel` adjustments, atomic adjustment replacement, `AudioComponent.AcceptingActions`, paused background mixer blocking, Android AAudio 2-burst latency tuning, and on-demand MSBuild scripts for FFmpeg 7.1.1 and `libosu_audio`.
- [0004](patches/osu-framework/0004-android-platform-and-native-builds.patch) Remove the 38 legacy Android FFmpeg 4.x and BASS `.so` binaries and obsolete Android FFmpeg CI job, raise Android `minSdk` to API 24, build minimal LGPL FFmpeg 7.1.1 (with MediaCodec and 16 KB alignment) and `google/shaderc` `v2026.5` on demand via NDK, wire `arm64-v8a` and `x86_64` packaging (including `libosu_audio.so`), delete `AndroidTextureLoaderStore` and `IAndroidGraphicsSurface`, unify `AndroidVideoDecoder` on shared `FFmpegFuncs`, enable CoreCLR `SustainedLowLatency` GC and `MultiThreaded` mode with Choreographer-gated swapchain pacing, resume audio in `OnStart`, and release and reclaim the Vulkan surface across suspend and resume.
- [0005](patches/osu-framework/0005-drawtree-containers-and-transforms.patch) Pack `Drawable` layout flags into a bitmask, decouple `DrawSize` from pure `DrawInfo` invalidation, cache per-type virtual override flags, split non-`DrawSize` child invalidation loops, re-enable `CompositeDrawable` draw-node flattening, propagate `SubTreeMaskingDirty` across hidden composites, remove LINQ and per-frame allocations across `FlowContainer`, `BufferedContainer`, `GridContainer`, `OverlayContainer`, `CursorEffectContainer`, `TooltipContainer`, and prioritised `KeyBindingContainer`, use struct enumerators and O(N) compaction in `Transformable` and `TargetGroupingTransformTracker`, shrink `PathDrawNode` initial quad batches from 9,000 to 512, and reuse thread-local scratch buffers in `PathApproximator`.
- [0006](patches/osu-framework/0006-textures-and-atlas-uploads.patch) Upload STBI-decoded textures directly from native memory with finalization safety instead of copying into `Image<Rgba32>`, use the direct STBI decoder on Apple Silicon macOS while validating `vImage` error returns in `AppleTextureLoaderStore`, add configurable `maxAtlasSize` and `maxAtlasTextureSize` to `TextureStore`, raise default `FontStore` atlas pages to 2048 px, expose `Texture.HasSameNativeTexture`, and coalesce atlas padding uploads in `BackingAtlasTexture`.
- [0007](patches/osu-framework/0007-fastcircle-and-spritetext-batching.patch) Add `CornerRadius` and hollow ring rendering to `FastCircle` and `sh_FastCircle.fs` with an unmasked shader fast path, submit `SpriteTextDrawNode` glyphs via `IRenderer.DrawTexturedAtlasQuads`, and cut formatting allocations in `LocalisableFormattableString`.
- [0008](patches/osu-framework/0008-bindables-compact-storage.patch) Store single `Bindable` listeners inline before allocating listener lists, cache `WeakReference` instances atomically with `Interlocked.CompareExchange`, and remove boxing and LINQ allocations across `Bindable`, `BindableNumber`, `RangeConstrainedBindable`, `BindableList`, and `BindableDictionary`.
- [0009](patches/osu-framework/0009-input-and-sdl3-window-events.patch) Capture and propagate monotonic hardware input event timestamps across SDL3, SDL2, `WindowsMouseHandler`, and all `InputHandler` queues with chronological draining when `UseTimestampedInput` is enabled, add toggles to prioritize pointer handlers, coalesce consecutive mouse moves, skip external OS cursor warps in relative mode, and use zero-allocation `ButtonStates.EnumerateDifference`, reuse positional input queues and skip idle hover diffs, speed up `OpenTabletDriverHandler`, `InputManager`, `PassThroughInputManager`, and `KeyBindingContainer` focus dispatch, use a fixed off-thread event ring with a FIFO overflow queue in `SDL3Window`, and request unbuffered touch dispatch in `AndroidGameSurface`.
- [0010](patches/osu-framework/0010-threading-io-and-diagnostics.patch) Cap `TripleBuffer` spin-wait at 2 ms with Dekker-ordered `Monitor.Wait` backoff and tighter read synchronization, add toggles to skip synchronous `FlushFileBuffers` and `fsync` on `FlushingStream` disposal (keeping `Logger` flushes forced) and to sleep after swap in `SingleThread` mode, replace dictionary lookups with flat arrays and bitmasks in `FrameStatistics`, skip allocations in `PerformanceMonitor` and `PerformanceOverlay` while hidden, and set `QOS_CLASS_USER_INTERACTIVE` on macOS and disable EcoQoS on Windows in `GameThread`.

### SDL

- [0001](patches/sdl/0001-d3d12-descriptors-root-sig-uniforms-and-barriers.patch) Reserve full graphics and compute descriptor counts before writing D3D12 GPU bindings (`libsdl-org/SDL#16369`), unlock `submitLock` on command list close errors, wait on fences before acquiring `submitLock`, split sampler and SRV bindings, cache root signatures, use persistent mapped uniform buffers, and batch resource barriers in `SDL_gpu_d3d12.c`.
- [0002](patches/sdl/0002-vulkan-descriptor-tracking-and-pipeline-cache.patch) Cache single-sampler Vulkan descriptor sets, track command-buffer resource references with `VulkanPointerSet` hash tables, attach a device `VkPipelineCache`, and skip swapchain acquisition while `SDL_WINDOW_OCCLUDED` is set in `SDL_gpu_vulkan.c`.
- [0003](patches/sdl/0003-metal-state-shadowing-arc-and-drawable-size.patch) Shadow Metal render encoder state, cut ARC and autorelease pool churn during command encoding, and derive swapchain dimensions from the acquired drawable in `SDL_gpu_metal.m`.
- [0004](patches/sdl/0004-gpu-low-latency-vsync-swapchain-pacing.patch) Add opt-in `SDL_PROP_GPU_DEVICE_CREATE_LOW_LATENCY_BOOLEAN` VSync-on swapchain pacing using `IDXGISwapChain3_GetFrameLatencyWaitableObject` on D3D12 and `VK_KHR_present_wait` on Vulkan.
- [0005](patches/sdl/0005-audio-native-low-latency-backends.patch) Lower native audio output latency and buffer scheduling overhead across CoreAudio, AAudio, WASAPI (`IAudioClient3` shared period), and PipeWire.
- [0006](patches/sdl/0006-events-video-timestamps-and-platform-latency.patch) Fix hardware input event timestamps, cut video, windowing, and lifecycle latency across `SDL_events.c`, Wayland, X11, Windows, Cocoa, and Android, and guard Wayland key-release repeat synthesis in `SDL_waylandevents.c` against 32-bit unsigned timestamp underflow and stale compositor press timestamps.

### osu

- [0001](patches/osu/0001-sdl3-audio-and-ffmpeg.patch) Migrate `osu.Game` audio filters, beatmap verifier checks, settings, and tests from `ManagedBass` to SDL3 audio and FFmpeg, remove obsolete BASS settings and hardcoded Windows BASS platform offsets in `FramedBeatmapClock`, package cross-RID FFmpeg 7.1.1 and `osu_audio` native libraries on `osu.Desktop` publish, and replace track adjustments atomically in `MusicController.ResetTrackAdjustments`.
- [0002](patches/osu/0002-perf-settings-gc-and-timestamped-input.patch) Add the Performance settings section and config bindings, advance the gameplay clock before handling live input, run a non-blocking Gen0 GC before play and exit `LowLatency` while paused to remove a 74 ms map-start freeze, and judge live inputs using hardware event timestamps anchored to beatmap time on the integer millisecond grid.
- [0003](patches/osu/0003-sdl-gpu-renderer-and-skin-atlas.patch) Enable Vulkan unconditionally in renderer settings, remove obsolete Windows OpenGL NVAPI hooks, switch game vertices off legacy OpenGL ES30 attributes, configure `Skin.Textures` with 2048 px atlas pages, and pass wrap modes in `LegacySkinExtensions.GetTextures` frame 0 probes.
- [0004](patches/osu/0004-song-select-carousel-and-startup-caches.patch) Cancel expired carousel loads, slice panel backgrounds to the visible centre band, recycle and pool carousel panels immediately to lift 8 s right-mouse scroll from 323 to 1001 FPS and cut allocations from 1,122 MB to 24 MB, defer closed-menu Realm reads, cache rulesets, timed difficulty attributes, and O(1) `SkinProvidingContainer` handlers, seek preview tracks off the update thread, avoid full-library Realm scans in `MusicController` and `WorkingBeatmapCache`, load `RealmDetachedBeatmapStore` ahead of overlays, replace 10 ms polling in `OsuGame.loadComponentSingleFile` with `TaskCompletionSource`, and configure linear numeric font filtering in `OsuGameBase`.
- [0005](patches/osu/0005-hud-hit-error-meters-and-particles.patch) Batch judgement lines in `BarHitErrorMeter` and `LegacyBarHitErrorMeter`, insert `ColourHitErrorMeter` shapes without LINQ, skip hidden `HUDOverlay` draw-node collection when alpha is 0, cache `ArgonHealthDisplayBackground` in a `BufferedContainer` with tight `ArgonHealthDisplayBar` scissoring, and remove steady-state allocations across HUD counters, `SongProgressInfo`, `ClicksPerSecondController`, `SegmentedGraph`, particles, and `FailAnimationContainer`.
- [0006](patches/osu/0006-compiled-storyboard-rendering.patch) Compile contiguous storyboard sprites and animations into immutable flat timelines with invisible-tail retirement, pack sprites into shared `TextureAtlas` pages in `DrawableStoryboard`, evaluate active batches on persistent zero-allocation workers, and submit coalesced runs via `IRenderer.DrawTexturedAtlasQuads`. On beatmap 1006822, this cuts load time from 3,229 ms to 889 ms and lifts peak-section average FPS from 95.8 to 6,747.5 Update and 1,501.7 Draw.
- [0007](patches/osu/0007-osu-ruleset-optimizations.patch) Stream culled `CursorTrail` quads from a ring buffer, skip tiny blank legacy trails and pooled slider `RecyclePath`, centralize one-shot hit samples in `PlayfieldHitSamplePlayer` with `ApplyInitialAdjustments`, cull off-screen slider ticks and judgements, render `ArgonMainCirclePiece` with hollow `FastCircle`, cut `SnakingSliderBody` churn, and remove LINQ scans in `LegacyHitPolicy` and `StartTimeOrderedHitPolicy`. On beatmap 1257904, this lifts minimum Update FPS from 162.9 to 3,595.4.
- [0008](patches/osu/0008-mania-ruleset-optimizations.patch) Flatten `DrawableHoldNote` layout with lazy sliding samples, share `Column` hold lights, replace LINQ in `OrderedHitPolicy` and cache positions in `SequentialScrollAlgorithm`, replace masked containers across Argon note, hold-note, and key-area pieces with `FastCircle`, and remove spurious `subtractionCache` invalidations in `DefaultBodyPiece`.
- [0009](patches/osu/0009-taiko-ruleset-optimizations.patch) Reuse pooled piece instances across Taiko hit, drumroll, and swell drawables with clean skin invalidation, and replace masked Argon ring and circle containers with hollow `FastCircle`.
- [0010](patches/osu/0010-catch-ruleset-optimizations.patch) Add `ArgonBlobTextureCache` to pre-bake Argon fruit, droplet, and explosion sprites instead of running per-drawable SDF blob shaders, and cut allocations in `ArgonCatcher`, `CatcherTrailDisplay`, and `JuiceStream`.
- [0011](patches/osu/0011-beatmap-decoder-replays-and-scoring.patch) Replace string-splitting allocations in `LegacyBeatmapDecoder`, `Parsing`, and `ConvertHitObjectParser` with span-based parsing, cache `SliderPath` calculations, trim `HitObject` start-time subscriptions, add allocation-free action sequence checks across `ReplayInputHandler` and ruleset replay handlers, and remove LINQ allocations in `ScoreProcessor` and `ScoreInfoExtensions`.
- [0012](patches/osu/0012-android-build-manifest-and-props.patch) Reference the local patched `osu.Framework.Android` project in `osu.Android.props`, strip `linux-*` NuGet glibc fallbacks, declare required Vulkan 1.0 support, `android:appCategory="game"`, `<profileable android:shell="true" />`, and `${applicationId}.fileprovider` in `AndroidManifest.xml`, and support optional `AndroidEnvironmentFile` overrides.
- [0013](patches/osu/0013-copyright.patch) Replace commercial Torus and Venera fonts with SIL OFL 1.1 Outfit, Plus Jakarta Sans, and Orbitron atlases, replace osu! logos, desktop icons, and Android launcher drawables with generic `lazer` artwork, rename the desktop binary to `lazer` and Android package ID to `it.shav.lazer.fast`, update visible UI branding, and remove ppy's Discord Rich Presence client ID. Skip this patch to keep upstream osu! branding and fonts.
- [0014](patches/osu/0014-disable-online-services.patch) Replace `APIAccess` with `OfflineAPIAccess`, clear `ppy.sh` URLs and OAuth client credentials from endpoint configurations, block `TrustedDomainOnlineStore` HTTP fetches, and disable `LocalCachedBeatmapMetadataSource` downloads, `OnlineMenuBanner` polling, GitHub update checks, and Sentry initialization.

## Licence and trademark

The patches in this repository are licensed under the MIT licence ([LICENSE](LICENSE)).

Prebuilt releases are distributed for non-commercial use only and include code and resources from upstream projects (full licence texts and copyright notices in [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt)):

- [`ppy/osu`](https://github.com/ppy/osu) under the MIT licence (Copyright ppy Pty Ltd)
- [`ppy/osu-framework`](https://github.com/ppy/osu-framework) under the MIT licence (Copyright ppy Pty Ltd)
- [`ppy/osu-resources`](https://github.com/ppy/osu-resources) under [CC-BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) (Copyright ppy Pty Ltd), with commercial Torus and Venera fonts and osu! logo textures stripped from the packaged assembly
- Bundled fonts (Inter, Noto, Outfit, Plus Jakarta Sans, and Orbitron) under [SIL OFL 1.1](https://scripts.sil.org/OFL)
- [FFmpeg](https://ffmpeg.org/) (`avcodec-61`, `avformat-61`, `avutil-59`, `swscale-8`, FFmpeg 7.1.1) and [vkd3d](https://gitlab.winehq.org/wine/vkd3d) (macOS) under LGPL 2.1+
- [`libsdl-org/SDL`](https://github.com/libsdl-org/SDL) and [`libsdl-org/SDL_shadercross`](https://github.com/libsdl-org/SDL_shadercross) under the zlib licence, with [`KhronosGroup/SPIRV-Cross`](https://github.com/KhronosGroup/SPIRV-Cross) (Apache 2.0 / MIT) and [`microsoft/DirectXShaderCompiler`](https://github.com/microsoft/DirectXShaderCompiler) (University of Illinois / NCSA Open Source License) on Windows and macOS
- [`google/shaderc`](https://github.com/google/shaderc) under the Apache License 2.0 (bundled via `Silk.NET.Shaderc.Native` on desktop and built from `v2026.5` source on Android)
- [`KhronosGroup/MoltenVK`](https://github.com/KhronosGroup/MoltenVK) under the Apache License 2.0 on macOS (bundled via `Ryujinx.MoltenVK`)

"osu!" and "ppy" are trademarks of ppy Pty Ltd and are not covered by the MIT licence.
