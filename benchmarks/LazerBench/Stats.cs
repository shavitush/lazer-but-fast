// Copyright (c) 2026 lazer-but-fast contributors. Licensed under the MIT Licence.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LazerBench
{
    public static class JsonSchema
    {
        public const int CURRENT_SCHEMA_VERSION = 1;

        private static readonly JsonSerializerOptions serializerOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            NumberHandling = JsonNumberHandling.Strict,
        };

        public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, serializerOptions);

        public static T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, serializerOptions)
                ?? throw new JsonException($"Failed to deserialize {typeof(T).Name}: JSON was null.");
        }
    }

    public sealed class BenchmarkSuiteResult
    {
        public required int SchemaVersion { get; init; }
        public required string Label { get; init; }
        public required string TimestampUtc { get; init; }
        public required BuildInfo Build { get; init; }
        public required RunEnvironment Environment { get; init; }
        public required RunConfig Config { get; init; }
        public required List<RoundResult> Rounds { get; init; }
        public required List<SceneSummary> Summary { get; init; }
    }

    public sealed class BuildInfo
    {
        public required string Configuration { get; init; }
        public required string OsuPath { get; init; }
        public required string OsuGitCommit { get; init; }
        public required string FrameworkGitCommit { get; init; }
        public required string FrameworkAssemblyPath { get; init; }
        public required bool PatchedTogglesCompiled { get; init; }
        public required string RuntimeVersion { get; init; }
        public required string OsDescription { get; init; }
        public required string ProcessArchitecture { get; init; }
        public required int CpuCount { get; init; }
    }

    public sealed class RunEnvironment
    {
        public required string RendererRequested { get; init; }
        public required string RendererActual { get; init; }
        public required string RendererInfo { get; init; }
        public required string SurfaceRequested { get; init; }
        public required string ExecutionModeRequested { get; init; }
        public required string ExecutionModeActual { get; init; }
        public required string FrameSyncActual { get; init; }
        public required bool Vsync { get; init; }
        public required int WindowWidth { get; init; }
        public required int WindowHeight { get; init; }
        public required Dictionary<string, string> AppliedSettings { get; init; }
        public required Dictionary<string, bool> ActivePerformanceFlags { get; init; }
    }

    public sealed class RunConfig
    {
        public required List<string> Scenes { get; init; }
        public required string Skin { get; init; }
        public required double WarmupSeconds { get; init; }
        public required double DurationSeconds { get; init; }
        public required int Rounds { get; init; }
        public string? MapPath { get; init; }
        public string? Difficulty { get; init; }
        public double? StartMs { get; init; }
        public required Dictionary<string, string> Settings { get; init; }
    }

    public sealed class RoundResult
    {
        public required int RoundIndex { get; init; }
        public required List<SceneResult> Scenes { get; init; }
    }

    public sealed class SceneResult
    {
        public required string Scene { get; init; }
        public required string WorkloadId { get; init; }
        public required string WorkloadSha256 { get; init; }
        public required bool Valid { get; init; }
        public string? InvalidReason { get; init; }
        public required RunEnvironment Environment { get; init; }
        public required List<PhaseMetrics> Phases { get; init; }
        public required Dictionary<string, string> Metadata { get; init; }
    }

    public sealed class PhaseMetrics
    {
        public required string Name { get; init; }
        public required double DurationMs { get; init; }
        public required FrameMetrics Update { get; init; }
        public required FrameMetrics Draw { get; init; }
        public required long GcAllocatedBytes { get; init; }
        public required int GcGen0 { get; init; }
        public required int GcGen1 { get; init; }
        public required int GcGen2 { get; init; }
        public required double GcPauseMs { get; init; }
        public required double ProcessCpuMs { get; init; }
    }

    public sealed class FrameMetrics
    {
        public required int FrameCount { get; init; }
        public required double ElapsedMs { get; init; }
        public required double MeanFps { get; init; }
        public required double MeanMs { get; init; }
        public required double P50Ms { get; init; }
        public required double P95Ms { get; init; }
        public required double P99Ms { get; init; }
        public required double P999Ms { get; init; }
        public required double MaxMs { get; init; }
        public double? Low1PctFps { get; init; }
        public double? Low01PctFps { get; init; }
        public required int Over8MsCount { get; init; }
        public required int Over16MsCount { get; init; }
        public required bool BufferOverflowed { get; init; }
    }

    public sealed class SceneSummary
    {
        public required string Scene { get; init; }
        public required string WorkloadId { get; init; }
        public required string WorkloadSha256 { get; init; }
        public required int ValidRounds { get; init; }
        public required int TotalRounds { get; init; }
        public required List<string> InvalidReasons { get; init; }
        public required List<PhaseMetrics> Phases { get; init; }
    }

    public static class FrameStatsCalculator
    {
        public static FrameMetrics Compute(ReadOnlySpan<long> timestamps, long frequency, bool bufferOverflowed)
        {
            if (frequency <= 0)
                throw new ArgumentOutOfRangeException(nameof(frequency), "Timestamp frequency must be positive.");

            int count = timestamps.Length;

            if (count < 2)
            {
                return new FrameMetrics
                {
                    FrameCount = 0,
                    ElapsedMs = 0,
                    MeanFps = 0,
                    MeanMs = 0,
                    P50Ms = 0,
                    P95Ms = 0,
                    P99Ms = 0,
                    P999Ms = 0,
                    MaxMs = 0,
                    Over8MsCount = 0,
                    Over16MsCount = 0,
                    BufferOverflowed = bufferOverflowed,
                };
            }

            int intervalCount = count - 1;
            double[] deltasMs = new double[intervalCount];
            double ticksToMs = 1000.0 / frequency;
            int over8 = 0;
            int over16 = 0;

            for (int i = 0; i < intervalCount; i++)
            {
                long deltaTicks = timestamps[i + 1] - timestamps[i];

                if (deltaTicks < 0)
                {
                    throw new InvalidOperationException(
                        $"Non-monotonic timestamp detected at index {i + 1}: {timestamps[i + 1]} < {timestamps[i]}.");
                }

                double dtMs = deltaTicks * ticksToMs;
                deltasMs[i] = dtMs;

                if (dtMs > 8.0)
                    over8++;
                if (dtMs > 16.0)
                    over16++;
            }

            long totalTicks = timestamps[count - 1] - timestamps[0];
            double elapsedMs = totalTicks * ticksToMs;
            double meanFps = totalTicks > 0 ? intervalCount * (double)frequency / totalTicks : 0.0;
            double meanMs = elapsedMs / intervalCount;

            Array.Sort(deltasMs);

            double p99 = nearestRankPercentile(0.99);
            double p999 = nearestRankPercentile(0.999);

            double nearestRankPercentile(double percentile) => deltasMs[(int)Math.Ceiling(percentile * intervalCount) - 1];

            return new FrameMetrics
            {
                FrameCount = intervalCount,
                ElapsedMs = elapsedMs,
                MeanFps = meanFps,
                MeanMs = meanMs,
                P50Ms = nearestRankPercentile(0.50),
                P95Ms = nearestRankPercentile(0.95),
                P99Ms = p99,
                P999Ms = p999,
                MaxMs = deltasMs[^1],
                Low1PctFps = intervalCount >= 100 && p99 > 0 ? 1000.0 / p99 : null,
                Low01PctFps = intervalCount >= 1000 && p999 > 0 ? 1000.0 / p999 : null,
                Over8MsCount = over8,
                Over16MsCount = over16,
                BufferOverflowed = bufferOverflowed,
            };
        }
    }

    public static class SuiteAggregator
    {
        private static double median(IEnumerable<double> values)
        {
            double[] sorted = values.ToArray();
            Array.Sort(sorted);
            int mid = sorted.Length / 2;
            return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) * 0.5;
        }

        private static double? medianNullable(IEnumerable<double?> values)
        {
            var present = values.Where(v => v.HasValue).Select(v => v.GetValueOrDefault());
            return present.Any() ? median(present) : null;
        }

        public static List<SceneSummary> ComputeSummary(IReadOnlyList<RoundResult> rounds)
        {
            var summaries = new List<SceneSummary>();
            foreach (var allResults in rounds.SelectMany(r => r.Scenes).GroupBy(s => s.Scene))
            {
                string sceneName = allResults.Key;
                var validResults = allResults.Where(r => r.Valid).ToList();
                var reference = validResults.FirstOrDefault() ?? allResults.First();

                foreach (var r in allResults)
                {
                    if (!string.Equals(r.WorkloadSha256, reference.WorkloadSha256, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"Scene '{sceneName}' changed WorkloadSha256 across rounds: '{reference.WorkloadSha256}' vs '{r.WorkloadSha256}'.");
                    }
                }

                var invalidReasons = allResults
                    .Where(r => !r.Valid && !string.IsNullOrWhiteSpace(r.InvalidReason))
                    .Select(r => r.InvalidReason!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                var phaseNames = validResults.SelectMany(r => r.Phases).Select(p => p.Name).Distinct();
                var aggregatedPhases = new List<PhaseMetrics>();

                foreach (string phaseName in phaseNames)
                {
                    var matching = validResults
                        .Select(r => r.Phases.FirstOrDefault(p => p.Name == phaseName))
                        .OfType<PhaseMetrics>()
                        .ToList();

                    if (matching.Count != validResults.Count)
                        throw new InvalidOperationException($"Scene '{sceneName}' has inconsistent phase sets across valid rounds.");

                    aggregatedPhases.Add(new PhaseMetrics
                    {
                        Name = phaseName,
                        DurationMs = median(matching.Select(p => p.DurationMs)),
                        Update = aggregateFrames(matching.Select(p => p.Update).ToList()),
                        Draw = aggregateFrames(matching.Select(p => p.Draw).ToList()),
                        GcAllocatedBytes = (long)Math.Round(median(matching.Select(p => (double)p.GcAllocatedBytes))),
                        GcGen0 = (int)Math.Round(median(matching.Select(p => (double)p.GcGen0))),
                        GcGen1 = (int)Math.Round(median(matching.Select(p => (double)p.GcGen1))),
                        GcGen2 = (int)Math.Round(median(matching.Select(p => (double)p.GcGen2))),
                        GcPauseMs = median(matching.Select(p => p.GcPauseMs)),
                        ProcessCpuMs = median(matching.Select(p => p.ProcessCpuMs)),
                    });
                }

                summaries.Add(new SceneSummary
                {
                    Scene = sceneName,
                    WorkloadId = reference.WorkloadId,
                    WorkloadSha256 = reference.WorkloadSha256,
                    ValidRounds = validResults.Count,
                    TotalRounds = allResults.Count(),
                    InvalidReasons = invalidReasons,
                    Phases = aggregatedPhases,
                });
            }

            return summaries;
        }

        private static FrameMetrics aggregateFrames(List<FrameMetrics> items)
        {
            return new FrameMetrics
            {
                FrameCount = (int)Math.Round(median(items.Select(f => (double)f.FrameCount))),
                ElapsedMs = median(items.Select(f => f.ElapsedMs)),
                MeanFps = median(items.Select(f => f.MeanFps)),
                MeanMs = median(items.Select(f => f.MeanMs)),
                P50Ms = median(items.Select(f => f.P50Ms)),
                P95Ms = median(items.Select(f => f.P95Ms)),
                P99Ms = median(items.Select(f => f.P99Ms)),
                P999Ms = median(items.Select(f => f.P999Ms)),
                MaxMs = median(items.Select(f => f.MaxMs)),
                Low1PctFps = medianNullable(items.Select(f => f.Low1PctFps)),
                Low01PctFps = medianNullable(items.Select(f => f.Low01PctFps)),
                Over8MsCount = (int)Math.Round(median(items.Select(f => (double)f.Over8MsCount))),
                Over16MsCount = (int)Math.Round(median(items.Select(f => (double)f.Over16MsCount))),
                BufferOverflowed = items.Any(f => f.BufferOverflowed),
            };
        }
    }

    public static class ReportComparator
    {
        public static string Compare(BenchmarkSuiteResult baseline, BenchmarkSuiteResult candidate, bool allowMismatch)
        {
            var hardErrors = new List<string>();
            var differences = new List<string>();

            if (baseline.SchemaVersion != candidate.SchemaVersion)
                hardErrors.Add($"SchemaVersion mismatch: {baseline.SchemaVersion} vs {candidate.SchemaVersion}");

            if (baseline.Environment.WindowWidth != candidate.Environment.WindowWidth ||
                baseline.Environment.WindowHeight != candidate.Environment.WindowHeight)
            {
                hardErrors.Add(
                    $"Window size mismatch: {baseline.Environment.WindowWidth}x{baseline.Environment.WindowHeight} vs {candidate.Environment.WindowWidth}x{candidate.Environment.WindowHeight}");
            }

            if (Math.Abs(baseline.Config.WarmupSeconds - candidate.Config.WarmupSeconds) > 1e-6)
                hardErrors.Add($"WarmupSeconds mismatch: {baseline.Config.WarmupSeconds} vs {candidate.Config.WarmupSeconds}");

            if (Math.Abs(baseline.Config.DurationSeconds - candidate.Config.DurationSeconds) > 1e-6)
                hardErrors.Add($"DurationSeconds mismatch: {baseline.Config.DurationSeconds} vs {candidate.Config.DurationSeconds}");

            if (!string.Equals(baseline.Environment.FrameSyncActual, candidate.Environment.FrameSyncActual, StringComparison.Ordinal))
                differences.Add($"frameSync: {baseline.Environment.FrameSyncActual} vs {candidate.Environment.FrameSyncActual}");
            else if (baseline.Environment.Vsync != candidate.Environment.Vsync)
                differences.Add($"vsync: {baseline.Environment.Vsync} vs {candidate.Environment.Vsync}");

            if (!string.Equals(baseline.Config.Skin, candidate.Config.Skin, StringComparison.Ordinal))
                differences.Add($"skin: {baseline.Config.Skin} vs {candidate.Config.Skin}");
            if (!string.Equals(baseline.Environment.RendererActual, candidate.Environment.RendererActual, StringComparison.Ordinal))
                differences.Add($"renderer: {baseline.Environment.RendererActual} vs {candidate.Environment.RendererActual}");
            if (!string.Equals(baseline.Environment.ExecutionModeActual, candidate.Environment.ExecutionModeActual, StringComparison.Ordinal))
                differences.Add($"execution mode: {baseline.Environment.ExecutionModeActual} vs {candidate.Environment.ExecutionModeActual}");
            if (!string.Equals(baseline.Build.RuntimeVersion, candidate.Build.RuntimeVersion, StringComparison.Ordinal))
                differences.Add($"runtime: {baseline.Build.RuntimeVersion} vs {candidate.Build.RuntimeVersion}");
            if (!string.Equals(baseline.Build.OsDescription, candidate.Build.OsDescription, StringComparison.Ordinal))
                differences.Add($"OS: {baseline.Build.OsDescription} vs {candidate.Build.OsDescription}");

            var baselineFlags = baseline.Environment.ActivePerformanceFlags;
            var candidateFlags = candidate.Environment.ActivePerformanceFlags;
            int differingFlags = baselineFlags.Keys.Union(candidateFlags.Keys).Count(key =>
                !baselineFlags.TryGetValue(key, out bool previous) ||
                !candidateFlags.TryGetValue(key, out bool current) || previous != current);
            if (differingFlags > 0)
                differences.Add($"performance flags differ ({differingFlags})");

            var baseScenes = baseline.Summary.ToDictionary(s => s.Scene, StringComparer.Ordinal);
            var candScenes = candidate.Summary.ToDictionary(s => s.Scene, StringComparer.Ordinal);

            var commonScenes = baseline.Summary.Select(s => s.Scene).Where(candScenes.ContainsKey).ToList();

            if (commonScenes.Count == 0)
                hardErrors.Add("No overlapping scenes between baseline and candidate reports.");

            int comparablePhaseCount = 0;
            foreach (string scene in commonScenes)
            {
                var bs = baseScenes[scene];
                var cs = candScenes[scene];
                if (!string.Equals(bs.WorkloadSha256, cs.WorkloadSha256, StringComparison.Ordinal))
                    hardErrors.Add($"Scene '{scene}' WorkloadSha256 mismatch: {bs.WorkloadSha256} vs {cs.WorkloadSha256}");

                comparablePhaseCount += bs.Phases.Count(bp => cs.Phases.Any(cp => cp.Name == bp.Name));
            }

            if (commonScenes.Count > 0 && comparablePhaseCount == 0)
                hardErrors.Add("No valid matching phases exist between baseline and candidate reports.");

            if (hardErrors.Count > 0 && !allowMismatch)
            {
                throw new InvalidOperationException(
                    "Refusing to compare incompatible benchmark reports (pass --allow-mismatch to override):\n- " +
                    string.Join("\n- ", hardErrors));
            }

            var sb = new StringBuilder();
            sb.AppendLine($"### Benchmark comparison: {baseline.Label} vs {candidate.Label}");
            sb.AppendLine();
            sb.AppendLine($"- Baseline: `{baseline.Label}` (osu `{baseline.Build.OsuGitCommit}`, framework `{baseline.Build.FrameworkGitCommit}`, `{baseline.Environment.RendererInfo}`, `{baseline.Environment.ExecutionModeActual}`, skin `{baseline.Config.Skin}`)");
            sb.AppendLine($"- Candidate: `{candidate.Label}` (osu `{candidate.Build.OsuGitCommit}`, framework `{candidate.Build.FrameworkGitCommit}`, `{candidate.Environment.RendererInfo}`, `{candidate.Environment.ExecutionModeActual}`, skin `{candidate.Config.Skin}`)");
            sb.AppendLine($"- Window: `{baseline.Environment.WindowWidth}x{baseline.Environment.WindowHeight}`, frameSync `{baseline.Environment.FrameSyncActual}`, warmup `{baseline.Config.WarmupSeconds}s`, duration `{baseline.Config.DurationSeconds}s`, rounds `{baseline.Config.Rounds}` vs `{candidate.Config.Rounds}`");

            if (differences.Count > 0)
                sb.AppendLine($"- Differing parameters: {string.Join(", ", differences)}");

            if (hardErrors.Count > 0)
                sb.AppendLine($"- Overridden mismatches: {string.Join("; ", hardErrors)}");

            var invalidNotes = new List<string>();
            sb.AppendLine();
            sb.AppendLine("| Scene | Phase | Update | Draw | Draw p99 (ms) | Draw 1% low | Alloc (MB) | GC (0/1/2) | GC pause (ms) |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");

            foreach (string scene in commonScenes)
            {
                var bs = baseScenes[scene];
                var cs = candScenes[scene];

                bool partialValidity = bs.ValidRounds < bs.TotalRounds || cs.ValidRounds < cs.TotalRounds;
                string sceneLabel = partialValidity
                    ? $"{scene} ({bs.ValidRounds}/{bs.TotalRounds} vs {cs.ValidRounds}/{cs.TotalRounds} valid)"
                    : scene;

                if (bs.InvalidReasons.Count > 0)
                    invalidNotes.Add($"{baseline.Label}/{scene}: {string.Join("; ", bs.InvalidReasons)}");
                if (cs.InvalidReasons.Count > 0)
                    invalidNotes.Add($"{candidate.Label}/{scene}: {string.Join("; ", cs.InvalidReasons)}");

                if (bs.Phases.Count == 0 || cs.Phases.Count == 0)
                {
                    sb.AppendLine($"| {sceneLabel} | (no valid rounds) | n/a | n/a | n/a | n/a | n/a | n/a | n/a |");
                    continue;
                }

                foreach (var bp in bs.Phases)
                {
                    var cp = cs.Phases.FirstOrDefault(p => p.Name == bp.Name);
                    if (cp == null)
                    {
                        sb.AppendLine($"| {sceneLabel} | {bp.Name} (missing) | n/a | n/a | n/a | n/a | n/a | n/a | n/a |");
                        continue;
                    }

                    double baseAllocMb = bp.GcAllocatedBytes / (1024.0 * 1024.0);
                    double candAllocMb = cp.GcAllocatedBytes / (1024.0 * 1024.0);

                    sb.Append("| ").AppendJoin(" | ",
                        sceneLabel,
                        bp.Name,
                        formatPair(bp.Update.MeanFps, cp.Update.MeanFps, "F1"),
                        formatPair(bp.Draw.MeanFps, cp.Draw.MeanFps, "F1"),
                        formatPair(bp.Draw.P99Ms, cp.Draw.P99Ms, "F2"),
                        formatPair(bp.Draw.Low1PctFps, cp.Draw.Low1PctFps, "F1"),
                        formatPair(baseAllocMb, candAllocMb, "F1"),
                        $"{bp.GcGen0}/{bp.GcGen1}/{bp.GcGen2} -> {cp.GcGen0}/{cp.GcGen1}/{cp.GcGen2}",
                        formatPair(bp.GcPauseMs, cp.GcPauseMs, "F2")).AppendLine(" |");
                }
            }

            if (invalidNotes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Invalid round reasons:");
                foreach (string note in invalidNotes)
                    sb.AppendLine($"- {note}");
            }

            return sb.ToString();
        }

        private static string formatDeltaPercent(double baseline, double candidate)
        {
            if (Math.Abs(baseline) < 1e-12)
                return Math.Abs(candidate) < 1e-12 ? "0.0%" : "n/a";

            double pct = (candidate - baseline) / Math.Abs(baseline) * 100.0;
            string sign = pct >= 0 ? "+" : string.Empty;
            return string.Format(CultureInfo.InvariantCulture, "{0}{1:F1}%", sign, pct);
        }

        private static string formatPair(double? baseline, double? candidate, string format)
        {
            string before = baseline?.ToString(format, CultureInfo.InvariantCulture) ?? "n/a";
            string after = candidate?.ToString(format, CultureInfo.InvariantCulture) ?? "n/a";
            return baseline.HasValue && candidate.HasValue
                ? $"{before} -> {after} ({formatDeltaPercent(baseline.Value, candidate.Value)})"
                : $"{before} -> {after}";
        }
    }
}
