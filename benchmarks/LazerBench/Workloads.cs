// Copyright (c) 2026 lazer-but-fast contributors. Licensed under the MIT Licence.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Allocation;
using osu.Framework.Audio;
using osu.Framework.Audio.Track;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Shapes;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Graphics.Textures;
using osu.Framework.IO.Stores;
using osu.Framework.Testing.Input;
using osu.Framework.Timing;
using osu.Game.Beatmaps;
using osu.Game.Beatmaps.Formats;
using osu.Game.Database;
using osu.Game.IO;
using osu.Game.Overlays;
using osu.Game.Rulesets;
using osu.Game.Screens.Select;
using osu.Game.Storyboards;
using osu.Game.Storyboards.Drawables;
using osu.Game.Tests.Beatmaps;
using osuTK;
using osuTK.Graphics;
using osuTK.Input;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace LazerBench
{
    public readonly record struct GeneratedBeatmap(string OsuText, string WorkloadId, string Sha256, int ObjectCount);

    public static class WorkloadGenerator
    {
        public static readonly string[] BuiltInScenes =
        {
            "osu",
            "taiko",
            "catch",
            "mania",
            "ui-stress",
            "storyboard",
            "carousel",
        };

        public static bool IsGameplayScene(string scene) => scene is "osu" or "taiko" or "catch" or "mania" or "map";

        public static GeneratedBeatmap BuildBeatmap(string mode, double targetDurationSeconds)
        {
            int modeId = mode switch
            {
                "osu" => 0,
                "taiko" => 1,
                "catch" => 2,
                "mania" => 3,
                _ => throw new ArgumentException($"Unsupported gameplay mode '{mode}'.", nameof(mode)),
            };

            int endMs = Math.Max(15000, (int)Math.Ceiling(targetDurationSeconds * 1000.0));
            var sb = new StringBuilder(64 * 1024);
            var ic = CultureInfo.InvariantCulture;

            sb.Append("osu file format v14\n\n");
            sb.Append("[General]\n");
            sb.Append("AudioFilename: audio.wav\n");
            sb.Append("AudioLeadIn: 0\n");
            sb.Append("PreviewTime: 0\n");
            sb.Append("Countdown: 0\n");
            sb.Append("SampleSet: Normal\n");
            sb.Append("StackLeniency: 0.7\n");
            sb.Append(string.Create(ic, $"Mode: {modeId}\n"));
            sb.Append("LetterboxInBreaks: 0\n");
            sb.Append("WidescreenStoryboard: 1\n\n");
            sb.Append("[Metadata]\n");
            sb.Append($"Title:LazerBench Synthetic {mode}\n");
            sb.Append($"TitleUnicode:LazerBench Synthetic {mode}\n");
            sb.Append("Artist:LazerBench Procedural\n");
            sb.Append("ArtistUnicode:LazerBench Procedural\n");
            sb.Append("Creator:LazerBench\n");
            sb.Append(string.Create(ic, $"Version:Bench-{mode}-{endMs}ms\n"));
            sb.Append("Source:Procedural\n");
            sb.Append("Tags:benchmark synthetic procedural\n\n");
            sb.Append("[Difficulty]\n");
            sb.Append("HPDrainRate:5\n");
            sb.Append(mode == "mania" ? "CircleSize:7\n" : "CircleSize:4\n");
            sb.Append("OverallDifficulty:7\n");
            sb.Append("ApproachRate:9\n");
            sb.Append("SliderMultiplier:1.8\n");
            sb.Append("SliderTickRate:1\n\n");
            sb.Append("[Events]\n\n");
            sb.Append("[TimingPoints]\n");
            sb.Append("0,333.333333333333,4,1,0,60,1,0\n\n");
            sb.Append("[HitObjects]\n");

            int objectCount = modeId switch
            {
                0 => appendOsuObjects(sb, endMs),
                1 => appendTaikoObjects(sb, endMs),
                2 => appendCatchObjects(sb, endMs),
                3 => appendManiaObjects(sb, endMs),
                _ => 0,
            };

            string text = sb.ToString();
            string sha = ComputeSha256Hex(Encoding.UTF8.GetBytes(text));
            string workloadId = $"procedural-{mode}-v1-{endMs}ms";
            return new GeneratedBeatmap(text, workloadId, sha, objectCount);
        }

        private static int appendOsuObjects(StringBuilder sb, int endMs)
        {
            var ic = CultureInfo.InvariantCulture;
            var rng = new Random(0x50535501);
            int count = 0;
            int t = 1200;

            while (t < endMs)
            {
                int pattern = count % 16;

                if (pattern < 8)
                {
                    double angle = count * 0.42;
                    int x = (int)Math.Round(256 + Math.Cos(angle) * 145);
                    int y = (int)Math.Round(192 + Math.Sin(angle) * 110);
                    int type = pattern == 0 ? 5 : 1;
                    sb.Append(string.Create(ic, $"{x},{y},{t},{type},0,0:0:0:0:\n"));
                    t += 83;
                }
                else if (pattern is 8 or 10 or 12)
                {
                    int x0 = rng.Next(72, 220);
                    int y0 = rng.Next(64, 320);
                    int x1 = x0 + rng.Next(70, 140);
                    int y1 = Math.Clamp(y0 + rng.Next(-110, 110), 64, 320);
                    int x2 = Math.Clamp(x1 + rng.Next(40, 120), 64, 464);
                    int y2 = Math.Clamp(y1 + rng.Next(-90, 90), 64, 320);
                    int repeats = pattern == 10 ? 3 : 2;
                    sb.Append(string.Create(ic, $"{x0},{y0},{t},2,0,B|{x1}:{y1}|{x2}:{y2},{repeats},180\n"));
                    t += repeats * 240 + 80;
                }
                else
                {
                    int x = rng.Next(64, 448);
                    int y = rng.Next(64, 320);
                    sb.Append(string.Create(ic, $"{x},{y},{t},1,0,0:0:0:0:\n"));
                    t += 167;
                }

                count++;
            }

            return count;
        }

        private static int appendTaikoObjects(StringBuilder sb, int endMs)
        {
            var ic = CultureInfo.InvariantCulture;
            int count = 0;
            int t = 1200;

            while (t < endMs)
            {
                if (count % 32 == 30)
                {
                    sb.Append(string.Create(ic, $"256,192,{t},2,0,L|420:192,1,240\n"));
                    t += 500;
                }
                else
                {
                    int hitSound = (count % 4) switch
                    {
                        1 => 2,
                        3 => 8,
                        _ => 0,
                    };

                    if (count % 16 == 0)
                        hitSound |= 4;

                    sb.Append(string.Create(ic, $"256,192,{t},1,{hitSound},0:0:0:0:\n"));
                    t += 83;
                }

                count++;
            }

            return count;
        }

        private static int appendCatchObjects(StringBuilder sb, int endMs)
        {
            var ic = CultureInfo.InvariantCulture;
            int count = 0;
            int t = 1200;

            while (t < endMs)
            {
                double phase = count * 0.35;
                int x = (int)Math.Round(256 + Math.Sin(phase) * 190);

                if (count % 12 == 10)
                {
                    int x2 = 512 - x;
                    sb.Append(string.Create(ic, $"{x},192,{t},2,0,L|{x2}:192,1,200\n"));
                    t += 360;
                }
                else
                {
                    int type = count % 8 == 0 ? 5 : 1;
                    sb.Append(string.Create(ic, $"{x},192,{t},{type},0,0:0:0:0:\n"));
                    t += 111;
                }

                count++;
            }

            return count;
        }

        private static int appendManiaObjects(StringBuilder sb, int endMs)
        {
            var ic = CultureInfo.InvariantCulture;
            const int keys = 7;
            int count = 0;
            int step = 0;
            int t = 1200;

            while (t < endMs)
            {
                int colA = step % keys;
                int colB = (step * 3 + 2) % keys;

                int xA = (int)Math.Floor((colA + 0.5) * 512.0 / keys);
                if (step % 8 == 0)
                {
                    int holdEnd = Math.Min(endMs, t + 250);
                    sb.Append(string.Create(ic, $"{xA},192,{t},128,0,{holdEnd}:0:0:0:0:\n"));
                }
                else
                {
                    sb.Append(string.Create(ic, $"{xA},192,{t},1,0,0:0:0:0:\n"));
                }
                count++;

                if (step % 3 == 0 && colB != colA)
                {
                    int xB = (int)Math.Floor((colB + 0.5) * 512.0 / keys);
                    sb.Append(string.Create(ic, $"{xB},192,{t},1,0,0:0:0:0:\n"));
                    count++;
                }

                t += 83;
                step++;
            }

            return count;
        }

        public static byte[] GenerateAudioWav(double durationSeconds, int sampleRate = 44100)
        {
            const int channels = 2;
            const int bitsPerSample = 16;
            int sampleCount = Math.Max(sampleRate, (int)Math.Ceiling(durationSeconds * sampleRate));
            int blockAlign = channels * (bitsPerSample / 8);
            int dataBytes = sampleCount * blockAlign;
            byte[] wav = new byte[44 + dataBytes];

            Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4, 4), 36 + dataBytes);
            Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
            Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16, 4), 16);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20, 2), 1);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22, 2), channels);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24, 4), sampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28, 4), sampleRate * blockAlign);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32, 2), (short)blockAlign);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34, 2), bitsPerSample);
            Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40, 4), dataBytes);

            double phaseStep = 2.0 * Math.PI * 220.0 / sampleRate;
            int offset = 44;
            for (int i = 0; i < sampleCount; i++)
            {
                short sample = (short)(Math.Sin(i * phaseStep) * 800.0);
                BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(offset, 2), sample);
                BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(offset + 2, 2), sample);
                offset += 4;
            }

            return wav;
        }

        public static byte[] GenerateProceduralPng(int width, int height, int variant)
        {
            using var image = new Image<Rgba32>(width, height);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int dx = x - width / 2;
                    int dy = y - height / 2;
                    double dist = Math.Sqrt(dx * dx + dy * dy) / Math.Max(1.0, width * 0.5);
                    byte r = (byte)((x * 255 / Math.Max(1, width - 1) + variant * 67) & 0xFF);
                    byte g = (byte)((y * 255 / Math.Max(1, height - 1) + variant * 113) & 0xFF);
                    byte b = (byte)(((x ^ y) * 3 + variant * 179) & 0xFF);
                    byte a = (byte)(dist < 0.92 ? 235 : 96);
                    image[x, y] = new Rgba32(r, g, b, a);
                }
            }

            using var ms = new MemoryStream();
            image.SaveAsPng(ms);
            return ms.ToArray();
        }

        internal static string GenerateTextures(Dictionary<string, byte[]> assets, string prefix, int firstVariant, string description)
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hasher.AppendData(Encoding.UTF8.GetBytes(description));
            for (int i = 0; i < 4; i++)
            {
                byte[] png = GenerateProceduralPng(64, 64, firstVariant + i);
                assets[$"{prefix}_{i}.png"] = png;
                hasher.AppendData(png);
            }

            return Convert.ToHexStringLower(hasher.GetHashAndReset());
        }

        public static string ComputeSha256Hex(byte[] bytes)
            => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed class InMemoryByteResourceStore : IResourceStore<byte[]>
    {
        private readonly Dictionary<string, byte[]> files;

        public InMemoryByteResourceStore(Dictionary<string, byte[]> files)
        {
            this.files = new Dictionary<string, byte[]>(files, StringComparer.OrdinalIgnoreCase);
        }

        public byte[] Get(string name)
        {
            string normalized = name.Replace('\\', '/').TrimStart('/');
            return files.GetValueOrDefault(normalized)!;
        }

        public Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default)
            => Task.FromResult(Get(name));

        public Stream? GetStream(string name)
        {
            byte[]? data = Get(name);
            return data != null ? new MemoryStream(data, writable: false) : null;
        }

        public IEnumerable<string> GetAvailableResources() => files.Keys;

        public void Dispose()
        {
        }
    }

    public sealed class ProceduralWorkingBeatmap : TestWorkingBeatmap
    {
        private readonly ITrackStore trackStore;
        private readonly byte[] wavBytes;

        public ProceduralWorkingBeatmap(IBeatmap beatmap, byte[] wavBytes, AudioManager audioManager)
            : base(beatmap, storyboard: null, audioManager: audioManager)
        {
            this.wavBytes = wavBytes;
            var store = new InMemoryByteResourceStore(new Dictionary<string, byte[]>
            {
                ["audio.wav"] = wavBytes,
            });
            trackStore = audioManager.GetTrackStore(store);
        }

        public static ProceduralWorkingBeatmap Create(GeneratedBeatmap generated, double audioDurationSeconds, RulesetStore rulesets, AudioManager audioManager)
        {
            Beatmap decoded;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(generated.OsuText)))
            using (var reader = new LineBufferedReader(ms))
                decoded = new LegacyBeatmapDecoder().Decode(reader);

            var rulesetInfo = rulesets.GetRuleset(decoded.BeatmapInfo.Ruleset.OnlineID)
                ?? throw new InvalidOperationException($"Ruleset ID {decoded.BeatmapInfo.Ruleset.OnlineID} not found in RulesetStore.");
            decoded.BeatmapInfo.Ruleset = rulesetInfo;
            decoded.BeatmapInfo.Hash = generated.Sha256;
            decoded.BeatmapInfo.MD5Hash = generated.Sha256[..32];

            return new ProceduralWorkingBeatmap(decoded, WorkloadGenerator.GenerateAudioWav(audioDurationSeconds), audioManager);
        }

        public override Stream? GetStream(string storagePath)
            => string.Equals(storagePath, "audio.wav", StringComparison.OrdinalIgnoreCase)
                ? new MemoryStream(wavBytes, writable: false)
                : null;

        protected override Track GetBeatmapTrack() => trackStore.Get("audio.wav") ?? GetVirtualTrack();
    }

    public partial class UiStressScene : CompositeDrawable
    {
        private const int card_count = 240;
        private const int quad_count = 800;

        private readonly List<Box> spinningQuads = new List<Box>(quad_count);
        private readonly List<Container> cards = new List<Container>(card_count);
        private readonly Dictionary<string, byte[]> pngAssets = new Dictionary<string, byte[]>(4);
        private TextureStore? textureStore;
        private long startTicks;

        public string WorkloadId => "procedural-ui-stress-v1";
        public string WorkloadSha256 { get; }

        public UiStressScene()
        {
            RelativeSizeAxes = Axes.Both;

            WorkloadSha256 = WorkloadGenerator.GenerateTextures(pngAssets, "ui", 1,
                $"{WorkloadId}:cards={card_count}:quads={quad_count}:blur=12:seed=0x55495354");
        }

        [BackgroundDependencyLoader]
        private void load(osu.Framework.Platform.GameHost host)
        {
            textureStore = new TextureStore(
                host.Renderer,
                host.CreateTextureLoaderStore(new InMemoryByteResourceStore(pngAssets)),
                useAtlas: true);

            var bgQuads = new Container { RelativeSizeAxes = Axes.Both };
            var rng = new Random(0x55495354);

            for (int i = 0; i < quad_count; i++)
            {
                var box = new Box
                {
                    Size = new Vector2(18 + (i % 5) * 6, 18 + ((i * 3) % 5) * 6),
                    Position = new Vector2((float)(rng.NextDouble() * 1240), (float)(rng.NextDouble() * 680)),
                    Origin = Anchor.Centre,
                    Colour = new Color4(
                        0.2f + (i % 7) * 0.1f,
                        0.3f + ((i * 3) % 7) * 0.09f,
                        0.5f,
                        0.75f),
                };
                spinningQuads.Add(box);
                bgQuads.Add(box);
            }

            var blurredBackdrop = new BufferedContainer(cachedFrameBuffer: false)
            {
                RelativeSizeAxes = Axes.Both,
                BlurSigma = new Vector2(12, 12),
                RedrawOnScale = false,
                Child = bgQuads,
            };

            var cardLayer = new Container { RelativeSizeAxes = Axes.Both };

            for (int i = 0; i < card_count; i++)
            {
                int col = i % 12;
                int row = i / 12;
                var tex = textureStore.Get($"ui_{i % 4}.png");

                var card = new Container
                {
                    Size = new Vector2(96, 32),
                    Position = new Vector2(20 + col * 102, 20 + row * 34),
                    Masking = true,
                    CornerRadius = 6,
                    BorderThickness = 1.5f,
                    BorderColour = new Color4(0.8f, 0.85f, 0.95f, 0.5f),
                    Children = new Drawable[]
                    {
                        new Box
                        {
                            RelativeSizeAxes = Axes.Both,
                            Colour = new Color4(0.12f, 0.14f, 0.19f, 0.85f),
                        },
                        new Sprite
                        {
                            Texture = tex,
                            Size = new Vector2(24, 24),
                            Position = new Vector2(4, 4),
                        },
                        new SpriteText
                        {
                            Text = $"Card #{i:D3}",
                            Position = new Vector2(32, 8),
                            Colour = Color4.White,
                        },
                    },
                };

                cards.Add(card);
                cardLayer.Add(card);
            }

            InternalChildren = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = new Color4(0.05f, 0.06f, 0.09f, 1f) },
                blurredBackdrop,
                cardLayer,
            };

            startTicks = Stopwatch.GetTimestamp();
        }

        protected override void Update()
        {
            base.Update();
            float t = (float)((Stopwatch.GetTimestamp() - startTicks) / (double)Stopwatch.Frequency);

            for (int i = 0; i < spinningQuads.Count; i++)
                spinningQuads[i].Rotation = t * (45f + (i % 9) * 15f);

            for (int i = 0; i < cards.Count; i++)
            {
                int row = i / 12;
                float yBase = 20 + row * 34;
                cards[i].Y = yBase + MathF.Sin(t * 2.5f + i * 0.17f) * 8f;
            }
        }

        protected override void Dispose(bool isDisposing)
        {
            base.Dispose(isDisposing);
            textureStore?.Dispose();
        }
    }

    public partial class BenchDrawableStoryboard : DrawableStoryboard
    {
        private readonly Dictionary<string, byte[]> assets;

        public BenchDrawableStoryboard(Storyboard storyboard, Dictionary<string, byte[]> assets)
            : base(storyboard)
        {
            this.assets = assets;
        }

        protected override IResourceStore<byte[]> CreateResourceLookupStore() => new InMemoryByteResourceStore(assets);
    }

    public partial class StoryboardStressScene : CompositeDrawable
    {
        public const int SPRITE_COUNT = 20000;

        private readonly ManualClock storyClock = new ManualClock();
        private readonly double totalDurationMs;
        private readonly Dictionary<string, byte[]> assets = new Dictionary<string, byte[]>(4);
        private long startTicks;

        public string WorkloadId { get; }
        public string WorkloadSha256 { get; }

        public StoryboardStressScene(double totalDurationSeconds)
        {
            RelativeSizeAxes = Axes.Both;
            totalDurationMs = Math.Max(15000.0, totalDurationSeconds * 1000.0);
            WorkloadId = $"procedural-storyboard-v1-n{SPRITE_COUNT}-{(int)Math.Ceiling(totalDurationMs)}ms";

            WorkloadSha256 = WorkloadGenerator.GenerateTextures(assets, "sb", 10, $"{WorkloadId}:seed=0x53425354");
        }

        [BackgroundDependencyLoader]
        private void load()
        {
            var storyboard = new Storyboard();
            var bgLayer = storyboard.GetLayer("Background");
            var fgLayer = storyboard.GetLayer("Foreground");
            var rng = new Random(0x53425354);

            for (int i = 0; i < SPRITE_COUNT; i++)
            {
                string texName = $"sb_{i % 4}.png";
                float x0 = (float)(rng.NextDouble() * 854.0 - 107.0);
                float y0 = (float)(rng.NextDouble() * 480.0);
                float x1 = x0 + (float)((rng.NextDouble() - 0.5) * 160.0);
                float y1 = y0 + (float)((rng.NextDouble() - 0.5) * 120.0);

                double windowLen = 2500.0 + (i % 5) * 400.0;
                double start = (i / (double)SPRITE_COUNT) * (totalDurationMs - windowLen);
                double mid = start + windowLen * 0.5;
                double end = start + windowLen;

                var sprite = new StoryboardSprite(StoryboardElementSource.Beatmap, texName, Anchor.Centre, new Vector2(x0, y0));
                sprite.Commands.AddAlpha(Easing.None, start, mid, 0.05f, 0.75f);
                sprite.Commands.AddAlpha(Easing.None, mid, end, 0.75f, 0.05f);
                sprite.Commands.AddX(Easing.None, start, end, x0, x1);
                sprite.Commands.AddY(Easing.None, start, end, y0, y1);
                sprite.Commands.AddScale(Easing.None, start, end, 0.35f, 0.85f);
                sprite.Commands.AddRotation(Easing.None, start, end, 0f, (i % 2 == 0 ? 1f : -1f) * 3.14f);

                if (i % 2 == 0)
                    bgLayer.Add(sprite);
                else
                    fgLayer.Add(sprite);
            }

            var drawableStoryboard = new BenchDrawableStoryboard(storyboard, assets)
            {
                Clock = new FramedClock(storyClock),
            };

            InternalChildren = new Drawable[]
            {
                new Box { RelativeSizeAxes = Axes.Both, Colour = Color4.Black },
                drawableStoryboard,
            };

            startTicks = Stopwatch.GetTimestamp();
        }

        protected override void Update()
        {
            base.Update();
            double elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            storyClock.CurrentTime = elapsedMs % (totalDurationMs - 500.0);
        }
    }

    internal partial class BenchBeatmapStore : BeatmapStore
    {
        public readonly BindableList<BeatmapSetInfo> BeatmapSets = new BindableList<BeatmapSetInfo>();

        public override IBindableList<BeatmapSetInfo> GetBeatmapSets(CancellationToken? cancellationToken)
            => BeatmapSets.GetBoundCopy();
    }

    public partial class CarouselStressScene : CompositeDrawable
    {
        public const int BEATMAP_SET_COUNT = 2500;
        public const int DIFFS_PER_SET = 4;

        [Cached(typeof(BeatmapStore))]
        private readonly BenchBeatmapStore beatmapStore = new BenchBeatmapStore();

        [Cached]
        private readonly OverlayColourProvider colourProvider = new OverlayColourProvider(OverlayColourScheme.Aquamarine);

        private ManualInputManager inputManager = null!;
        private BeatmapCarousel carousel = null!;
        private RulesetInfo osuRuleset = null!;

        private bool rightButtonHeld;
        private long scrubStartTicks;
        private float minScrubYSeen = float.MaxValue;
        private float maxScrubYSeen = float.MinValue;

        public bool IsCarouselReady => carousel.DisplayableItems >= BEATMAP_SET_COUNT;
        public int DisplayableItems => carousel.DisplayableItems;
        public int PeakVisibleItems { get; private set; }
        public bool EverAbsoluteScrolled { get; private set; }
        public int ScrubSteps { get; private set; }
        public float ScrubSpanPixels => maxScrubYSeen >= minScrubYSeen ? maxScrubYSeen - minScrubYSeen : 0f;
        public string WorkloadId => $"procedural-carousel-v1-sets{BEATMAP_SET_COUNT}x{DIFFS_PER_SET}";
        public string WorkloadSha256 { get; }

        public CarouselStressScene()
        {
            RelativeSizeAxes = Axes.Both;
            WorkloadSha256 = WorkloadGenerator.ComputeSha256Hex(
                Encoding.UTF8.GetBytes($"{WorkloadId}:width=0.55:bleed=50:rate=2.2rad/s"));
        }

        public void ResetMeasurementCounters()
        {
            PeakVisibleItems = 0;
            EverAbsoluteScrolled = false;
            ScrubSteps = 0;
            minScrubYSeen = float.MaxValue;
            maxScrubYSeen = float.MinValue;
        }

        [BackgroundDependencyLoader]
        private void load(RulesetStore rulesets)
        {
            osuRuleset = rulesets.GetRuleset(0) ?? rulesets.AvailableRulesets.First();

            var sets = new List<BeatmapSetInfo>(BEATMAP_SET_COUNT);
            for (int s = 0; s < BEATMAP_SET_COUNT; s++)
            {
                var metadata = new BeatmapMetadata
                {
                    Title = $"Synthetic Beatmap Set {s:D4}",
                    TitleUnicode = $"Synthetic Beatmap Set {s:D4}",
                    Artist = $"Procedural Artist {s % 250:D3}",
                    ArtistUnicode = $"Procedural Artist {s % 250:D3}",
                    Author = new osu.Game.Models.RealmUser { Username = $"Mapper {s % 50:D2}" },
                    Tags = "benchmark carousel synthetic",
                };

                var set = new BeatmapSetInfo
                {
                    ID = new Guid(s + 1, 0x4C42, 0x4352, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01),
                    OnlineID = 100000 + s,
                    DateAdded = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(s),
                    Status = BeatmapOnlineStatus.Ranked,
                };

                for (int d = 0; d < DIFFS_PER_SET; d++)
                {
                    var beatmap = new BeatmapInfo(osuRuleset, new BeatmapDifficulty
                    {
                        DrainRate = 5,
                        CircleSize = 4,
                        OverallDifficulty = 6 + d * 0.8f,
                        ApproachRate = 7 + d * 0.7f,
                    }, metadata)
                    {
                        ID = new Guid(s + 1, (short)(d + 1), 0x4352, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02),
                        OnlineID = 2000000 + s * DIFFS_PER_SET + d,
                        DifficultyName = $"Diff {d + 1}",
                        StarRating = 2.0 + d * 1.4 + (s % 10) * 0.05,
                        Length = 90000 + (s % 120) * 1000,
                        BPM = 140 + (s % 60),
                        Hash = $"bench_{s:D4}_{d}",
                        MD5Hash = $"bench_{s:D4}_{d}",
                        BeatmapSet = set,
                        Status = BeatmapOnlineStatus.Ranked,
                    };
                    set.Beatmaps.Add(beatmap);
                }

                sets.Add(set);
            }

            beatmapStore.BeatmapSets.AddRange(sets);

            carousel = new BeatmapCarousel
            {
                RelativeSizeAxes = Axes.Both,
                Width = 0.55f,
                Anchor = Anchor.TopRight,
                Origin = Anchor.TopRight,
                BleedTop = 50,
                BleedBottom = 50,
                RequestSelection = grouped => carousel.CurrentGroupedBeatmap = grouped,
                RequestRecommendedSelection = grouped =>
                {
                    var first = grouped.FirstOrDefault();
                    if (first != null)
                        carousel.CurrentGroupedBeatmap = first;
                },
            };

            inputManager = new ManualInputManager
            {
                RelativeSizeAxes = Axes.Both,
                UseParentInput = false,
                Children = new Drawable[]
                {
                    new Box { RelativeSizeAxes = Axes.Both, Colour = new Color4(0.06f, 0.07f, 0.11f, 1f) },
                    carousel,
                },
            };

            InternalChild = inputManager;
        }

        protected override void LoadComplete()
        {
            base.LoadComplete();
            carousel.Filter(new FilterCriteria
            {
                Ruleset = osuRuleset,
                AllowConvertedBeatmaps = true,
            });
        }

        protected override void Update()
        {
            base.Update();

            if (!IsCarouselReady)
                return;

            var quad = ScreenSpaceDrawQuad;
            if (quad.Width <= 10 || quad.Height <= 10)
                return;

            if (scrubStartTicks == 0)
                scrubStartTicks = Stopwatch.GetTimestamp();

            double elapsedSec = (Stopwatch.GetTimestamp() - scrubStartTicks) / (double)Stopwatch.Frequency;
            float scrubX = quad.TopLeft.X + MathF.Max(12f, quad.Width * 0.1f);
            float minY = quad.TopLeft.Y + quad.Height * 0.05f;
            float maxY = quad.BottomLeft.Y - quad.Height * 0.05f;
            float normY = 0.5f + 0.48f * MathF.Sin((float)(elapsedSec * 2.2));
            float scrubY = minY + (maxY - minY) * normY;

            inputManager.MoveMouseTo(new Vector2(scrubX, scrubY));

            if (!rightButtonHeld)
            {
                inputManager.PressButton(MouseButton.Right);
                rightButtonHeld = true;
            }

            ScrubSteps++;
            minScrubYSeen = MathF.Min(minScrubYSeen, scrubY);
            maxScrubYSeen = MathF.Max(maxScrubYSeen, scrubY);
            EverAbsoluteScrolled |= carousel.AbsoluteScrolling;
            PeakVisibleItems = Math.Max(PeakVisibleItems, carousel.VisibleItems);
        }
    }
}
