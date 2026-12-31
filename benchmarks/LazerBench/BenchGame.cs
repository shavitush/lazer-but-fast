// Copyright (c) 2026 lazer-but-fast contributors. Licensed under the MIT Licence.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using osu.Framework.Allocation;
using osu.Framework.Configuration;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Rendering;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Game;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Online.API;
using osu.Game.Performance;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Screens;
using osu.Game.Screens.Play;
using osu.Game.Skinning;
using osu.Game.Tests.Visual;
using osuTK;
using osuTK.Graphics;

#if LAZER_BUT_FAST
using osu.Framework.Input;
using osu.Framework.Input.Handlers.Mouse;
using osu.Framework.Input.States;
using osu.Game.Rulesets.Osu.Objects.Drawables;
using osu.Game.Rulesets.Osu.UI.Cursor;
using osu.Game.Rulesets.UI;
#endif

namespace LazerBench
{
    internal sealed class PhaseRecorder
    {
        public string Name { get; }

        private readonly TimestampBuffer updates;
        private readonly TimestampBuffer draws;
        private volatile bool closed;

        private sealed class TimestampBuffer(int capacity)
        {
            private readonly long[] timestamps = new long[capacity];
            private volatile int count;
            public volatile bool Overflowed;

            public void Record(long timestamp)
            {
                int index = count;
                if (index == timestamps.Length)
                {
                    Overflowed = true;
                    return;
                }

                timestamps[index] = timestamp;
                count = index + 1;
            }

            public FrameMetrics Compute(long startTicks, long endTicks)
            {
                int start = 0;
                int end = count;
                while (start < end && timestamps[start] < startTicks)
                    start++;
                while (end > start && timestamps[end - 1] > endTicks)
                    end--;

                return FrameStatsCalculator.Compute(timestamps.AsSpan(start, end - start), Stopwatch.Frequency, Overflowed);
            }
        }

        private long startWallTicks;
        private long endWallTicks;
        private long startAllocBytes;
        private long endAllocBytes;
        private int startGen0;
        private int startGen1;
        private int startGen2;
        private int endGen0;
        private int endGen1;
        private int endGen2;
        private TimeSpan startGcPause;
        private TimeSpan endGcPause;
        private TimeSpan startProcessCpu;
        private TimeSpan endProcessCpu;

        public PhaseRecorder(string name, int updateCapacity, int drawCapacity)
        {
            Name = name;
            updates = new TimestampBuffer(updateCapacity);
            draws = new TimestampBuffer(drawCapacity);
        }

        public void Begin(Process currentProcess)
        {
            startWallTicks = Stopwatch.GetTimestamp();
            startAllocBytes = GC.GetTotalAllocatedBytes(precise: true);
            startGen0 = GC.CollectionCount(0);
            startGen1 = GC.CollectionCount(1);
            startGen2 = GC.CollectionCount(2);
            startGcPause = GC.GetTotalPauseDuration();
            startProcessCpu = currentProcess.TotalProcessorTime;
        }

        public void End(Process currentProcess)
        {
            closed = true;
            endWallTicks = Stopwatch.GetTimestamp();
            endAllocBytes = GC.GetTotalAllocatedBytes(precise: true);
            endGen0 = GC.CollectionCount(0);
            endGen1 = GC.CollectionCount(1);
            endGen2 = GC.CollectionCount(2);
            endGcPause = GC.GetTotalPauseDuration();
            endProcessCpu = currentProcess.TotalProcessorTime;
        }

        public void RecordUpdate(long timestamp)
        {
            if (!closed)
                updates.Record(timestamp);
        }

        public void RecordDraw(long timestamp)
        {
            if (!closed)
                draws.Record(timestamp);
        }

        public bool AnyOverflow => updates.Overflowed || draws.Overflowed;

        public PhaseMetrics ToMetrics()
        {
            return new PhaseMetrics
            {
                Name = Name,
                DurationMs = (endWallTicks - startWallTicks) * 1000.0 / Stopwatch.Frequency,
                Update = updates.Compute(startWallTicks, endWallTicks),
                Draw = draws.Compute(startWallTicks, endWallTicks),
                GcAllocatedBytes = Math.Max(0, endAllocBytes - startAllocBytes),
                GcGen0 = Math.Max(0, endGen0 - startGen0),
                GcGen1 = Math.Max(0, endGen1 - startGen1),
                GcGen2 = Math.Max(0, endGen2 - startGen2),
                GcPauseMs = Math.Max(0.0, (endGcPause - startGcPause).TotalMilliseconds),
                ProcessCpuMs = Math.Max(0.0, (endProcessCpu - startProcessCpu).TotalMilliseconds),
            };
        }
    }

    internal partial class DrawProbeDrawable : Drawable
    {
        private readonly Func<PhaseRecorder?> getActiveRecorder;

        public DrawProbeDrawable(Func<PhaseRecorder?> getActiveRecorder)
        {
            this.getActiveRecorder = getActiveRecorder;
            Size = new Vector2(1, 1);
            Colour = Color4.Transparent;
            AlwaysPresent = true;
            Depth = float.MinValue;
        }

        protected override DrawNode CreateDrawNode() => new ProbeDrawNode(this, getActiveRecorder);

        private sealed class ProbeDrawNode(DrawProbeDrawable source, Func<PhaseRecorder?> getActiveRecorder) : DrawNode(source)
        {
            protected override void Draw(IRenderer renderer)
            {
                base.Draw(renderer);
                getActiveRecorder()?.RecordDraw(Stopwatch.GetTimestamp());
            }
        }
    }

    internal partial class BenchPlayerLoader(Func<Player> createPlayer) : PlayerLoader(createPlayer)
    {
        protected override double PlayerPushDelay => 0;

        protected override bool ReadyForGameplay => true;
    }

    internal partial class BenchGame : OsuGameBase
    {
        private readonly Program.CliConfig options;
        private readonly string scene;
        private readonly string runDirectory;
        private readonly string runId;
        private readonly Process currentProcess = Process.GetCurrentProcess();

        [Cached(typeof(IHighPerformanceSessionManager))]
        private readonly HighPerformanceSessionManager highPerformanceSessionManager = new HighPerformanceSessionManager();

        [Resolved]
        private FrameworkConfigManager frameworkConfig { get; set; } = null!;

#if LAZER_BUT_FAST
        private PerformanceExperimentBinding? performanceExperiments;
#endif

        private readonly List<PhaseRecorder> completedPhases = new List<PhaseRecorder>();
        private PhaseRecorder? activePhase;
        private PhaseRecorder? steadyRecorder;

        private RunEnvironment? capturedEnvironment;
        private readonly Dictionary<string, string> sceneMetadata = new Dictionary<string, string>(StringComparer.Ordinal);

        private string workloadId = string.Empty;
        private string workloadSha256 = string.Empty;
        private string? invalidReason;
        private Exception? fatalError;

        private enum BenchStage
        {
            Initializing,
            WaitingForWindowFocus,
            WaitingForCarousel,
            GameplayMapStart,
            Warmup,
            Steady,
            Finished,
        }

        private BenchStage stage = BenchStage.Initializing;
        private long stageStartTicks;

        private TestReplayPlayer? replayPlayer;
        private bool soughtCustomStart;
        private bool judgementHooked;
        private int steadyJudgedHits;
        private int totalJudgedHits;
        private double? gameplaySteadyStartClockMs;

        private CarouselStressScene? carouselScene;

        protected override int UnhandledExceptionsBeforeCrash => 0;

        public BenchGame(Program.CliConfig options, string runDirectory, string runId)
        {
            this.options = options;
            scene = options.Scenes[0];
            this.runDirectory = runDirectory;
            this.runId = runId;

            var dummyApi = new DummyAPIAccess();
            dummyApi.Logout();
            API = dummyApi;
        }

        protected override Storage CreateStorage(GameHost host, Storage defaultStorage)
        {
            string fullRunDir = Path.GetFullPath(runDirectory);
            string storageIni = Path.Combine(fullRunDir, "storage.ini");
            if (File.Exists(storageIni))
                throw new InvalidOperationException($"Refusing to start: unexpected storage.ini found in '{fullRunDir}'.");

            return host.GetStorage(fullRunDir);
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            try
            {
                verifyStorageIsolation();
                Host.MaximumInactiveHz = 0;
                configurePerformanceToggles();
                configureSkin();
                capturedEnvironment = captureAndVerifyEnvironment();
                subscribeRuntimeGuards();

                Add(new DrawProbeDrawable(() => Volatile.Read(ref activePhase)));

                if (options.AllowUnfocused || Host.IsActive.Value)
                {
                    setupScene();
                }
                else
                {
                    stage = BenchStage.WaitingForWindowFocus;
                    stageStartTicks = Stopwatch.GetTimestamp();
                }
            }
            catch (Exception ex)
            {
                fatalError = ex;
                Exit();
            }
        }

        private void subscribeRuntimeGuards()
        {
            var expectedFrameSync = frameworkConfig.Get<FrameSync>(FrameworkSetting.FrameSync);
            var expectedExecutionMode = frameworkConfig.Get<ExecutionMode>(FrameworkSetting.ExecutionMode);

            Host.IsActive.ValueChanged += e =>
            {
                if (!e.NewValue && !options.AllowUnfocused && Volatile.Read(ref activePhase) != null)
                    Interlocked.CompareExchange(ref invalidReason, "Window lost focus during measurement.", null);
            };

            frameworkConfig.GetBindable<FrameSync>(FrameworkSetting.FrameSync).ValueChanged += e =>
            {
                if (e.NewValue != expectedFrameSync && Volatile.Read(ref activePhase) != null)
                    Interlocked.CompareExchange(ref invalidReason, $"FrameSync changed during measurement to '{e.NewValue}'.", null);
            };

            frameworkConfig.GetBindable<ExecutionMode>(FrameworkSetting.ExecutionMode).ValueChanged += e =>
            {
                if (e.NewValue != expectedExecutionMode && Volatile.Read(ref activePhase) != null)
                    Interlocked.CompareExchange(ref invalidReason, $"ExecutionMode changed during measurement to '{e.NewValue}'.", null);
            };
        }

        private void verifyStorageIsolation()
        {
            string expectedRunDir = Path.GetFullPath(runDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string actualStorage = Path.GetFullPath(Storage.GetFullPath(string.Empty)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (!string.Equals(actualStorage, expectedRunDir, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Storage isolation check failed: Storage resolved to '{actualStorage}', expected '{expectedRunDir}'.");
            }

            string cachePath = Path.GetFullPath(Host.CacheStorage.GetFullPath(string.Empty));
            if (!cachePath.Contains($"lazer-bench-{runId}", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Cache storage isolation check failed: CacheStorage resolved to '{cachePath}', expected run marker 'lazer-bench-{runId}'.");
            }
        }

        private void configurePerformanceToggles()
        {
#if LAZER_BUT_FAST
            performanceExperiments = new PerformanceExperimentBinding(LocalConfig);
            performanceExperiments.BindSetting(OsuSetting.PerformanceExperimentSkipSliderRecyclePath, v => DrawableSlider.SkipRecyclePathOnKill = v);
            performanceExperiments.BindSetting(OsuSetting.PerformanceExperimentSkipTinyCursorTrail, v => CursorTrail.SkipTinyTrailTextures = v);

            foreach (var (key, raw) in options.Settings)
            {
                if (string.Equals(key, nameof(OsuSetting.PerformanceExperimentMaster), StringComparison.OrdinalIgnoreCase))
                    applyToggle(OsuSetting.PerformanceExperimentMaster, key, raw);
            }

            foreach (var (key, raw) in options.Settings)
            {
                if (Enum.TryParse<OsuSetting>(key, ignoreCase: true, out var setting) &&
                    PerformanceExperimentBinding.INDIVIDUAL_SETTINGS.Contains(setting))
                    applyToggle(setting, key, raw);
            }

            void applyToggle(OsuSetting setting, string key, string raw)
            {
                if (!bool.TryParse(raw, out bool value))
                    throw new ArgumentException($"Invalid boolean value '{raw}' for {key}.");

                LocalConfig.SetValue(setting, value);
            }
#endif
        }

        private void configureSkin()
        {
            SkinInfo skinInfo = options.Skin.ToLowerInvariant() switch
            {
                "argon" => ArgonSkin.CreateInfo(),
                "argon-pro" => ArgonProSkin.CreateInfo(),
                "classic" or "legacy" => DefaultLegacySkin.CreateInfo(),
                "triangles" => TrianglesSkin.CreateInfo(),
                "retro" => RetroSkin.CreateInfo(),
                _ => throw new ArgumentException($"Unknown skin '{options.Skin}'. Valid skins: argon, argon-pro, classic, triangles, retro."),
            };

            SkinManager.CurrentSkinInfo.Value = skinInfo.ToLiveUnmanaged();
        }

        private RunEnvironment captureAndVerifyEnvironment()
        {
            string actualRenderer = Host.ResolvedRenderer.ToString();
            string rendererInfo = Host.RendererInfo ?? Host.Renderer.GetType().Name;
            string actualSurface = extractSurfaceFromRendererInfo(rendererInfo);
            var actualExecMode = frameworkConfig.Get<ExecutionMode>(FrameworkSetting.ExecutionMode);
            var actualFrameSync = frameworkConfig.Get<FrameSync>(FrameworkSetting.FrameSync);
            bool actualVsync = actualFrameSync is FrameSync.VSync or FrameSync.VSyncVRR;

            if (!string.Equals(options.Renderer, "Automatic", StringComparison.OrdinalIgnoreCase))
            {
                bool matchesResolved = string.Equals(actualRenderer, options.Renderer, StringComparison.OrdinalIgnoreCase);
                bool matchesSurfaceFallback = string.Equals(actualRenderer, "Automatic", StringComparison.OrdinalIgnoreCase) &&
                                              !string.Equals(options.Surface, "Automatic", StringComparison.OrdinalIgnoreCase) &&
                                              string.Equals(actualSurface, options.Renderer, StringComparison.OrdinalIgnoreCase);

                if (!matchesResolved && !matchesSurfaceFallback)
                {
                    throw new InvalidOperationException(
                        $"Requested renderer '{options.Renderer}', but host resolved '{actualRenderer}' ({rendererInfo}).");
                }
            }

            if (!string.Equals(options.Surface, "Automatic", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(actualSurface, options.Surface, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Requested surface '{options.Surface}', but window initialized '{actualSurface}' ({rendererInfo}).");
            }

            if (!string.Equals(actualExecMode.ToString(), options.ExecutionMode, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Requested execution mode '{options.ExecutionMode}', but host is running '{actualExecMode}'.");
            }

            var appliedSettings = new Dictionary<string, string>(StringComparer.Ordinal);
            var osuConfigMap = LocalConfig.GetCurrentConfigurationForLogging();
            var fwConfigMap = frameworkConfig.GetCurrentConfigurationForLogging();

            foreach (var (key, expectedRaw) in options.Settings)
            {
                if (Enum.TryParse<OsuSetting>(key, ignoreCase: true, out var osuKey))
                    verifySetting(osuConfigMap, osuKey, expectedRaw);
                else if (Enum.TryParse<FrameworkSetting>(key, ignoreCase: true, out var fwKey))
                    verifySetting(fwConfigMap, fwKey, expectedRaw);
                else
                    throw new InvalidOperationException($"Unknown setting '{key}' for this build.");
            }

            void verifySetting<T>(IDictionary<T, string> config, T key, string expected) where T : struct, Enum
            {
                if (!config.TryGetValue(key, out string? actual))
                    throw new InvalidOperationException($"{typeof(T).Name}.{key} was not found in the active configuration.");

                if (!valuesMatch(expected, actual))
                    throw new InvalidOperationException($"Setting readback mismatch for {typeof(T).Name}.{key}: requested '{expected}', actual '{actual}'.");

                appliedSettings[key.ToString()] = actual;
            }

            var activeFlags = new Dictionary<string, bool>(StringComparer.Ordinal);
#if LAZER_BUT_FAST
            var flagChecks = new (string Name, OsuSetting Setting, bool Actual)[]
            {
                ("PrioritizePointerBeforeKeyboard", OsuSetting.PerformanceExperimentPrioritizePointerInput, InputManager.PrioritizePointerBeforeKeyboard),
                ("CoalesceMouseMotion", OsuSetting.PerformanceExperimentCoalesceMouseMotion, InputManager.CoalesceMouseMotion),
                ("SkipExternalCursorWarp", OsuSetting.PerformanceExperimentSkipExternalCursorWarp, MouseHandler.SkipExternalCursorWarp),
                ("UseZeroAllocDifference", OsuSetting.PerformanceExperimentZeroAllocButtonDiff, ButtonStates.UseZeroAllocDifference),
                ("AdvanceClockBeforeInput", OsuSetting.PerformanceExperimentAdvanceClockBeforeInput, FrameStabilityContainer.AdvanceClockBeforeInput),
                ("UseTimestampedInput", OsuSetting.PerformanceExperimentTimestampedInput, InputManager.UseTimestampedInput && FrameStabilityContainer.UseTimestampedInput),
                ("SkipTinyTrailTextures", OsuSetting.PerformanceExperimentSkipTinyCursorTrail, CursorTrail.SkipTinyTrailTextures),
                ("TripleBufferUseBackoffWait", OsuSetting.PerformanceExperimentTripleBufferBackoff, TripleBuffer.UseBackoffWait),
                ("UsePostSwapSingleThreadThrottle", OsuSetting.PerformanceExperimentPostSwapSingleThreadThrottle, ThreadRunner.UsePostSwapSingleThreadThrottle),
                ("SkipSliderRecyclePathOnKill", OsuSetting.PerformanceExperimentSkipSliderRecyclePath, DrawableSlider.SkipRecyclePathOnKill),
                ("UseFullPrePlayGCAndPauseExit", OsuSetting.PerformanceExperimentPrePlayFullGC, HighPerformanceSessionManager.UseFullPrePlayGCAndPauseExit),
                ("SkipDiskFlush", OsuSetting.PerformanceExperimentSkipDiskFlush, FlushingStream.SkipDiskFlush),
            };

            foreach (var (name, setting, actual) in flagChecks)
            {
                bool expected = LocalConfig.Get<bool>(setting);
                if (actual != expected)
                {
                    throw new InvalidOperationException(
                        $"Performance flag '{name}' ({setting}) is {actual}, expected {expected}.");
                }

                activeFlags[name] = actual;
            }
#endif

            int winW = Host.Window?.ClientSize.Width ?? options.Width;
            int winH = Host.Window?.ClientSize.Height ?? options.Height;

            return new RunEnvironment
            {
                RendererRequested = options.Renderer,
                RendererActual = actualRenderer,
                RendererInfo = rendererInfo,
                SurfaceRequested = options.Surface,
                ExecutionModeRequested = options.ExecutionMode,
                ExecutionModeActual = actualExecMode.ToString(),
                FrameSyncActual = actualFrameSync.ToString(),
                Vsync = actualVsync,
                WindowWidth = winW,
                WindowHeight = winH,
                AppliedSettings = appliedSettings,
                ActivePerformanceFlags = activeFlags,
            };
        }

        private static string extractSurfaceFromRendererInfo(string rendererInfo)
        {
            int slash = rendererInfo.LastIndexOf('/');
            return slash >= 0 && slash + 1 < rendererInfo.Length
                ? rendererInfo[(slash + 1)..].Trim()
                : "Unknown";
        }

        private static bool valuesMatch(string expected, string actual)
        {
            if (string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            if (double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out double ed) &&
                double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double ad))
            {
                return Math.Abs(ed - ad) < 1e-6;
            }

            return false;
        }

        private void setupScene()
        {
            int standardCap = (int)Math.Clamp(Math.Ceiling((options.DurationSeconds + 5.0) * 35_000), 200_000, 4_000_000);

            // Unthrottled storyboard updates can exceed 300 kHz.
            int updateCap = scene == "storyboard"
                ? (int)Math.Clamp(Math.Ceiling((options.DurationSeconds + 2.0) * 450_000), 500_000, 16_000_000)
                : standardCap;
            steadyRecorder = new PhaseRecorder("steady", updateCap, standardCap);

            if (scene == "ui-stress")
            {
                var uiScene = new UiStressScene();
                workloadId = uiScene.WorkloadId;
                workloadSha256 = uiScene.WorkloadSha256;
                Add(uiScene);
                stage = BenchStage.Warmup;
                stageStartTicks = Stopwatch.GetTimestamp();
                return;
            }

            if (scene == "storyboard")
            {
                double totalSeconds = options.WarmupSeconds + options.DurationSeconds + 10.0;
                var storyboardScene = new StoryboardStressScene(totalSeconds);
                workloadId = storyboardScene.WorkloadId;
                workloadSha256 = storyboardScene.WorkloadSha256;
                sceneMetadata["spriteCount"] = StoryboardStressScene.SPRITE_COUNT.ToString(CultureInfo.InvariantCulture);
                Add(storyboardScene);
                stage = BenchStage.Warmup;
                stageStartTicks = Stopwatch.GetTimestamp();
                return;
            }

            if (scene == "carousel")
            {
                Ruleset.Value = RulesetStore.GetRuleset(0) ?? RulesetStore.AvailableRulesets.First();
                carouselScene = new CarouselStressScene();
                workloadId = carouselScene.WorkloadId;
                workloadSha256 = carouselScene.WorkloadSha256;
                Add(carouselScene);
                stage = BenchStage.WaitingForCarousel;
                stageStartTicks = Stopwatch.GetTimestamp();
                return;
            }

            WorkingBeatmap working;
            RulesetInfo rulesetInfo;

            if (scene == "map")
            {
                (working, rulesetInfo) = importUserMap();
            }
            else
            {
                double targetSeconds = Math.Max(15.0, options.WarmupSeconds + options.DurationSeconds + 12.0);
                var generated = WorkloadGenerator.BuildBeatmap(scene, targetSeconds);
                workloadId = generated.WorkloadId;
                workloadSha256 = generated.Sha256;
                sceneMetadata["objectCount"] = generated.ObjectCount.ToString(CultureInfo.InvariantCulture);

                working = ProceduralWorkingBeatmap.Create(generated, targetSeconds + 5.0, RulesetStore, Audio);
                rulesetInfo = working.BeatmapInfo.Ruleset;
            }

            Ruleset.Value = rulesetInfo;
            Beatmap.Value = working;

            var rulesetInstance = rulesetInfo.CreateInstance();
            var mods = new List<Mod>();
            var autoplay = rulesetInstance.GetAutoplayMod();
            if (autoplay == null)
                throw new InvalidOperationException($"Ruleset '{rulesetInfo.ShortName}' does not provide an Autoplay mod.");
            mods.Add(autoplay);

            var noFail = rulesetInstance.CreateMod<ModNoFail>();
            if (noFail != null)
                mods.Add(noFail);

            SelectedMods.Value = mods;

            var screenStack = new OsuScreenStack
            {
                RelativeSizeAxes = Axes.Both,
            };
            Add(screenStack);

            var mapStartRecorder = new PhaseRecorder("map-start", 250_000, 250_000);
            mapStartRecorder.Begin(currentProcess);
            Volatile.Write(ref activePhase, mapStartRecorder);

            var loader = new BenchPlayerLoader(() =>
            {
                replayPlayer = new TestReplayPlayer(allowPause: false, showResults: false, pauseOnFocusLost: false);
                return replayPlayer;
            });

            screenStack.Push(loader);
            stage = BenchStage.GameplayMapStart;
            stageStartTicks = Stopwatch.GetTimestamp();
        }

        private (WorkingBeatmap Working, RulesetInfo Ruleset) importUserMap()
        {
            if (string.IsNullOrWhiteSpace(options.MapPath))
                throw new InvalidOperationException("--map <path.osz> is required for the 'map' scene.");

            string sourcePath = Path.GetFullPath(options.MapPath);
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException($"Beatmap archive not found: '{sourcePath}'.", sourcePath);

            // BeatmapImporter deletes the archive it imports.
            string copyPath = Path.Combine(runDirectory, "user-map-copy.osz");
            File.Copy(sourcePath, copyPath, overwrite: true);

            string archiveSha;
            using (var fs = File.OpenRead(copyPath))
                archiveSha = Convert.ToHexStringLower(SHA256.HashData(fs));

            var importedTask = BeatmapManager.Import(new ImportTask(copyPath));
            var liveSet = importedTask.GetAwaiter().GetResult()
                ?? throw new InvalidOperationException($"Failed to import beatmap archive '{sourcePath}'.");

            BeatmapInfo selectedBeatmap = liveSet.PerformRead(set =>
            {
                var beatmaps = set.Beatmaps.ToList();
                if (beatmaps.Count == 0)
                    throw new InvalidOperationException($"Imported archive '{sourcePath}' contains no beatmap difficulties.");

                BeatmapInfo? chosen;
                if (!string.IsNullOrWhiteSpace(options.Difficulty))
                {
                    chosen = beatmaps.FirstOrDefault(b =>
                        string.Equals(b.DifficultyName, options.Difficulty, StringComparison.OrdinalIgnoreCase));

                    if (chosen == null)
                    {
                        string available = string.Join(", ", beatmaps.Select(b => $"'{b.DifficultyName}'"));
                        throw new InvalidOperationException(
                            $"Difficulty '{options.Difficulty}' not found in '{Path.GetFileName(sourcePath)}'. Available: {available}.");
                    }
                }
                else
                {
                    chosen = beatmaps.OrderByDescending(b => b.StarRating).First();
                }

                return chosen.Detach();
            });

            if (!File.Exists(sourcePath))
                throw new InvalidOperationException($"Safety check failed: original map file '{sourcePath}' disappeared during import.");

            var working = BeatmapManager.GetWorkingBeatmap(selectedBeatmap);
            string title = selectedBeatmap.Metadata.Title ?? Path.GetFileNameWithoutExtension(sourcePath);
            string diff = selectedBeatmap.DifficultyName ?? "default";

            workloadId = $"user-map:{Path.GetFileName(sourcePath)}:{diff}:start={options.StartMs ?? 0}";
            string hashInput = $"{archiveSha}|{diff}|{options.StartMs ?? 0}";
            workloadSha256 = WorkloadGenerator.ComputeSha256Hex(Encoding.UTF8.GetBytes(hashInput));

            sceneMetadata["beatmapTitle"] = title;
            sceneMetadata["beatmapVersion"] = diff;
            sceneMetadata["ruleset"] = selectedBeatmap.Ruleset.ShortName;
            if (options.StartMs.HasValue)
                sceneMetadata["startMs"] = options.StartMs.Value.ToString("F0", CultureInfo.InvariantCulture);

            return (working, selectedBeatmap.Ruleset);
        }

        protected override void Update()
        {
            base.Update();

            if (fatalError != null || stage == BenchStage.Finished)
                return;

            long nowTicks = Stopwatch.GetTimestamp();
            Volatile.Read(ref activePhase)?.RecordUpdate(nowTicks);

            try
            {
                advanceStateMachine(nowTicks);
            }
            catch (Exception ex)
            {
                fatalError = ex;
                Volatile.Write(ref activePhase, null);
                Exit();
            }
        }

        private void advanceStateMachine(long nowTicks)
        {
            double elapsedStageSec = (nowTicks - stageStartTicks) / (double)Stopwatch.Frequency;

            if (Volatile.Read(ref activePhase) != null)
            {
                if (!options.AllowUnfocused)
                {
                    bool minimized = Host.Window?.WindowState == osu.Framework.Platform.WindowState.Minimised;
                    bool unfocused = !Host.IsActive.Value;
                    if (minimized || unfocused)
                    {
                        Interlocked.CompareExchange(
                            ref invalidReason,
                            minimized ? "Window was minimized during measurement." : "Window lost focus during measurement.",
                            null);
                    }
                }

                if (Host.Window != null && capturedEnvironment != null)
                {
                    int curW = Host.Window.ClientSize.Width;
                    int curH = Host.Window.ClientSize.Height;
                    if (curW != capturedEnvironment.WindowWidth || curH != capturedEnvironment.WindowHeight)
                    {
                        Interlocked.CompareExchange(
                            ref invalidReason,
                            $"Window resized during measurement ({curW}x{curH} != {capturedEnvironment.WindowWidth}x{capturedEnvironment.WindowHeight}).",
                            null);
                    }
                }
            }

            switch (stage)
            {
                case BenchStage.WaitingForWindowFocus:
                    if (Host.IsActive.Value || elapsedStageSec >= 2.0)
                        setupScene();
                    break;

                case BenchStage.WaitingForCarousel:
                    if (carouselScene != null && carouselScene.IsCarouselReady)
                    {
                        stage = BenchStage.Warmup;
                        stageStartTicks = nowTicks;
                    }
                    else if (elapsedStageSec > 30.0)
                    {
                        throw new TimeoutException($"Carousel failed to load beatmap sets within 30s (displayable={carouselScene?.DisplayableItems ?? 0}).");
                    }
                    break;

                case BenchStage.GameplayMapStart:
                    if (replayPlayer != null && replayPlayer.IsLoaded && replayPlayer.LoadedBeatmapSuccessfully)
                    {
                        if (!judgementHooked && replayPlayer.ScoreProcessor != null)
                        {
                            judgementHooked = true;
                            replayPlayer.ScoreProcessor.NewJudgement += _ =>
                            {
                                Interlocked.Increment(ref totalJudgedHits);
                                if (stage == BenchStage.Steady)
                                    Interlocked.Increment(ref steadyJudgedHits);
                            };
                        }

                        if (!soughtCustomStart && options.StartMs.HasValue && options.StartMs.Value > 0 && replayPlayer.GameplayClockContainer != null)
                        {
                            soughtCustomStart = true;
                            replayPlayer.Seek(options.StartMs.Value);
                        }

                        double clockMs = replayPlayer.GameplayClockContainer?.CurrentTime ?? 0;
                        double targetMapStartMs = (options.StartMs ?? 0) + 2500.0;
                        bool catchingUp = replayPlayer.DrawableRuleset?.FrameStableClock?.IsCatchingUp.Value == true;

                        bool reachedTarget = clockMs >= targetMapStartMs && !catchingUp;
                        if (!reachedTarget)
                        {
                            if (elapsedStageSec < 15.0)
                                break;

                            Interlocked.CompareExchange(
                                ref invalidReason,
                                string.Create(CultureInfo.InvariantCulture, $"Gameplay did not reach map-start target ({targetMapStartMs:F0}ms, clock={clockMs:F0}ms, catchingUp={catchingUp}) within 15s."),
                                null);
                        }

                        finishActivePhase();
                        stage = BenchStage.Warmup;
                        stageStartTicks = nowTicks;
                    }
                    else if (elapsedStageSec > 30.0)
                    {
                        throw new TimeoutException("PlayerLoader did not enter gameplay within 30 seconds.");
                    }
                    break;

                case BenchStage.Warmup:
                    if (elapsedStageSec >= options.WarmupSeconds)
                    {
                        if (replayPlayer?.GameplayClockContainer != null)
                            gameplaySteadyStartClockMs = replayPlayer.GameplayClockContainer.CurrentTime;

                        carouselScene?.ResetMeasurementCounters();
                        steadyRecorder!.Begin(currentProcess);
                        Volatile.Write(ref activePhase, steadyRecorder);
                        stage = BenchStage.Steady;
                        stageStartTicks = nowTicks;
                    }
                    break;

                case BenchStage.Steady:
                    if (elapsedStageSec >= options.DurationSeconds)
                    {
                        finishActivePhase();
                        finalizeSceneMetadata();
                        stage = BenchStage.Finished;
                        Exit();
                    }
                    break;
            }
        }

        private void finishActivePhase()
        {
            var recorder = Interlocked.Exchange(ref activePhase, null)!;
            recorder.End(currentProcess);
            completedPhases.Add(recorder);

            if (recorder.AnyOverflow)
                Interlocked.CompareExchange(ref invalidReason, $"Timestamp buffer overflowed in phase '{recorder.Name}'.", null);
        }

        private void finalizeSceneMetadata()
        {
            if (WorkloadGenerator.IsGameplayScene(scene))
            {
                int steadyHits = Volatile.Read(ref steadyJudgedHits);
                int allHits = Volatile.Read(ref totalJudgedHits);
                sceneMetadata["judgedHits"] = steadyHits.ToString(CultureInfo.InvariantCulture);
                sceneMetadata["totalJudgedHits"] = allHits.ToString(CultureInfo.InvariantCulture);

                if (replayPlayer?.GameplayClockContainer != null && gameplaySteadyStartClockMs.HasValue)
                {
                    double clockAdvanced = replayPlayer.GameplayClockContainer.CurrentTime - gameplaySteadyStartClockMs.Value;
                    sceneMetadata["gameplayClockAdvancedMs"] = clockAdvanced.ToString("F1", CultureInfo.InvariantCulture);

                    double minExpectedMs = options.DurationSeconds * 1000.0 * 0.75;
                    if (clockAdvanced < minExpectedMs)
                    {
                        Interlocked.CompareExchange(
                            ref invalidReason,
                            string.Create(CultureInfo.InvariantCulture, $"Gameplay clock advanced only {clockAdvanced:F0}ms during {options.DurationSeconds:F1}s steady window."),
                            null);
                    }
                }

                if (replayPlayer?.ScoreProcessor?.HasCompleted.Value == true)
                    Interlocked.CompareExchange(ref invalidReason, "Beatmap completed before steady measurement window finished.", null);

                if (steadyHits <= 0)
                    Interlocked.CompareExchange(ref invalidReason, "No hit judgements occurred during steady gameplay window.", null);
            }

            if (carouselScene != null)
            {
                sceneMetadata["displayableItems"] = carouselScene.DisplayableItems.ToString(CultureInfo.InvariantCulture);
                sceneMetadata["peakVisibleItems"] = carouselScene.PeakVisibleItems.ToString(CultureInfo.InvariantCulture);
                sceneMetadata["absoluteScrollingVerified"] = carouselScene.EverAbsoluteScrolled ? "true" : "false";
                sceneMetadata["scrubSteps"] = carouselScene.ScrubSteps.ToString(CultureInfo.InvariantCulture);
                sceneMetadata["scrubSpanPixels"] = carouselScene.ScrubSpanPixels.ToString("F1", CultureInfo.InvariantCulture);

                if (!carouselScene.EverAbsoluteScrolled)
                    Interlocked.CompareExchange(ref invalidReason, "Carousel AbsoluteScrolling did not activate during right-drag scrub.", null);
                if (carouselScene.PeakVisibleItems <= 0)
                    Interlocked.CompareExchange(ref invalidReason, "Carousel rendered zero visible panels during scrub.", null);
                if (carouselScene.ScrubSpanPixels <= 50f)
                    Interlocked.CompareExchange(ref invalidReason, "Carousel scrub span was too small during measurement.", null);
            }
        }

        public SceneResult BuildResult()
        {
            if (fatalError != null)
                throw new InvalidOperationException($"Benchmark scene '{scene}' failed: {fatalError.Message}", fatalError);

            if (capturedEnvironment == null)
                throw new InvalidOperationException($"Benchmark scene '{scene}' exited before environment initialization.");

            if (stage != BenchStage.Finished)
                Interlocked.CompareExchange(ref invalidReason, $"Benchmark exited early in stage '{stage}'.", null);

            var phaseMetrics = completedPhases.Select(p => p.ToMetrics()).ToList();

            string[] expectedPhases = WorkloadGenerator.IsGameplayScene(scene)
                ? new[] { "map-start", "steady" }
                : new[] { "steady" };

            foreach (string expected in expectedPhases)
            {
                if (!phaseMetrics.Any(p => p.Name == expected))
                    Interlocked.CompareExchange(ref invalidReason, $"Missing expected phase '{expected}'.", null);
            }

            foreach (var p in phaseMetrics)
            {
                if (p.Update.BufferOverflowed || p.Draw.BufferOverflowed)
                    Interlocked.CompareExchange(ref invalidReason, $"Timestamp buffer overflowed in phase '{p.Name}'.", null);

                if (p.Update.FrameCount < 2 || p.Draw.FrameCount < 2)
                {
                    Interlocked.CompareExchange(
                        ref invalidReason,
                        $"Phase '{p.Name}' recorded too few frames (update={p.Update.FrameCount}, draw={p.Draw.FrameCount}).",
                        null);
                }
                else if (p.DurationMs >= 1000.0 && (p.Update.ElapsedMs < p.DurationMs * 0.5 || p.Draw.ElapsedMs < p.DurationMs * 0.5))
                {
                    Interlocked.CompareExchange(
                        ref invalidReason,
                        string.Create(CultureInfo.InvariantCulture, $"Phase '{p.Name}' had insufficient sample coverage (update={p.Update.ElapsedMs:F0}ms, draw={p.Draw.ElapsedMs:F0}ms, duration={p.DurationMs:F0}ms)."),
                        null);
                }
            }

            string? finalInvalidReason = Volatile.Read(ref invalidReason);

            return new SceneResult
            {
                Scene = scene,
                WorkloadId = workloadId,
                WorkloadSha256 = workloadSha256,
                Valid = finalInvalidReason == null,
                InvalidReason = finalInvalidReason,
                Environment = capturedEnvironment,
                Phases = phaseMetrics,
                Metadata = sceneMetadata,
            };
        }
    }
}
