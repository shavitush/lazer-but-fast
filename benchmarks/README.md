# lazer-but-fast benchmarks

`LazerBench` is a standalone .NET 10 benchmark runner under the MIT license. It builds against a clean `ppy/osu` or patched `lazer-but-fast` checkout without modifying any source files.

`LazerBench` generates its built-in workloads at runtime from fixed seeds, so there are no copyrighted beatmaps, audio files, skins, or osu! branding in this directory.

## Prerequisites

- The .NET 10 SDK. Check your version with `dotnet --version`.
- A local desktop session on Linux (X11 or Wayland), Windows, or macOS.
- Clean or patched checkouts of `ppy/osu` and `ppy/osu-framework`. See the root [README.md](../README.md) for patch instructions.
- A C compiler, `bash`, and `make` or `cmake` when you pass `FrameworkPath`. MSBuild uses these tools to build `libosu_audio` and FFmpeg in `osu.Framework.NativeLibs` and writes intermediate files to `osu.Framework.NativeLibs/obj/`.

## Building

`LazerBench` rejects `Debug` builds, so build in `Release`. Give each build its own `--artifacts-path` or they'll overwrite each other's output.

### Upstream baseline

Use a clean `ppy/osu` checkout with the default `ppy.osu.Framework` NuGet package.

```bash
dotnet build benchmarks/LazerBench/LazerBench.csproj -c Release \
  --artifacts-path benchmarks/out/upstream \
  -p:OsuPath=/abs/path/to/osu-upstream
```

### Patched `lazer-but-fast`

`osu.Game.csproj` still references the `ppy.osu.Framework` NuGet package after you apply `patches/osu/*.patch`. To use your local `osu-framework` project without editing that file, pass `FrameworkPath` and point `CustomAfterMicrosoftCommonTargets` at `Framework.targets`.

```bash
dotnet build benchmarks/LazerBench/LazerBench.csproj -c Release \
  --artifacts-path benchmarks/out/patched \
  -p:OsuPath=/abs/path/to/osu-patched \
  -p:FrameworkPath=/abs/path/to/osu-framework-patched \
  -p:CustomAfterMicrosoftCommonTargets=/abs/path/to/lazer-but-fast/benchmarks/LazerBench/Framework.targets
```

The build fails if MSBuild resolves more than one `osu.Framework` assembly, or if you set `FrameworkPath` while `osu.Game` still uses `ppy.osu.Framework` from NuGet.

When `$(OsuPath)/osu.Game/Performance/PerformanceExperimentBinding.cs` exists, MSBuild defines `LAZER_BUT_FAST`. `BenchGame` then binds all 12 performance toggles, including the two in `OsuGameDesktop`, and writes their current static values to the JSON report.

## Scenes

The `osu`, `taiko`, `catch`, and `mania` scenes generate deterministic beatmaps and 44.1 kHz 16-bit stereo WAV audio. They use `PlayerLoader` and `TestReplayPlayer` for playback with `ModAutoplay` and `ModNoFail`. Each gameplay scene measures two phases:

- `map-start` begins when the scene pushes `PlayerLoader` and ends after 2.5 s on the gameplay clock. It covers `HighPerformanceSessionManager.PrepareSession()`, `BeginSession()`, initial loading, and early GC.
- `steady` starts after `--warmup` and runs for `--duration` seconds. `LazerBench` checks that the game registers hit judgements during this phase.

The remaining scenes test rendering and scrolling:

- `ui-stress` draws a blurred `BufferedContainer`, 240 masked rounded cards with procedural textures and text, and 800 spinning quads.
- `storyboard` places 20,000 overlapping sprites on the Background and Foreground layers in `DrawableStoryboard`. The sprites share 4 generated 64x64 RGBA PNG textures.
- `carousel` loads 2,500 synthetic beatmap sets and 10,000 beatmaps into `BeatmapCarousel`. It simulates a fast right-drag with `ManualInputManager`, checks that `AbsoluteScrolling == true`, and records the peak number of visible panels in the report.

Pass `--map <path.osz>` to benchmark a local archive instead of a built-in scene. `LazerBench` copies the `.osz` to the temporary run directory so `BeatmapImporter` works on the copy and leaves the original intact.

## Running benchmarks

### Single run

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll run \
  --scene all \
  --skin argon \
  --rounds 3 \
  --warmup 3 \
  --duration 12 \
  --label patched \
  --out benchmarks/results/patched.json
```

### Interleaved A/B

`ab` runs each scene in a fresh child process and flips the order between `A, B` and `B, A` from round to round to reduce bias from thermal drift.

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll ab \
  --a benchmarks/out/upstream/bin/LazerBench/release/LazerBench.dll \
  --b benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll \
  --label-a upstream \
  --label-b patched \
  --scene all \
  --rounds 3 \
  --warmup 3 \
  --duration 12 \
  --out-dir benchmarks/results/ab-upstream-vs-patched
```

`ab` writes `baseline.json` and `candidate.json` to `--out-dir` before comparing them. Both files stay on disk even if the comparison rejects them as mismatched. Pass `--allow-mismatch` to skip the check.

### Compare saved reports

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll compare \
  benchmarks/results/upstream.json \
  benchmarks/results/patched.json
```

`compare` fails if the reports differ in schema version, window size, warmup, duration, or any scene's workload SHA-256 hash. Use `--allow-mismatch` to compare them anyway.

### Ablations

Pass the same binary to `--a` and `--b` with different per-side flags to compare toggles, skins, renderers, or execution modes. For a single run, use `--set` to override toggles.

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll ab \
  --a benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll \
  --b benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll \
  --label-a multi \
  --label-b single \
  --a-execution-mode MultiThreaded \
  --b-execution-mode SingleThread \
  --scene osu,ui-stress \
  --rounds 3

dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll run \
  --scene osu \
  --set PerformanceExperimentMaster=False \
  --label patched-toggles-off \
  --out benchmarks/results/patched-toggles-off.json
```

`LazerBench` applies `PerformanceExperimentMaster` before individual `PerformanceExperiment*` overrides. On its own, `--set PerformanceExperimentMaster=False` disables all 12 toggles. To disable only one and leave the other 11 enabled, use `--set PerformanceExperimentSkipSliderRecyclePath=False`.

### Local `.osz` map

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll run \
  --map /path/to/your-map.osz \
  --difficulty "Insane" \
  --start 30000 \
  --warmup 2 \
  --duration 15 \
  --rounds 3 \
  --out benchmarks/results/my-map.json
```

### Self-test and unit tests

```bash
dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll selftest

dotnet test benchmarks/LazerBench.Tests/LazerBench.Tests.csproj -c Release \
  --artifacts-path benchmarks/out/tests-patched \
  -p:OsuPath=/abs/path/to/osu-patched \
  -p:FrameworkPath=/abs/path/to/osu-framework-patched \
  -p:CustomAfterMicrosoftCommonTargets=/abs/path/to/lazer-but-fast/benchmarks/LazerBench/Framework.targets
```

### Profiling with `dotnet-trace`

`run` starts a child process for each scene, so tracing `run` captures only the idle parent. Trace `__worker` directly instead.

```bash
dotnet-trace collect --output trace.nettrace -- \
  dotnet exec benchmarks/out/patched/bin/LazerBench/release/LazerBench.dll __worker \
  --scene osu --warmup 3 --duration 10 --worker-out /tmp/trace-result.json
```

## Measurement details

A top-level `DrawNode.Draw` probe timestamps each draw before swap and present. `LazerBench` computes `1% low` as `1000 / p99` once it has at least 100 frame intervals, and `0.1% low` as `1000 / p999` at 1,000 intervals or more.

Each `(round, scene)` pair runs in a fresh child process with its own `<temp>/lazer-bench-runs/lazer-bench-<id>` directory. The child process uses an empty `online.db` to skip the 32 MB metadata download from `assets.ppy.sh`, runs offline with `DummyAPIAccess`, and disables the IPC pipe.

`DesktopGameHost` also caches shaders and fonts in `%APPDATA%\lazer-bench-<id>` on Windows and `~/Library/Application Support/lazer-bench-<id>` on macOS. The child process deletes its run directory and that cache directory on exit. It never touches your osu! installation.

`LazerBench` marks a scene `valid: false` if the window loses focus, is minimized, or resizes during a measured phase. Changing frame sync or execution mode also invalidates the scene. For unattended headless debugging, pass `--allow-unfocused` to skip the focus check.

### Caveats

- `patches/osu/0013-copyright.patch` replaces the commercial Torus and Venera fonts with atlases for Outfit, Plus Jakarta Sans, and Orbitron under SIL OFL 1.1. Glyph metrics differ slightly from upstream.
- On Windows, the `ppy.osu.Framework` NuGet package includes prebuilt SDL binaries, but local `osu-framework` builds use SDL3.
- `--vsync` defaults to off, so the draw thread runs uncapped. Compare draw `p99`, `1% low`, GC allocations, and GC pauses alongside mean FPS.

## Results

Both runs used `LazerBench ab --scene all --rounds 3 --warmup 2 --duration 8` with the default Argon skin, `MultiThreaded` execution mode, `Unlimited` frame sync, and a `1280x720` logical window. All 3 interleaved rounds passed with `valid: true`. Each row shows the median for that scene and phase, with the baseline first.

- The baseline used upstream `ppy/osu` `fbbb469a0f91` with the `ppy.osu.Framework` `2026.1222.0.0` NuGet package.
- The candidate used `lazer-but-fast` with patched `osu` `1e2e5317bd1a`, local `osu-framework` `c54a738c8021`, and all 12 performance toggles enabled.

### Linux (Intel Core i9-13900K, AMD Radeon RX 9070 XT, 1280x720)

Linux 7.3.7 (Fedora 45), .NET 11.0.1 window.

| Scene | Phase | Update | Draw | Draw p99 (ms) | Draw 1% low | Alloc (MB) | GC (0/1/2) | GC pause (ms) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| osu | map-start | 4624.5 -> 10220.1 (+121.0%) | 2791.7 -> 6931.2 (+148.3%) | 1.53 -> 0.69 (-54.9%) | 652.7 -> 1447.5 (+121.7%) | 135.6 -> 65.8 (-51.4%) | 285/58/1 -> 77/14/1 | 145.42 -> 63.55 (-56.3%) |
| osu | steady | 4376.6 -> 11384.2 (+160.1%) | 2729.3 -> 11128.6 (+307.7%) | 0.65 -> 0.15 (-77.7%) | 1532.9 -> 6874.0 (+348.4%) | 28.1 -> 15.2 (-45.9%) | 116/32/0 -> 62/11/0 | 64.94 -> 35.33 (-45.6%) |
| taiko | map-start | 4530.5 -> 9793.4 (+116.2%) | 3297.1 -> 8229.9 (+149.6%) | 1.34 -> 0.74 (-44.6%) | 744.2 -> 1342.4 (+80.4%) | 128.3 -> 60.8 (-52.6%) | 309/77/1 -> 64/12/1 | 155.62 -> 54.76 (-64.8%) |
| taiko | steady | 2454.8 -> 7153.6 (+191.4%) | 2355.4 -> 7149.5 (+203.5%) | 0.73 -> 0.17 (-76.6%) | 1375.5 -> 5869.7 (+326.7%) | 29.2 -> 6.4 (-78.0%) | 119/37/0 -> 27/7/0 | 71.66 -> 21.15 (-70.5%) |
| catch | map-start | 6130.2 -> 14730.8 (+140.3%) | 4191.4 -> 11472.2 (+173.7%) | 0.98 -> 0.52 (-46.8%) | 1021.8 -> 1920.5 (+88.0%) | 152.1 -> 58.5 (-61.5%) | 369/64/1 -> 51/12/1 | 163.99 -> 52.78 (-67.8%) |
| catch | steady | 3782.1 -> 7965.8 (+110.6%) | 3403.9 -> 7961.7 (+133.9%) | 0.69 -> 0.16 (-77.3%) | 1453.4 -> 6399.9 (+340.3%) | 316.6 -> 10.2 (-96.8%) | 1281/41/0 -> 41/8/0 | 455.70 -> 27.82 (-93.9%) |
| mania | map-start | 4229.6 -> 8806.7 (+108.2%) | 3165.2 -> 7114.2 (+124.8%) | 1.80 -> 0.75 (-58.6%) | 556.0 -> 1341.5 (+141.3%) | 127.5 -> 56.4 (-55.8%) | 261/80/1 -> 39/12/1 | 150.97 -> 50.81 (-66.3%) |
| mania | steady | 2348.6 -> 7612.6 (+224.1%) | 2118.5 -> 7604.2 (+258.9%) | 0.74 -> 0.16 (-78.7%) | 1357.2 -> 6368.8 (+369.3%) | 23.6 -> 6.8 (-71.3%) | 98/25/0 -> 28/6/0 | 62.97 -> 19.84 (-68.5%) |
| ui-stress | steady | 2726.6 -> 3665.2 (+34.4%) | 1368.6 -> 3379.3 (+146.9%) | 1.06 -> 0.41 (-61.5%) | 943.5 -> 2453.7 (+160.1%) | 0.0 -> 0.0 (+0.0%) | 0/0/0 -> 0/0/0 | 0.00 -> 0.00 (0.0%) |
| storyboard | steady | 370.6 -> 395633.5 (+106669.1%) | 367.0 -> 5860.9 (+1496.8%) | 3.65 -> 0.23 (-93.8%) | 274.2 -> 4410.2 (+1508.1%) | 11.6 -> 0.0 (-99.9%) | 0/0/0 -> 0/0/0 | 0.00 -> 0.00 (0.0%) |
| carousel | steady | 2504.3 -> 16526.7 (+559.9%) | 1438.6 -> 12278.6 (+753.5%) | 7.16 -> 0.15 (-97.9%) | 139.6 -> 6504.7 (+4558.3%) | 3429.3 -> 14.2 (-99.6%) | 214/213/14 -> 2/2/1 | 1322.37 -> 18.43 (-98.6%) |

### macOS (Apple M4 Pro, 14-core CPU, 20-core GPU, 48 GB, 2560x1440 Retina)

Due to Retina scaling, the 1280x720 window is 2560x1440 physical pixels.

| Scene | Phase | Update | Draw | Draw p99 (ms) | Draw 1% low | Alloc (MB) | GC (0/1/2) | GC pause (ms) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| osu | map-start | 6785.6 -> 9789.4 (+44.3%) | 109.5 -> 4445.9 (+3961.1%) | 16.86 -> 2.33 (-86.2%) | 59.3 -> 428.6 (+622.7%) | 150.5 -> 120.6 (-19.9%) | 363/28/1 -> 269/17/1 | 177.31 -> 147.94 (-16.6%) |
| osu | steady | 5353.8 -> 9702.1 (+81.2%) | 121.8 -> 5520.5 (+4432.1%) | 12.01 -> 2.32 (-80.7%) | 83.3 -> 430.8 (+417.3%) | 26.1 -> 13.3 (-48.9%) | 108/18/0 -> 55/11/0 | 64.37 -> 36.07 (-44.0%) |
| taiko | map-start | 5717.3 -> 13122.2 (+129.5%) | 109.4 -> 5099.4 (+4561.8%) | 17.99 -> 2.31 (-87.2%) | 55.6 -> 432.7 (+678.3%) | 131.9 -> 83.7 (-36.5%) | 339/25/1 -> 120/13/1 | 167.89 -> 78.59 (-53.2%) |
| taiko | steady | 3021.6 -> 6241.6 (+106.6%) | 126.8 -> 5133.0 (+3949.6%) | 11.25 -> 1.10 (-90.2%) | 88.9 -> 909.7 (+923.0%) | 21.2 -> 6.1 (-71.2%) | 86/22/0 -> 25/7/0 | 61.04 -> 23.44 (-61.6%) |
| catch | map-start | 7999.9 -> 17008.6 (+112.6%) | 109.5 -> 5565.7 (+4983.9%) | 17.39 -> 2.30 (-86.7%) | 57.5 -> 433.9 (+654.6%) | 182.8 -> 88.7 (-51.5%) | 496/28/1 -> 135/10/1 | 214.21 -> 83.75 (-60.9%) |
| catch | steady | 4404.3 -> 6991.1 (+58.7%) | 115.5 -> 5840.5 (+4955.6%) | 11.70 -> 1.05 (-91.0%) | 85.5 -> 951.7 (+1013.1%) | 370.7 -> 9.3 (-97.5%) | 1512/32/0 -> 39/8/0 | 521.86 -> 31.24 (-94.0%) |
| mania | map-start | 3916.7 -> 12269.4 (+213.3%) | 112.3 -> 5049.4 (+4397.2%) | 17.88 -> 2.32 (-87.0%) | 55.9 -> 430.4 (+669.6%) | 106.1 -> 87.9 (-17.1%) | 194/35/1 -> 135/12/1 | 125.27 -> 85.65 (-31.6%) |
| mania | steady | 2927.0 -> 6727.3 (+129.8%) | 121.8 -> 5041.4 (+4039.4%) | 11.35 -> 2.35 (-79.3%) | 88.1 -> 426.0 (+383.5%) | 24.0 -> 6.4 (-73.3%) | 97/17/0 -> 26/5/0 | 67.36 -> 21.91 (-67.5%) |
| ui-stress | steady | 3895.5 -> 5089.4 (+30.6%) | 112.7 -> 578.2 (+412.8%) | 12.13 -> 3.78 (-68.9%) | 82.4 -> 264.8 (+221.3%) | 0.1 -> 0.0 (-97.1%) | 0/0/0 -> 0/0/0 | 0.00 -> 0.00 (0.0%) |
| storyboard | steady | 552.4 -> 384860.0 (+69565.3%) | 127.0 -> 460.1 (+262.2%) | 11.25 -> 6.16 (-45.2%) | 88.9 -> 162.3 (+82.6%) | 11.7 -> 0.0 (-100.0%) | 1/0/0 -> 0/0/0 | 9.03 -> 0.00 (-100.0%) |
| carousel | steady | 3568.2 -> 16866.7 (+372.7%) | 117.9 -> 5194.8 (+4307.3%) | 18.00 -> 2.32 (-87.1%) | 55.5 -> 430.6 (+675.2%) | 855.0 -> 14.5 (-98.3%) | 110/36/3 -> 1/0/0 | 856.30 -> 1.43 (-99.8%) |
