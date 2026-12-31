// Copyright (c) 2026 lazer-but-fast contributors. Licensed under the MIT Licence.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using osu.Game.Beatmaps.Formats;
using osu.Game.IO;

namespace LazerBench.Tests
{
    [TestFixture]
    public class BenchTests
    {
        [Test]
        public void TestPercentileOrderingAndThresholds()
        {
            long freq = 1_000_000;
            long[] ticks = new long[1001];
            ticks[0] = 10_000;
            for (int i = 1; i <= 1000; i++)
            {
                long delta = i switch
                {
                    1000 => 25_000, // 25 ms
                    >= 995 => 10_000, // 10 ms
                    _ => 1_000, // 1 ms
                };
                ticks[i] = ticks[i - 1] + delta;
            }

            var metrics = FrameStatsCalculator.Compute(ticks, freq, bufferOverflowed: false);

            Assert.That(metrics.FrameCount, Is.EqualTo(1000));
            Assert.That(metrics.P50Ms, Is.EqualTo(1.0).Within(1e-6));
            Assert.That(metrics.P95Ms, Is.LessThanOrEqualTo(metrics.P99Ms));
            Assert.That(metrics.P99Ms, Is.LessThanOrEqualTo(metrics.P999Ms));
            Assert.That(metrics.P999Ms, Is.LessThanOrEqualTo(metrics.MaxMs));
            Assert.That(metrics.MaxMs, Is.EqualTo(25.0).Within(1e-6));
            Assert.That(metrics.Over8MsCount, Is.EqualTo(6));
            Assert.That(metrics.Over16MsCount, Is.EqualTo(1));
            Assert.That(metrics.Low1PctFps, Is.Not.Null);
            Assert.That(metrics.Low01PctFps, Is.Not.Null);
        }

        [Test]
        public void TestSmallSampleAndSingleTimestamp()
        {
            long freq = 1_000_000;

            var single = FrameStatsCalculator.Compute(new long[] { 10_000 }, freq, bufferOverflowed: false);
            Assert.That(single.FrameCount, Is.EqualTo(0));
            Assert.That(single.MeanFps, Is.EqualTo(0.0));

            long[] ticks = new long[201];
            for (int i = 0; i < ticks.Length; i++)
                ticks[i] = i * 2_000L;

            var mSmall = FrameStatsCalculator.Compute(ticks.AsSpan(0, 51), freq, bufferOverflowed: false);
            Assert.That(mSmall.Low1PctFps, Is.Null);
            Assert.That(mSmall.Low01PctFps, Is.Null);

            var mMed = FrameStatsCalculator.Compute(ticks, freq, bufferOverflowed: false);
            Assert.That(mMed.Low1PctFps, Is.EqualTo(500.0).Within(1e-6));
            Assert.That(mMed.Low01PctFps, Is.Null);
        }

        [Test]
        public void TestRepeatedAndNonMonotonicTimestamps()
        {
            long freq = 1_000_000;
            long[] repeated = { 100, 100, 100 };
            var m = FrameStatsCalculator.Compute(repeated, freq, bufferOverflowed: false);
            Assert.That(m.MeanFps, Is.EqualTo(0.0));
            Assert.That(m.Low1PctFps, Is.Null);

            long[] bad = { 100, 200, 150 };
            Assert.Throws<InvalidOperationException>(() => FrameStatsCalculator.Compute(bad, freq, bufferOverflowed: false));
        }

        [Test]
        public void TestProceduralBeatmapsDeterministicAndDecodable()
        {
            foreach (string mode in new[] { "osu", "taiko", "catch", "mania" })
            {
                var first = WorkloadGenerator.BuildBeatmap(mode, 25.0);
                var second = WorkloadGenerator.BuildBeatmap(mode, 25.0);

                Assert.That(first.Sha256, Is.EqualTo(second.Sha256));
                Assert.That(first.OsuText, Is.EqualTo(second.OsuText));
                Assert.That(first.OsuText, Does.Not.Contain("\r\n"));
                Assert.That(first.ObjectCount, Is.GreaterThan(80));

                using var ms = new MemoryStream(Encoding.UTF8.GetBytes(first.OsuText));
                using var reader = new LineBufferedReader(ms);
                var decoded = new LegacyBeatmapDecoder().Decode(reader);

                Assert.That(decoded.HitObjects.Count, Is.EqualTo(first.ObjectCount));
            }
        }

        [Test]
        public void TestProceduralWavAndPngFormat()
        {
            byte[] wav = WorkloadGenerator.GenerateAudioWav(1.5, 44100);
            Assert.That(Encoding.ASCII.GetString(wav, 0, 4), Is.EqualTo("RIFF"));
            Assert.That(Encoding.ASCII.GetString(wav, 8, 4), Is.EqualTo("WAVE"));
            int dataBytes = BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4));
            Assert.That(dataBytes, Is.EqualTo((int)Math.Ceiling(1.5 * 44100) * 4));
            Assert.That(wav.Length, Is.EqualTo(44 + dataBytes));

            byte[] png = WorkloadGenerator.GenerateProceduralPng(64, 64, 2);
            Assert.That(png[..8], Is.EqualTo(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
            Assert.That(Encoding.ASCII.GetString(png, 12, 4), Is.EqualTo("IHDR"));
            Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)), Is.EqualTo(64));
            Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)), Is.EqualTo(64));
        }

        [Test]
        public void TestJsonStrictDeserializationRejectsUnknownFields()
        {
            var sample = createSyntheticSuite("base", "hash-1", 1280, 720, 100.0);
            string json = JsonSchema.Serialize(sample);
            var roundTripped = JsonSchema.Deserialize<BenchmarkSuiteResult>(json);
            Assert.That(roundTripped.Label, Is.EqualTo("base"));

            string badJson = json.Insert(json.LastIndexOf('}'), ", \"unexpectedField\": 123");
            Assert.Throws<JsonException>(() => JsonSchema.Deserialize<BenchmarkSuiteResult>(badJson));
        }

        [Test]
        public void TestReportComparatorRejectsMismatchesAndSurfacesDifferences()
        {
            var a = createSyntheticSuite("base", "hash-1", 1280, 720, 0.0, runtime: ".NET 10.0.1");
            var b = createSyntheticSuite("cand", "hash-1", 1280, 720, 10.0, runtime: ".NET 11.0.0");

            string md = ReportComparator.Compare(a, b, allowMismatch: false);
            Assert.That(md, Does.Contain("n/a"));
            Assert.That(md, Does.Contain("runtime: .NET 10.0.1 vs .NET 11.0.0"));

            var same = ReportComparator.Compare(a, a, allowMismatch: false);
            Assert.That(same, Does.Contain("0.0%"));

            var wrongHash = createSyntheticSuite("cand", "hash-2", 1280, 720, 10.0);
            Assert.Throws<InvalidOperationException>(() => ReportComparator.Compare(a, wrongHash, allowMismatch: false));
            Assert.DoesNotThrow(() => ReportComparator.Compare(a, wrongHash, allowMismatch: true));

            var wrongSize = createSyntheticSuite("cand", "hash-1", 1920, 1080, 10.0);
            Assert.Throws<InvalidOperationException>(() => ReportComparator.Compare(a, wrongSize, allowMismatch: false));

            var allInvalid = createSyntheticSuite("cand", "hash-1", 1280, 720, 10.0, valid: false);
            Assert.Throws<InvalidOperationException>(() => ReportComparator.Compare(a, allInvalid, allowMismatch: false));
            string invalidMd = ReportComparator.Compare(a, allInvalid, allowMismatch: true);
            Assert.That(invalidMd, Does.Contain("(no valid rounds)"));
            Assert.That(invalidMd, Does.Contain("Window lost focus"));
        }

        [Test]
        public void TestSafeDeleteRunDirectoryGuard()
        {
            Assert.That(Program.IsSafeRunDirectory(Path.GetTempPath(), "deadbeef1234"), Is.False);
            Assert.That(Program.IsSafeRunDirectory(Path.Combine(Path.GetTempPath(), "lazer-bench-runs", "prefix-lazer-bench-deadbeef1234"), "deadbeef1234"), Is.False);
            Assert.That(Program.IsSafeRunDirectory(Path.Combine(Path.GetTempPath(), "lazer-bench-runs", "lazer-bench-nothex!!"), "nothex!!"), Is.False);

            string tempRoot = Path.Combine(Path.GetTempPath(), "lazer-bench-runs", "lazer-bench-deadbeef1234");
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(Path.Combine(tempRoot, "marker.txt"), "ok");

            Assert.That(Program.SafeDeleteRunDirectory(tempRoot, "000000000000"), Is.False);
            Assert.That(Directory.Exists(tempRoot), Is.True);

            Assert.That(Program.SafeDeleteRunDirectory(tempRoot, "deadbeef1234"), Is.True);
            Assert.That(Directory.Exists(tempRoot), Is.False);
        }

        private static BenchmarkSuiteResult createSyntheticSuite(
            string label,
            string sha,
            int width,
            int height,
            double fps,
            string runtime = ".NET 10",
            bool valid = true)
        {
            var env = new RunEnvironment
            {
                RendererRequested = "Automatic",
                RendererActual = "Vulkan",
                RendererInfo = "SdlGpu / Vulkan",
                SurfaceRequested = "Automatic",
                ExecutionModeRequested = "MultiThreaded",
                ExecutionModeActual = "MultiThreaded",
                FrameSyncActual = "Unlimited",
                Vsync = false,
                WindowWidth = width,
                WindowHeight = height,
                AppliedSettings = new Dictionary<string, string>(),
                ActivePerformanceFlags = new Dictionary<string, bool>(),
            };

            var fm = new FrameMetrics
            {
                FrameCount = 500,
                ElapsedMs = 5000,
                MeanFps = fps,
                MeanMs = fps > 0 ? 1000.0 / fps : 0,
                P50Ms = 1.0,
                P95Ms = 2.0,
                P99Ms = 4.0,
                P999Ms = 8.0,
                MaxMs = 10.0,
                Low1PctFps = 250.0,
                Over8MsCount = 1,
                Over16MsCount = 0,
                BufferOverflowed = false,
            };

            var phase = new PhaseMetrics
            {
                Name = "steady",
                DurationMs = 5000,
                Update = fm,
                Draw = fm,
                GcAllocatedBytes = 10 * 1024 * 1024,
                GcGen0 = 2,
                GcGen1 = 0,
                GcGen2 = 0,
                GcPauseMs = 0.5,
                ProcessCpuMs = 4000,
            };

            var scene = new SceneResult
            {
                Scene = "osu",
                WorkloadId = "procedural-osu-v1",
                WorkloadSha256 = sha,
                Valid = valid,
                InvalidReason = valid ? null : "Window lost focus during measurement.",
                Environment = env,
                Phases = new List<PhaseMetrics> { phase },
                Metadata = new Dictionary<string, string>(),
            };

            var rounds = new List<RoundResult>
            {
                new RoundResult { RoundIndex = 0, Scenes = new List<SceneResult> { scene } },
            };

            return new BenchmarkSuiteResult
            {
                SchemaVersion = JsonSchema.CURRENT_SCHEMA_VERSION,
                Label = label,
                TimestampUtc = "2026-01-01T00:00:00Z",
                Build = new BuildInfo
                {
                    Configuration = "Release",
                    OsuPath = "/tmp/osu",
                    OsuGitCommit = "abc1234",
                    FrameworkGitCommit = "def5678",
                    FrameworkAssemblyPath = "/tmp/osu.Framework.dll",
                    PatchedTogglesCompiled = true,
                    RuntimeVersion = runtime,
                    OsDescription = "Linux",
                    ProcessArchitecture = "X64",
                    CpuCount = 8,
                },
                Environment = env,
                Config = new RunConfig
                {
                    Scenes = new List<string> { "osu" },
                    Skin = "argon",
                    WarmupSeconds = 3,
                    DurationSeconds = 10,
                    Rounds = 1,
                    Settings = new Dictionary<string, string>(),
                },
                Rounds = rounds,
                Summary = SuiteAggregator.ComputeSummary(rounds),
            };
        }
    }
}
