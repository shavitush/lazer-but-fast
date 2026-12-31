// Copyright (c) 2026 lazer-but-fast contributors. Licensed under the MIT Licence.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using osu.Framework;
using osu.Framework.Configuration;
using osu.Framework.Development;
using osu.Framework.Platform;
using osu.Game.Configuration;

namespace LazerBench
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                printUsage();
                return 0;
            }

            try
            {
                string command = args[0].ToLowerInvariant();
                string[] rest = args[1..];

                return command switch
                {
                    "run" => runCommand(rest),
                    "ab" => abCommand(rest),
                    "compare" => compareCommand(rest),
                    "selftest" => selftestCommand(),
                    "__worker" => workerCommand(rest),
                    "__buildinfo" => buildInfoCommand(),
                    _ => throw new ArgumentException($"Unknown command '{args[0]}'. Run with --help for usage."),
                };
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                if (args[0] == "__worker")
                    Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        private static void printUsage()
        {
            Console.WriteLine(
                """
                LazerBench - reproducible performance benchmark runner for osu!lazer and lazer-but-fast

                Commands:
                  run [options]                  Run one or more benchmark scenes against this build
                  ab --a <binA> --b <binB> ...   Run interleaved A/B rounds across two LazerBench builds
                  compare <a.json> <b.json>      Compare two benchmark JSON reports and print Markdown
                  selftest                       Run deterministic offline self-checks

                Common options (run / ab):
                  --scene <list>                 Comma-separated scenes or 'all' (default: all)
                                                 Built-in: osu, taiko, catch, mania, ui-stress, storyboard, carousel
                  --map <path.osz>               Benchmark a local .osz beatmap (copied before import; original untouched)
                  --difficulty <name>            Difficulty name when using --map (default: highest star rating)
                  --start <ms>                   Start timestamp in ms when using --map
                  --skin <name>                  argon (default), argon-pro, classic, triangles, retro
                  --renderer <name>              Automatic (default), Vulkan, Direct3D12, Direct3D11, OpenGL, Metal
                  --surface <name>               Automatic (default), Vulkan, Direct3D12, Direct3D11, OpenGL, Metal
                  --execution-mode <mode>        MultiThreaded (default) or SingleThread
                  --vsync                        Enable vertical sync (default: off / unlimited FPS)
                  --size <WxH>                   Window size (default: 1280x720)
                  --warmup <seconds>             Warmup duration per scene (default: 3)
                  --duration <seconds>           Measurement duration per scene (default: 12)
                  --rounds <n>                   Number of rounds per scene (default: 3)
                  --set <Key=Value>              Override an OsuSetting or FrameworkSetting (repeatable)
                  --allow-unfocused              Do not invalidate a run if window focus is lost

                Additional options (run):
                  --label <name>                 Report label (default: run)
                  --out <path.json>              Output JSON report path

                Additional options (ab):
                  --a <path>                     Path to baseline LazerBench (.dll or executable)
                  --b <path>                     Path to candidate LazerBench (.dll or executable)
                  --label-a <name>               Baseline label (default: baseline)
                  --label-b <name>               Candidate label (default: candidate)
                  --a-renderer / --b-renderer    Per-side renderer override
                  --a-skin / --b-skin            Per-side skin override
                  --a-execution-mode / --b-execution-mode
                  --a-set / --b-set <Key=Value>  Per-side setting override (repeatable)
                  --out-dir <dir>                Output directory for baseline.json, candidate.json, comparison.md
                  --allow-mismatch               Allow comparing A/B reports with differing window/duration/workload

                Additional options (compare):
                  --allow-mismatch               Allow comparing reports with differing window/duration/workload
                """);
        }

        private static void ensureReleaseBuild()
        {
            if (DebugUtils.IsDebugBuild)
                throw new InvalidOperationException("Refusing to benchmark a Debug build. Build with '-c Release'.");
        }

        private static BuildInfo collectBuildInfo()
        {
            var asm = Assembly.GetExecutingAssembly();
            var meta = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
                .GroupBy(a => a.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Value ?? string.Empty, StringComparer.Ordinal);

            return new BuildInfo
            {
                Configuration = DebugUtils.IsDebugBuild ? "Debug" : "Release",
                OsuPath = meta.GetValueOrDefault("OsuPath", string.Empty),
                OsuGitCommit = meta.GetValueOrDefault("OsuGitCommit", "unknown"),
                FrameworkGitCommit = string.IsNullOrWhiteSpace(meta.GetValueOrDefault("FrameworkGitCommit", string.Empty))
                    ? $"nuget:{typeof(GameHost).Assembly.GetName().Version}"
                    : meta["FrameworkGitCommit"],
                FrameworkAssemblyPath = typeof(GameHost).Assembly.Location,
                PatchedTogglesCompiled = string.Equals(meta.GetValueOrDefault("PatchedToggles", "false"), "true", StringComparison.OrdinalIgnoreCase),
                RuntimeVersion = RuntimeInformation.FrameworkDescription,
                OsDescription = RuntimeInformation.OSDescription,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
                CpuCount = Environment.ProcessorCount,
            };
        }

        private static int buildInfoCommand()
        {
            Console.WriteLine(JsonSchema.Serialize(collectBuildInfo()));
            return 0;
        }

        private enum ParseMode
        {
            Run,
            Ab,
            Worker,
        }

        internal sealed class CliConfig
        {
            public List<string> Scenes { get; set; } = new List<string>(WorkloadGenerator.BuiltInScenes);
            public string Skin { get; set; } = "argon";
            public string Renderer { get; set; } = "Automatic";
            public string Surface { get; set; } = "Automatic";
            public string ExecutionMode { get; set; } = "MultiThreaded";
            public bool Vsync { get; set; }
            public int Width { get; set; } = 1280;
            public int Height { get; set; } = 720;
            public double WarmupSeconds { get; set; } = 3.0;
            public double DurationSeconds { get; set; } = 12.0;
            public int Rounds { get; set; } = 3;
            public string? MapPath { get; set; }
            public string? Difficulty { get; set; }
            public double? StartMs { get; set; }
            public Dictionary<string, string> Settings { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public bool AllowUnfocused { get; set; }

            // Run options
            public string Label { get; set; } = "run";
            public string? OutPath { get; set; }

            // AB options
            public string? BinaryA { get; set; }
            public string? BinaryB { get; set; }
            public string LabelA { get; set; } = "baseline";
            public string LabelB { get; set; } = "candidate";
            public string? RendererA { get; set; }
            public string? RendererB { get; set; }
            public string? SkinA { get; set; }
            public string? SkinB { get; set; }
            public string? ExecModeA { get; set; }
            public string? ExecModeB { get; set; }
            public Dictionary<string, string> SettingsA { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public Dictionary<string, string> SettingsB { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
            public string? OutDir { get; set; }
            public bool AllowMismatch { get; set; }

            // Worker options
            public string? WorkerOut { get; set; }
            public string? RunId { get; set; }
            public string? RunDir { get; set; }
        }

        private static CliConfig parseArgs(string[] args, ParseMode mode)
        {
            var cfg = new CliConfig();
            bool explicitScenes = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string nextValue()
                {
                    if (i + 1 >= args.Length)
                        throw new ArgumentException($"Option '{arg}' requires a value.");
                    return args[++i];
                }

                void requireMode(ParseMode expected)
                {
                    if (mode != expected)
                        throw new ArgumentException($"Option '{arg}' is not valid for this command.");
                }

                switch (arg)
                {
                    case "--scene":
                        explicitScenes = true;
                        string raw = nextValue();
                        cfg.Scenes = string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase)
                            ? new List<string>(WorkloadGenerator.BuiltInScenes)
                            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Select(s => s.ToLowerInvariant())
                                .ToList();
                        break;
                    case "--map":
                        cfg.MapPath = Path.GetFullPath(nextValue());
                        if (!explicitScenes)
                            cfg.Scenes = new List<string> { "map" };
                        break;
                    case "--difficulty":
                        cfg.Difficulty = nextValue();
                        break;
                    case "--start":
                        cfg.StartMs = parseFiniteDouble(nextValue(), "--start");
                        break;
                    case "--skin":
                        cfg.Skin = nextValue();
                        break;
                    case "--renderer":
                        cfg.Renderer = nextValue();
                        break;
                    case "--surface":
                        cfg.Surface = nextValue();
                        break;
                    case "--execution-mode":
                        cfg.ExecutionMode = nextValue();
                        break;
                    case "--vsync":
                        cfg.Vsync = true;
                        break;
                    case "--size":
                        var parts = nextValue().Split('x', 'X');
                        if (parts.Length != 2 || !int.TryParse(parts[0], out int w) || !int.TryParse(parts[1], out int h) || w < 640 || h < 480)
                            throw new ArgumentException("--size must be WxH with width >= 640 and height >= 480 (for example 1280x720).");
                        cfg.Width = w;
                        cfg.Height = h;
                        break;
                    case "--warmup":
                        cfg.WarmupSeconds = parseFiniteDouble(nextValue(), "--warmup");
                        break;
                    case "--duration":
                        cfg.DurationSeconds = parseFiniteDouble(nextValue(), "--duration");
                        break;
                    case "--rounds":
                        if (mode == ParseMode.Worker)
                            throw new ArgumentException("Option '--rounds' is not valid for __worker.");
                        cfg.Rounds = int.Parse(nextValue(), CultureInfo.InvariantCulture);
                        break;
                    case "--set":
                        parseSettingPair(nextValue(), cfg.Settings);
                        break;
                    case "--allow-unfocused":
                        cfg.AllowUnfocused = true;
                        break;
                    case "--label":
                        requireMode(ParseMode.Run);
                        cfg.Label = nextValue();
                        break;
                    case "--out":
                        requireMode(ParseMode.Run);
                        cfg.OutPath = nextValue();
                        break;
                    case "--a":
                        requireMode(ParseMode.Ab);
                        cfg.BinaryA = Path.GetFullPath(nextValue());
                        break;
                    case "--b":
                        requireMode(ParseMode.Ab);
                        cfg.BinaryB = Path.GetFullPath(nextValue());
                        break;
                    case "--label-a":
                        requireMode(ParseMode.Ab);
                        cfg.LabelA = nextValue();
                        break;
                    case "--label-b":
                        requireMode(ParseMode.Ab);
                        cfg.LabelB = nextValue();
                        break;
                    case "--a-renderer":
                        requireMode(ParseMode.Ab);
                        cfg.RendererA = nextValue();
                        break;
                    case "--b-renderer":
                        requireMode(ParseMode.Ab);
                        cfg.RendererB = nextValue();
                        break;
                    case "--a-skin":
                        requireMode(ParseMode.Ab);
                        cfg.SkinA = nextValue();
                        break;
                    case "--b-skin":
                        requireMode(ParseMode.Ab);
                        cfg.SkinB = nextValue();
                        break;
                    case "--a-execution-mode":
                        requireMode(ParseMode.Ab);
                        cfg.ExecModeA = nextValue();
                        break;
                    case "--b-execution-mode":
                        requireMode(ParseMode.Ab);
                        cfg.ExecModeB = nextValue();
                        break;
                    case "--a-set":
                        requireMode(ParseMode.Ab);
                        parseSettingPair(nextValue(), cfg.SettingsA);
                        break;
                    case "--b-set":
                        requireMode(ParseMode.Ab);
                        parseSettingPair(nextValue(), cfg.SettingsB);
                        break;
                    case "--out-dir":
                        requireMode(ParseMode.Ab);
                        cfg.OutDir = Path.GetFullPath(nextValue());
                        break;
                    case "--allow-mismatch":
                        requireMode(ParseMode.Ab);
                        cfg.AllowMismatch = true;
                        break;
                    case "--worker-out":
                        requireMode(ParseMode.Worker);
                        cfg.WorkerOut = nextValue();
                        break;
                    case "--run-id":
                        requireMode(ParseMode.Worker);
                        cfg.RunId = nextValue();
                        break;
                    case "--run-dir":
                        requireMode(ParseMode.Worker);
                        cfg.RunDir = Path.GetFullPath(nextValue());
                        break;
                    default:
                        throw new ArgumentException($"Unknown option '{arg}'.");
                }
            }

            if (cfg.Scenes.Count == 0)
                throw new ArgumentException("At least one scene must be specified.");
            if (cfg.Rounds < 1)
                throw new ArgumentException("--rounds must be >= 1.");
            if (cfg.WarmupSeconds < 0)
                throw new ArgumentException("--warmup must be >= 0.");
            if (cfg.DurationSeconds <= 0)
                throw new ArgumentException("--duration must be > 0.");
            if (cfg.StartMs < 0)
                throw new ArgumentException("--start must be >= 0.");

            foreach (string s in cfg.Scenes)
            {
                if (s != "map" && !WorkloadGenerator.BuiltInScenes.Contains(s))
                    throw new ArgumentException($"Unknown scene '{s}'. Valid scenes: {string.Join(", ", WorkloadGenerator.BuiltInScenes)}, map.");
            }

            bool hasMapScene = cfg.Scenes.Contains("map");
            if (cfg.MapPath != null && explicitScenes && !hasMapScene)
                throw new ArgumentException("--map cannot be used when --scene does not include 'map'.");
            if (hasMapScene && string.IsNullOrWhiteSpace(cfg.MapPath))
                throw new ArgumentException("Scene 'map' requires --map <path.osz>.");
            if ((cfg.Difficulty != null || cfg.StartMs.HasValue) && !hasMapScene)
                throw new ArgumentException("--difficulty and --start can only be used with --map.");

            if (cfg.MapPath != null)
            {
                if (!string.IsNullOrWhiteSpace(cfg.OutPath) && pathsEqual(cfg.MapPath, cfg.OutPath))
                    throw new ArgumentException("--out cannot point to the same file as --map.");

                if (!string.IsNullOrWhiteSpace(cfg.WorkerOut) && pathsEqual(cfg.MapPath, cfg.WorkerOut))
                    throw new ArgumentException("--worker-out cannot point to the same file as --map.");

                if (!string.IsNullOrWhiteSpace(cfg.OutDir))
                {
                    foreach (string name in new[] { "baseline.json", "candidate.json", "comparison.md" })
                    {
                        if (pathsEqual(cfg.MapPath, Path.Combine(cfg.OutDir, name)))
                            throw new ArgumentException($"--out-dir output '{name}' collides with --map path.");
                    }
                }
            }

            if (mode == ParseMode.Worker)
            {
                if (cfg.Scenes.Count != 1)
                    throw new ArgumentException("__worker requires exactly one --scene.");
                if (string.IsNullOrWhiteSpace(cfg.WorkerOut))
                    throw new ArgumentException("__worker requires --worker-out <path>.");
            }

            return cfg;
        }

        private static double parseFiniteDouble(string raw, string optionName)
        {
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw new ArgumentException($"Invalid numeric value '{raw}' for {optionName}.");
            return value;
        }

        private static bool pathsEqual(string a, string b)
        {
            var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
        }

        private static void parseSettingPair(string raw, Dictionary<string, string> target)
        {
            int eq = raw.IndexOf('=');
            if (eq <= 0 || eq == raw.Length - 1)
                throw new ArgumentException($"Invalid setting '{raw}'. Expected Key=Value.");

            target[raw[..eq].Trim()] = raw[(eq + 1)..].Trim();
        }

        private static int runCommand(string[] args)
        {
            ensureReleaseBuild();
            var cfg = parseArgs(args, ParseMode.Run);
            string selfBinary = Environment.ProcessPath != null &&
                                !Path.GetFileNameWithoutExtension(Environment.ProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? Environment.ProcessPath
                : Assembly.GetExecutingAssembly().Location;

            var buildInfo = collectBuildInfo();
            var rounds = new List<RoundResult>(cfg.Rounds);

            for (int r = 0; r < cfg.Rounds; r++)
            {
                var sceneResults = new List<SceneResult>(cfg.Scenes.Count);
                foreach (string scene in cfg.Scenes)
                    sceneResults.Add(invokeWorker(selfBinary, cfg, scene, cfg.Label, r + 1, cfg.Renderer, cfg.Skin, cfg.ExecutionMode, cfg.Settings));

                rounds.Add(new RoundResult
                {
                    RoundIndex = r,
                    Scenes = sceneResults,
                });
            }

            var suite = buildSuiteResult(cfg.Label, buildInfo, cfg, cfg.Skin, cfg.Settings, rounds);
            string json = JsonSchema.Serialize(suite);

            if (!string.IsNullOrWhiteSpace(cfg.OutPath))
            {
                string outFull = Path.GetFullPath(cfg.OutPath);
                Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
                File.WriteAllText(outFull, json);
                Console.Error.WriteLine($"Wrote report: {outFull}");
            }
            else
            {
                Console.WriteLine(json);
            }

            bool allValid = rounds.SelectMany(r => r.Scenes).All(s => s.Valid);
            return allValid ? 0 : 2;
        }

        private static int abCommand(string[] args)
        {
            ensureReleaseBuild();
            var cfg = parseArgs(args, ParseMode.Ab);

            if (string.IsNullOrWhiteSpace(cfg.BinaryA) || string.IsNullOrWhiteSpace(cfg.BinaryB))
                throw new ArgumentException("ab requires both --a <path> and --b <path>.");

            var buildA = queryChildBuildInfo(cfg.BinaryA);
            var buildB = queryChildBuildInfo(cfg.BinaryB);

            Dictionary<string, string> mergeSettings(Dictionary<string, string> overrides)
            {
                var merged = new Dictionary<string, string>(cfg.Settings, StringComparer.Ordinal);
                foreach (var (key, value) in overrides)
                    merged[key] = value;
                return merged;
            }

            var mergedSettingsA = mergeSettings(cfg.SettingsA);
            var mergedSettingsB = mergeSettings(cfg.SettingsB);
            string rendererA = cfg.RendererA ?? cfg.Renderer;
            string rendererB = cfg.RendererB ?? cfg.Renderer;
            string skinA = cfg.SkinA ?? cfg.Skin;
            string skinB = cfg.SkinB ?? cfg.Skin;
            string execA = cfg.ExecModeA ?? cfg.ExecutionMode;
            string execB = cfg.ExecModeB ?? cfg.ExecutionMode;

            var roundsA = new List<RoundResult>(cfg.Rounds);
            var roundsB = new List<RoundResult>(cfg.Rounds);

            for (int r = 0; r < cfg.Rounds; r++)
            {
                var scenesA = new List<SceneResult>(cfg.Scenes.Count);
                var scenesB = new List<SceneResult>(cfg.Scenes.Count);

                foreach (string scene in cfg.Scenes)
                {
                    void runA() => scenesA.Add(invokeWorker(cfg.BinaryA, cfg, scene, cfg.LabelA, r + 1, rendererA, skinA, execA, mergedSettingsA));
                    void runB() => scenesB.Add(invokeWorker(cfg.BinaryB, cfg, scene, cfg.LabelB, r + 1, rendererB, skinB, execB, mergedSettingsB));

                    // Alternate the first build each round to reduce thermal bias.
                    if (r % 2 == 0)
                    {
                        runA();
                        runB();
                    }
                    else
                    {
                        runB();
                        runA();
                    }
                }

                roundsA.Add(new RoundResult { RoundIndex = r, Scenes = scenesA });
                roundsB.Add(new RoundResult { RoundIndex = r, Scenes = scenesB });
            }

            var suiteA = buildSuiteResult(cfg.LabelA, buildA, cfg, skinA, mergedSettingsA, roundsA);
            var suiteB = buildSuiteResult(cfg.LabelB, buildB, cfg, skinB, mergedSettingsB, roundsB);

            // Keep both reports if comparison fails.
            if (!string.IsNullOrWhiteSpace(cfg.OutDir))
            {
                Directory.CreateDirectory(cfg.OutDir);
                File.WriteAllText(Path.Combine(cfg.OutDir, "baseline.json"), JsonSchema.Serialize(suiteA));
                File.WriteAllText(Path.Combine(cfg.OutDir, "candidate.json"), JsonSchema.Serialize(suiteB));
                Console.Error.WriteLine($"Wrote raw A/B reports to: {cfg.OutDir}");
            }

            string markdown = ReportComparator.Compare(suiteA, suiteB, cfg.AllowMismatch);

            if (!string.IsNullOrWhiteSpace(cfg.OutDir))
                File.WriteAllText(Path.Combine(cfg.OutDir, "comparison.md"), markdown);

            Console.WriteLine(markdown);

            bool allValid = roundsA.Concat(roundsB).SelectMany(r => r.Scenes).All(s => s.Valid);
            return allValid ? 0 : 2;
        }

        private static int compareCommand(string[] args)
        {
            bool allowMismatch = false;
            var positional = new List<string>();

            foreach (string arg in args)
            {
                if (arg == "--allow-mismatch")
                    allowMismatch = true;
                else
                    positional.Add(arg);
            }

            if (positional.Count != 2)
                throw new ArgumentException("compare requires exactly two JSON report paths: compare <baseline.json> <candidate.json> [--allow-mismatch]");

            var baseline = JsonSchema.Deserialize<BenchmarkSuiteResult>(File.ReadAllText(positional[0]));
            var candidate = JsonSchema.Deserialize<BenchmarkSuiteResult>(File.ReadAllText(positional[1]));

            Console.WriteLine(ReportComparator.Compare(baseline, candidate, allowMismatch));
            return 0;
        }

        private static BenchmarkSuiteResult buildSuiteResult(
            string label,
            BuildInfo buildInfo,
            CliConfig cfg,
            string skin,
            Dictionary<string, string> settings,
            List<RoundResult> rounds)
        {
            var allScenes = rounds.SelectMany(r => r.Scenes).ToList();
            var validScenes = allScenes.Where(s => s.Valid).ToList();
            var referenceEnv = (validScenes.FirstOrDefault() ?? allScenes[0]).Environment;

            foreach (var s in validScenes)
            {
                var env = s.Environment;
                if (env.WindowWidth != referenceEnv.WindowWidth ||
                    env.WindowHeight != referenceEnv.WindowHeight ||
                    !string.Equals(env.RendererActual, referenceEnv.RendererActual, StringComparison.Ordinal) ||
                    !string.Equals(env.ExecutionModeActual, referenceEnv.ExecutionModeActual, StringComparison.Ordinal) ||
                    !string.Equals(env.FrameSyncActual, referenceEnv.FrameSyncActual, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Inconsistent runtime environment across valid rounds in '{label}' (scene '{s.Scene}'): " +
                        $"expected {referenceEnv.WindowWidth}x{referenceEnv.WindowHeight}/{referenceEnv.RendererActual}/{referenceEnv.ExecutionModeActual}/{referenceEnv.FrameSyncActual}, " +
                        $"got {env.WindowWidth}x{env.WindowHeight}/{env.RendererActual}/{env.ExecutionModeActual}/{env.FrameSyncActual}.");
                }
            }

            return new BenchmarkSuiteResult
            {
                SchemaVersion = JsonSchema.CURRENT_SCHEMA_VERSION,
                Label = label,
                TimestampUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                Build = buildInfo,
                Environment = referenceEnv,
                Config = new RunConfig
                {
                    Scenes = new List<string>(cfg.Scenes),
                    Skin = skin,
                    WarmupSeconds = cfg.WarmupSeconds,
                    DurationSeconds = cfg.DurationSeconds,
                    Rounds = cfg.Rounds,
                    MapPath = cfg.MapPath,
                    Difficulty = cfg.Difficulty,
                    StartMs = cfg.StartMs,
                    Settings = new Dictionary<string, string>(settings, StringComparer.Ordinal),
                },
                Rounds = rounds,
                Summary = SuiteAggregator.ComputeSummary(rounds),
            };
        }

        private static void printSceneProgress(string label, int roundNum, SceneResult res)
        {
            var steady = res.Phases.FirstOrDefault(p => p.Name == "steady") ?? res.Phases.LastOrDefault();
            if (steady != null)
            {
                string suffix = res.Valid ? string.Empty : $" reason=\"{res.InvalidReason}\"";
                Console.Error.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  [{label}] r{roundNum} {res.Scene}: valid={res.Valid} upd={steady.Update.MeanFps:F1}fps draw={steady.Draw.MeanFps:F1}fps p99={steady.Draw.P99Ms:F2}ms alloc={steady.GcAllocatedBytes / (1024.0 * 1024.0):F1}MB{suffix}"));
            }
        }

        private static BuildInfo queryChildBuildInfo(string binaryPath)
        {
            var (stdout, stderr, exitCode) = runChildProcess(binaryPath, new[] { "__buildinfo" }, surface: null, timeoutSeconds: 30);
            if (exitCode != 0)
                throw new InvalidOperationException($"Failed to query build info from '{binaryPath}' (exit {exitCode}): {stderr}");

            return JsonSchema.Deserialize<BuildInfo>(stdout);
        }

        private static SceneResult invokeWorker(
            string binaryPath,
            CliConfig cfg,
            string scene,
            string label,
            int round,
            string renderer,
            string skin,
            string execMode,
            Dictionary<string, string> settings)
        {
            Console.Error.WriteLine($"[{label}] round {round}/{cfg.Rounds} scene={scene}...");
            string runId = Guid.NewGuid().ToString("N")[..12];
            string runDir = Path.Combine(Path.GetTempPath(), "lazer-bench-runs", $"lazer-bench-{runId}");
            string tempOut = Path.Combine(Path.GetTempPath(), $"lazer-bench-worker-{runId}.json");

            try
            {
                var workerArgs = new List<string>
                {
                    "__worker",
                    "--scene", scene,
                    "--skin", skin,
                    "--renderer", renderer,
                    "--surface", cfg.Surface,
                    "--execution-mode", execMode,
                    "--size", $"{cfg.Width}x{cfg.Height}",
                    "--warmup", cfg.WarmupSeconds.ToString(CultureInfo.InvariantCulture),
                    "--duration", cfg.DurationSeconds.ToString(CultureInfo.InvariantCulture),
                    "--worker-out", tempOut,
                    "--run-id", runId,
                    "--run-dir", runDir,
                };

                if (cfg.Vsync)
                    workerArgs.Add("--vsync");
                if (cfg.AllowUnfocused)
                    workerArgs.Add("--allow-unfocused");
                if (!string.IsNullOrWhiteSpace(cfg.MapPath))
                {
                    workerArgs.Add("--map");
                    workerArgs.Add(cfg.MapPath);
                }
                if (!string.IsNullOrWhiteSpace(cfg.Difficulty))
                {
                    workerArgs.Add("--difficulty");
                    workerArgs.Add(cfg.Difficulty);
                }
                if (cfg.StartMs.HasValue)
                {
                    workerArgs.Add("--start");
                    workerArgs.Add(cfg.StartMs.Value.ToString(CultureInfo.InvariantCulture));
                }

                foreach (var kv in settings)
                {
                    workerArgs.Add("--set");
                    workerArgs.Add($"{kv.Key}={kv.Value}");
                }

                int timeoutSec = Math.Max(90, (int)Math.Ceiling((cfg.WarmupSeconds + cfg.DurationSeconds) * 4.0 + 60.0));
                var (_, stderr, exitCode) = runChildProcess(binaryPath, workerArgs, cfg.Surface, timeoutSec);

                if (exitCode != 0)
                    throw new InvalidOperationException($"Worker for scene '{scene}' failed (exit {exitCode}):\n{stderr}");

                if (!File.Exists(tempOut))
                    throw new InvalidOperationException($"Worker for scene '{scene}' exited cleanly without writing '{tempOut}'.");

                var result = JsonSchema.Deserialize<SceneResult>(File.ReadAllText(tempOut));
                printSceneProgress(label, round, result);
                return result;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempOut))
                        File.Delete(tempOut);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Warning: failed to delete temporary worker report '{tempOut}': {ex.Message}");
                }

                // Clean up in the parent too in case the worker timed out and was killed before its finally block ran.
                SafeDeleteRunDirectory(runDir, runId);
                cleanupPlatformCacheDirectories(runId);
            }
        }

        private static (string Stdout, string Stderr, int ExitCode) runChildProcess(
            string binaryPath,
            IEnumerable<string> arguments,
            string? surface,
            int timeoutSeconds)
        {
            var psi = new ProcessStartInfo
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            if (binaryPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = Environment.ProcessPath != null &&
                               Path.GetFileNameWithoutExtension(Environment.ProcessPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                    ? Environment.ProcessPath
                    : "dotnet";
                psi.ArgumentList.Add("exec");
                psi.ArgumentList.Add(binaryPath);
            }
            else
            {
                psi.FileName = binaryPath;
            }

            foreach (string a in arguments)
                psi.ArgumentList.Add(a);

            if (surface != null && !string.Equals(surface, "Automatic", StringComparison.OrdinalIgnoreCase))
                psi.Environment["OSU_GRAPHICS_SURFACE"] = surface;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start child process '{binaryPath}'.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutSeconds * 1000))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    throw new TimeoutException($"Child process '{binaryPath}' timed out and could not be stopped: {ex.Message}", ex);
                }

                throw new TimeoutException($"Child process '{binaryPath}' timed out after {timeoutSeconds}s.");
            }

            return (stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult(), proc.ExitCode);
        }

        private static int workerCommand(string[] args)
        {
            ensureReleaseBuild();

            var cfg = parseArgs(args, ParseMode.Worker);
            string workerOut = cfg.WorkerOut!;

            // Guard against DesktopGameHost silently switching to portable mode if framework.ini sits beside the binary.
            string startupIni = Path.Combine(RuntimeInfo.StartupDirectory, "framework.ini");
            if (File.Exists(startupIni))
            {
                throw new InvalidOperationException(
                    $"Refusing to run: '{startupIni}' exists in startup directory and would force portable mode.");
            }

            string runId = string.IsNullOrWhiteSpace(cfg.RunId) ? Guid.NewGuid().ToString("N")[..12] : cfg.RunId;
            string runDir = string.IsNullOrWhiteSpace(cfg.RunDir)
                ? Path.Combine(Path.GetTempPath(), "lazer-bench-runs", $"lazer-bench-{runId}")
                : cfg.RunDir;

            if (!IsSafeRunDirectory(runDir, runId))
                throw new ArgumentException($"Unsafe --run-dir '{runDir}' for run id '{runId}'.");

            Directory.CreateDirectory(runDir);

            string? cacheRootToClean = null;
            string originalCwd = Environment.CurrentDirectory;

            try
            {
                // Pre-create an empty online.db so LocalCachedBeatmapMetadataSource skips its 32 MB assets.ppy.sh download.
                File.WriteAllBytes(Path.Combine(runDir, "online.db"), Array.Empty<byte>());

                seedIniFiles(runDir, cfg);

                Environment.CurrentDirectory = runDir;
                if (OperatingSystem.IsLinux())
                    Environment.SetEnvironmentVariable("XDG_DATA_HOME", runDir);

                SceneResult result;
                using (var host = Host.GetSuitableDesktopHost($"lazer-bench-{runId}", new HostOptions
                {
                    PortableInstallation = false,
                    IPCPipeName = null,
                }))
                using (var game = new BenchGame(cfg, runDir, runId))
                {
                    // Must be set before host.Run so updateFrameSyncMode does not clamp Unlimited to 1000 Hz.
                    host.AllowBenchmarkUnlimitedFrames = !cfg.Vsync;
                    host.Run(game);
                    cacheRootToClean = Path.GetDirectoryName(Path.GetFullPath(host.CacheStorage.GetFullPath(string.Empty)));
                    result = game.BuildResult();
                }

                string outFull = Path.GetFullPath(workerOut);
                string? outParent = Path.GetDirectoryName(outFull);
                if (!string.IsNullOrEmpty(outParent))
                    Directory.CreateDirectory(outParent);
                File.WriteAllText(outFull, JsonSchema.Serialize(result));
                return 0;
            }
            finally
            {
                Environment.CurrentDirectory = originalCwd;
                SafeDeleteRunDirectory(runDir, runId);
                if (cacheRootToClean != null)
                    SafeDeleteRunDirectory(cacheRootToClean, runId);
            }
        }

        private static void seedIniFiles(string runDir, CliConfig cfg)
        {
            var fwLines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["WindowMode"] = "Windowed",
                ["WindowedSize"] = $"{cfg.Width}x{cfg.Height}",
                ["FrameSync"] = cfg.Vsync ? "VSync" : "Unlimited",
                ["ExecutionMode"] = cfg.ExecutionMode,
                ["Renderer"] = cfg.Renderer,
                ["ConfineMouseMode"] = "Never",
                ["AudioDevice"] = string.Empty,
                ["VolumeUniversal"] = "0",
            };

            var gameLines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ShowStoryboard"] = "0",
            };

            foreach (var (key, value) in cfg.Settings)
            {
                if (Enum.TryParse<FrameworkSetting>(key, ignoreCase: true, out var fwKey))
                {
                    fwLines[fwKey.ToString()] = value;
                }
                else if (Enum.TryParse<OsuSetting>(key, ignoreCase: true, out var osuKey))
                {
                    string canonical = osuKey.ToString();
                    // BenchGame applies the master toggle before individual overrides.
                    if (!canonical.StartsWith("PerformanceExperiment", StringComparison.Ordinal))
                        gameLines[canonical] = value;
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Unknown setting '{key}' for this build (neither OsuSetting nor FrameworkSetting contains '{key}').");
                }
            }

            File.WriteAllLines(
                Path.Combine(runDir, "framework.ini"),
                fwLines.Select(kv => $"{kv.Key} = {kv.Value}"));

            File.WriteAllLines(
                Path.Combine(runDir, "game.ini"),
                gameLines.Select(kv => $"{kv.Key} = {kv.Value}"));
        }

        internal static bool IsSafeRunDirectory(string directoryPath, string runId)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !isValidRunId(runId))
                return false;

            string full = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string expectedName = $"lazer-bench-{runId}";

            if (!string.Equals(Path.GetFileName(full), expectedName, StringComparison.Ordinal))
                return false;

            string? parent = Path.GetDirectoryName(full);
            if (string.IsNullOrWhiteSpace(parent))
                return false;

            string normalizedParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string allowedParent in getAllowedRunParents(runId))
            {
                if (pathsEqual(normalizedParent, allowedParent))
                    return true;
            }

            return false;
        }

        private static bool isValidRunId(string runId)
        {
            if (string.IsNullOrEmpty(runId) || runId.Length < 8 || runId.Length > 32)
                return false;

            foreach (char c in runId)
            {
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex)
                    return false;
            }

            return true;
        }

        private static IEnumerable<string> getAllowedRunParents(string runId)
        {
            string tempRuns = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "lazer-bench-runs"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            yield return tempRuns;

            // On Linux with XDG_DATA_HOME=<runDir>, DesktopGameHost places its cache at <runDir>/lazer-bench-<runId>/cache.
            yield return Path.Combine(tempRuns, $"lazer-bench-{runId}");

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                yield return Path.GetFullPath(appData).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
                yield return Path.GetFullPath(localAppData).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (OperatingSystem.IsMacOS())
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                    yield return Path.GetFullPath(Path.Combine(userProfile, "Library", "Application Support"));
            }
        }

        private static void cleanupPlatformCacheDirectories(string runId)
        {
            if (OperatingSystem.IsLinux())
                return;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
                SafeDeleteRunDirectory(Path.Combine(appData, $"lazer-bench-{runId}"), runId);

            if (OperatingSystem.IsMacOS())
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                    SafeDeleteRunDirectory(Path.Combine(userProfile, "Library", "Application Support", $"lazer-bench-{runId}"), runId);
            }
        }

        internal static bool SafeDeleteRunDirectory(string directoryPath, string runId)
        {
            if (!IsSafeRunDirectory(directoryPath, runId))
                return false;

            string full = Path.GetFullPath(directoryPath);
            if (!Directory.Exists(full))
                return false;

            try
            {
                Directory.Delete(full, recursive: true);
                return true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Warning: failed to delete temporary run directory '{full}': {ex.Message}");
                return false;
            }
        }

        private static int selftestCommand()
        {
            long freq = 1_000_000;
            long[] ticks = new long[1001];
            for (int i = 1; i <= 1000; i++)
                ticks[i] = ticks[i - 1] + (i == 1000 ? 20_000 : 1_000);

            var metrics = FrameStatsCalculator.Compute(ticks, freq, bufferOverflowed: false);
            if (metrics.FrameCount != 1000 || metrics.P50Ms > metrics.P95Ms || metrics.P95Ms > metrics.P99Ms || metrics.P99Ms > metrics.MaxMs)
                throw new InvalidOperationException("Selftest failed: percentile ordering invariant violated.");
            if (!metrics.Low1PctFps.HasValue || !metrics.Low01PctFps.HasValue)
                throw new InvalidOperationException("Selftest failed: expected 1% and 0.1% lows for 1000 intervals.");

            foreach (string mode in WorkloadGenerator.BuiltInScenes.Where(WorkloadGenerator.IsGameplayScene))
            {
                var a = WorkloadGenerator.BuildBeatmap(mode, 20.0);
                var b = WorkloadGenerator.BuildBeatmap(mode, 20.0);
                if (a.Sha256 != b.Sha256 || a.ObjectCount <= 50)
                    throw new InvalidOperationException($"Selftest failed for procedural mode '{mode}'.");
            }

            byte[] wav = WorkloadGenerator.GenerateAudioWav(2.0);
            if (Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
                throw new InvalidOperationException("Selftest failed: invalid WAV header.");

            byte[] png = WorkloadGenerator.GenerateProceduralPng(32, 32, 1);
            if (png.Length < 40 || png[0] != 137 || png[1] != 80 || png[2] != 78 || png[3] != 71)
                throw new InvalidOperationException("Selftest failed: invalid PNG header.");

            if (IsSafeRunDirectory(Path.GetTempPath(), "abcdef123456"))
                throw new InvalidOperationException("Selftest failed: IsSafeRunDirectory accepted temp root.");
            if (IsSafeRunDirectory(Path.Combine(Path.GetTempPath(), "lazer-bench-runs", "prefix-lazer-bench-abcdef123456"), "abcdef123456"))
                throw new InvalidOperationException("Selftest failed: IsSafeRunDirectory accepted substring-only directory name.");
            if (!IsSafeRunDirectory(Path.Combine(Path.GetTempPath(), "lazer-bench-runs", "lazer-bench-abcdef123456"), "abcdef123456"))
                throw new InvalidOperationException("Selftest failed: IsSafeRunDirectory rejected valid temp run path.");

            Console.WriteLine("selftest: OK");
            return 0;
        }
    }
}
