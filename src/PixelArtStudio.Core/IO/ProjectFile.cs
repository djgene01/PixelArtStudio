using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using PixelArtStudio.Core.Model;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace PixelArtStudio.Core.IO;

/// <summary>
/// The native <c>.pxs</c> format: a ZIP with <c>manifest.json</c> and one PNG per cel named <c>f{frame}_l{layer}.png</c>.
/// A linked cel (version 3) has no PNG of its own; the manifest's <c>links</c> name the earlier frame it shares.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".pxs";

    /// <summary>
    /// Version 2 adds colour cycles and sides over 1024 px; version 3 adds linked cels, tags, layer groups, layer lock,
    /// blend modes, reference layers and ping-pong or offset cycles; version 4 adds blend and dither cycles and wind rigs;
    /// version 5 adds the stack rig (bones, pivots and animations). Each file is written with the lowest version that
    /// holds it, because older builds refuse newer versions.
    /// </summary>
    public const int CurrentVersion = 5;

    private const int LegacyMaxSize = 1024;
    private const string ManifestName = "manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly PngEncoder CelEncoder = new()
    {
        ColorType = PngColorType.RgbWithAlpha,
        BitDepth = PngBitDepth.Bit8,
        TransparentColorMode = PngTransparentColorMode.Preserve,
    };

    /// <summary>Writes through <see cref="SafeFile"/>, so a failed save never damages an existing file.</summary>
    public static void Save(SpriteDocument doc, string path) => SafeFile.Write(path, stream => Write(doc, stream));

    public static void Write(SpriteDocument doc, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        // For each layer, the first frame each cel instance appears in; later frames link to it.
        var links = new List<LinkEntry>();
        for (int l = 0; l < doc.Layers.Count; l++)
        {
            var firstFrame = new Dictionary<PixelBuffer, int>(ReferenceEqualityComparer.Instance);
            for (int f = 0; f < doc.Frames.Count; f++)
            {
                if (firstFrame.TryGetValue(doc.GetCel(f, l), out int source)) links.Add(new LinkEntry { Frame = f, Layer = l, Source = source });
                else firstFrame[doc.GetCel(f, l)] = f;
            }
        }

        int version = MinimumVersion(doc, links.Count > 0);
        var manifest = new Manifest
        {
            Version = version,
            Width = doc.Width,
            Height = doc.Height,
            Layers = doc.Layers.Select(l => new LayerEntry
            {
                Name = l.Name,
                Visible = l.Visible,
                Opacity = l.Opacity,
                Locked = l.Locked ? true : null,
                Blend = l.Blend == BlendMode.Normal ? null : l.Blend.ToString().ToLowerInvariant(),
                Group = l.Group,
                Reference = l.IsReference ? true : null,
            }).ToList(),
            Frames = doc.Frames.Select(f => new FrameEntry { DurationMs = f.DurationMs }).ToList(),
            Palette = doc.Palette.Colors.Select(ColorUtil.ToHex).ToList(),
            Cycles = doc.Cycles.Count == 0 ? null : doc.Cycles.Select(c => new CycleEntry
            {
                Name = c.Name,
                First = c.First,
                Last = c.Last,
                StepMs = c.StepMs,
                Reverse = c.Reverse,
                Enabled = c.Enabled,
                PingPong = c.PingPong ? true : null,
                Offset = c.Offset == 0 ? null : c.Offset,
                Interpolation = c.Interpolation == CycleInterpolation.Step ? null : c.Interpolation.ToString().ToLowerInvariant(),
                // Kept for a step cycle too when it is not the default, so switching back to blend or dither restores it.
                SubSteps = c.Interpolation == CycleInterpolation.Step && c.SubSteps == ColorCycle.DefaultSubSteps ? null : c.SubSteps,
                Layers = c.Layers == null ? null : [.. c.Layers],
            }).ToList(),
            Groups = doc.Groups.Count == 0 ? null : doc.Groups.Select(g => new GroupEntry { Name = g.Name, Visible = g.Visible, Opacity = g.Opacity }).ToList(),
            Tags = doc.Tags.Count == 0 ? null : doc.Tags.Select(t => new TagEntry { Name = t.Name, First = t.First, Last = t.Last }).ToList(),
            Links = links.Count == 0 ? null : links,
            WindRigs = doc.WindRigs.Count == 0 ? null : doc.WindRigs.Select(r => new RigEntry
            {
                Layer = r.Layer,
                Root = [r.Root.X, r.Root.Y],
                Bones = r.Bones.Select(b => new BoneEntry
                {
                    Points = b.Points.Select(p => new[] { p.X, p.Y }).ToList(),
                    Gain = b.Gain,
                    Lag = b.Lag,
                    Thickness = b.Thickness,
                }).ToList(),
                AmplitudeRad = r.AmplitudeRad,
                PeriodMs = r.PeriodMs,
                Stiffness = r.Stiffness,
                Seed = r.Seed,
                SourceFrame = r.SourceFrame,
                IntegerOffsets = r.IntegerOffsets ? true : null,
            }).ToList(),
            StackRig = doc.StackRig is { } stack ? new StackRigEntry
            {
                Bones = stack.Bones.Select(b => new StackBoneEntry { Name = b.Name, Parent = b.Parent, Pivot = [b.X, b.Y, b.Z], Layers = [.. b.Layers] }).ToList(),
                Animations = stack.Animations.Select(a => new StackAnimationEntry
                {
                    Name = a.Name,
                    Loop = a.Loop,
                    Keys = a.Keys.Select(k => new StackKeyEntry
                    {
                        T = k.TimeMs,
                        Bone = k.Bone,
                        R = new[] { k.Rx, k.Ry, k.Rz },
                        // An all-zero offset is left out to keep the file small.
                        D = k.Dx == 0 && k.Dy == 0 && k.Dz == 0 ? null : new[] { k.Dx, k.Dy, k.Dz },
                    }).ToList(),
                }).ToList(),
            } : null,
        };
        using (var entry = zip.CreateEntry(ManifestName).Open())
            JsonSerializer.Serialize(entry, manifest, JsonOptions);

        var linked = links.Select(k => (k.Frame, k.Layer)).ToHashSet();
        for (int f = 0; f < doc.Frames.Count; f++)
        for (int l = 0; l < doc.Layers.Count; l++)
        {
            if (linked.Contains((f, l))) continue;
            using var entry = zip.CreateEntry(CelName(f, l), CompressionLevel.NoCompression).Open();
            using var image = ImageConvert.ToImage(doc.GetCel(f, l));
            image.Save(entry, CelEncoder);
        }
    }

    /// <summary>The lowest format version that holds <paramref name="doc"/>.</summary>
    private static int MinimumVersion(SpriteDocument doc, bool hasLinks)
    {
        if (doc.StackRig != null) return 5;
        if (doc.WindRigs.Count > 0 || doc.Cycles.Any(c => c.Interpolation != CycleInterpolation.Step || c.Layers != null)) return 4;
        if (NeedsVersion3(doc, hasLinks)) return 3;
        return doc.Cycles.Count > 0 || doc.Width > LegacyMaxSize || doc.Height > LegacyMaxSize ? 2 : 1;
    }

    private static bool NeedsVersion3(SpriteDocument doc, bool hasLinks) =>
        hasLinks || doc.Tags.Count > 0 || doc.Groups.Count > 0 ||
        doc.Layers.Any(l => l.Locked || l.Blend != BlendMode.Normal || l.Group != null || l.IsReference) ||
        doc.Cycles.Any(c => c.PingPong || c.Offset != 0);

    public static SpriteDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <exception cref="InvalidDataException">The file is not a valid project, is too large, or is from a newer version.</exception>
    public static SpriteDocument Read(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var manifestEntry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("The file has no manifest.");

            Manifest manifest;
            using (var s = manifestEntry.Open())
                manifest = JsonSerializer.Deserialize<Manifest>(s, JsonOptions) ?? throw new InvalidDataException("The manifest is empty.");

            if (manifest.Version > CurrentVersion)
                throw new InvalidDataException($"This file was made by a newer version of PixelArtStudio (format {manifest.Version}).");
            if (manifest.Version < 1 || manifest.Layers.Count == 0 || manifest.Frames.Count == 0)
                throw new InvalidDataException("The manifest is invalid.");

            var links = ReadLinks(manifest);

            // Refuse before decoding anything, so a huge or hostile file cannot exhaust memory. Linked cels count once.
            long cels = (long)manifest.Layers.Count * manifest.Frames.Count - links.Count;
            if (!SpriteDocument.FitsBudgetCels(manifest.Width, manifest.Height, cels))
                throw new InvalidDataException(SpriteDocument.BudgetMessage(manifest.Width, manifest.Height, manifest.Layers.Count, manifest.Frames.Count));

            var layers = manifest.Layers.Select(l => new Layer(l.Name)
            {
                Visible = l.Visible,
                Opacity = l.Opacity,
                Locked = l.Locked ?? false,
                Blend = Enum.TryParse<BlendMode>(l.Blend, ignoreCase: true, out var mode) ? mode : BlendMode.Normal,
                Group = string.IsNullOrWhiteSpace(l.Group) ? null : l.Group,
                IsReference = l.Reference ?? false,
            });
            var doc = SpriteDocument.CreateForLoad(manifest.Width, manifest.Height, layers);

            for (int f = 0; f < manifest.Frames.Count; f++)
            {
                var frame = new Frame { DurationMs = manifest.Frames[f].DurationMs };
                for (int l = 0; l < manifest.Layers.Count; l++)
                    frame.Cels.Add(links.TryGetValue((f, l), out int source)
                        ? doc.Frames[source].Cels[l]
                        : ReadCel(zip, f, l, doc.Width, doc.Height));
                doc.Frames.Add(frame);
            }

            if (manifest.Palette.Count > 0)
            {
                var palette = new Palette();
                foreach (string hex in manifest.Palette)
                    if (ColorUtil.TryParseHex(hex, out uint c)) palette.Colors.Add(c);
                doc.Palette = palette;
            }

            foreach (var c in manifest.Cycles ?? [])
            {
                doc.Cycles.Add(new ColorCycle
                {
                    Name = c.Name,
                    First = c.First,
                    Last = c.Last,
                    StepMs = c.StepMs,
                    Reverse = c.Reverse,
                    Enabled = c.Enabled,
                    PingPong = c.PingPong ?? false,
                    Offset = c.Offset ?? 0,
                    Interpolation = ParseInterpolation(c.Interpolation),
                    SubSteps = c.SubSteps ?? ColorCycle.DefaultSubSteps,
                    Layers = c.Layers == null ? null : [.. c.Layers],
                });
            }
            foreach (var g in manifest.Groups ?? [])
                if (!string.IsNullOrWhiteSpace(g.Name) && doc.FindGroup(g.Name) == null)
                    doc.Groups.Add(new LayerGroup(g.Name) { Visible = g.Visible, Opacity = g.Opacity });
            foreach (var t in manifest.Tags ?? [])
                doc.Tags.Add(new FrameTag(t.Name, t.First, t.Last));
            foreach (var r in (manifest.WindRigs ?? []).Take(SpriteDocument.MaxWindRigs))
            {
                var bones = (r.Bones ?? []).Take(WindRig.MaxBones).Select(b => new WindBone
                {
                    Points = (b.Points ?? []).Where(p => p is { Length: 2 }).Take(WindBone.MaxPoints).Select(p => (p[0], p[1])).ToList(),
                    Gain = b.Gain,
                    Lag = b.Lag,
                    Thickness = b.Thickness,
                }).ToList();
                doc.WindRigs.Add(new WindRig
                {
                    Layer = r.Layer,
                    Root = r.Root is { Length: 2 } root ? (root[0], root[1]) : (double.NaN, double.NaN),
                    Bones = bones,
                    AmplitudeRad = r.AmplitudeRad,
                    PeriodMs = r.PeriodMs,
                    Stiffness = r.Stiffness,
                    Seed = r.Seed,
                    SourceFrame = r.SourceFrame,
                    IntegerOffsets = r.IntegerOffsets ?? false,
                });
            }
            if (manifest.StackRig is { } stack) doc.StackRig = ReadStackRig(stack);
            doc.Normalize();
            return doc;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or ImageFormatException or UnknownImageFormatException)
        {
            throw new InvalidDataException($"The project file is damaged: {ex.Message}", ex);
        }
    }

    /// <summary>The links by (frame, layer). Each must point at an earlier frame of the same layer that has its own image.</summary>
    private static Dictionary<(int Frame, int Layer), int> ReadLinks(Manifest manifest)
    {
        var links = new Dictionary<(int, int), int>();
        foreach (var link in manifest.Links ?? [])
        {
            if ((uint)link.Frame >= (uint)manifest.Frames.Count || (uint)link.Layer >= (uint)manifest.Layers.Count ||
                link.Source < 0 || link.Source >= link.Frame || !links.TryAdd((link.Frame, link.Layer), link.Source))
                throw new InvalidDataException($"The manifest has an invalid link (frame {link.Frame}, layer {link.Layer}, source {link.Source}).");
        }
        foreach (var ((_, layer), source) in links)
            if (links.ContainsKey((source, layer)))
                throw new InvalidDataException($"A link points at frame {source} of layer {layer}, which is itself a link.");
        return links;
    }

    private static PixelBuffer ReadCel(ZipArchive zip, int frame, int layer, int width, int height)
    {
        var entry = zip.GetEntry(CelName(frame, layer)) ?? throw new InvalidDataException($"Missing image {CelName(frame, layer)}.");
        using var s = entry.Open();
        using var image = Image.Load<Bgra32>(s);
        if (image.Width != width || image.Height != height)
            throw new InvalidDataException($"{CelName(frame, layer)} is {image.Width}x{image.Height}, expected {width}x{height}.");
        return ImageConvert.FromFrame(image.Frames.RootFrame);
    }

    private static string CelName(int frame, int layer) => $"f{frame}_l{layer}.png";

    private sealed class Manifest
    {
        public int Version { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public List<LayerEntry> Layers { get; set; } = [];
        public List<FrameEntry> Frames { get; set; } = [];
        public List<string> Palette { get; set; } = [];

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CycleEntry>? Cycles { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GroupEntry>? Groups { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TagEntry>? Tags { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<LinkEntry>? Links { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<RigEntry>? WindRigs { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public StackRigEntry? StackRig { get; set; }
    }

    /// <summary>Builds the stack rig from its entries, applying the Max limits; <see cref="SpriteDocument.Normalize"/> repairs the rest.</summary>
    private static StackRig ReadStackRig(StackRigEntry entry) => new()
    {
        Bones = (entry.Bones ?? []).Take(StackRig.MaxBones).Select(b =>
        {
            var (x, y, z) = Triple(b.Pivot);
            return new StackBone { Name = b.Name ?? "", Parent = b.Parent, X = x, Y = y, Z = z, Layers = (b.Layers ?? []).ToList() };
        }).ToList(),
        Animations = (entry.Animations ?? []).Take(StackRig.MaxAnimations).Select(a => new StackAnimation
        {
            Name = a.Name ?? "",
            Loop = a.Loop,
            Keys = (a.Keys ?? []).Take(StackRig.MaxKeys).Select(k =>
            {
                var (rx, ry, rz) = Triple(k.R);
                var (dx, dy, dz) = Triple(k.D);
                return new StackKey(k.T, k.Bone ?? "", rx, ry, rz, dx, dy, dz);
            }).ToList(),
        }).ToList(),
    };

    /// <summary>Three numbers from a stored array; a missing or short array reads as zeros.</summary>
    private static (double, double, double) Triple(double[]? values) =>
        values is { Length: 3 } ? (values[0], values[1], values[2]) : (0, 0, 0);

    private sealed class StackRigEntry
    {
        public List<StackBoneEntry>? Bones { get; set; }
        public List<StackAnimationEntry>? Animations { get; set; }
    }

    private sealed class StackBoneEntry
    {
        public string? Name { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Parent { get; set; }

        /// <summary>[x, y, z] in the stack rig's units.</summary>
        public double[]? Pivot { get; set; }

        public List<int>? Layers { get; set; }
    }

    private sealed class StackAnimationEntry
    {
        public string? Name { get; set; }
        public bool Loop { get; set; } = true;
        public List<StackKeyEntry>? Keys { get; set; }
    }

    private sealed class StackKeyEntry
    {
        /// <summary>Time in milliseconds.</summary>
        public int T { get; set; }

        public string? Bone { get; set; }

        /// <summary>Rotation [x, y, z] in degrees.</summary>
        public double[]? R { get; set; }

        /// <summary>Offset [x, y, z]; left out when all zero.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double[]? D { get; set; }
    }

    private sealed class RigEntry
    {
        public int Layer { get; set; }
        public double[]? Root { get; set; }
        public List<BoneEntry>? Bones { get; set; }
        public double AmplitudeRad { get; set; } = 0.25;
        public int PeriodMs { get; set; } = 1600;
        public double Stiffness { get; set; } = 1.6;
        public int Seed { get; set; }
        public int SourceFrame { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IntegerOffsets { get; set; }
    }

    private sealed class BoneEntry
    {
        public List<double[]>? Points { get; set; }
        public double Gain { get; set; } = 1;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? Lag { get; set; }

        public double Thickness { get; set; } = 2;
    }

    private sealed class CycleEntry
    {
        public string Name { get; set; } = "Cycle";
        public int First { get; set; }
        public int Last { get; set; }
        public int StepMs { get; set; } = ColorCycle.DefaultStepMs;
        public bool Reverse { get; set; }
        public bool Enabled { get; set; } = true;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? PingPong { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Offset { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Interpolation { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SubSteps { get; set; }

        /// <summary>Layer indices the cycle is limited to; absent for every layer (version 4).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int>? Layers { get; set; }
    }

    /// <summary>A stored interpolation name; a missing or unknown name reads as step.</summary>
    private static CycleInterpolation ParseInterpolation(string? value) =>
        Enum.TryParse<CycleInterpolation>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode) ? mode : CycleInterpolation.Step;

    private sealed class LayerEntry
    {
        public string Name { get; set; } = "";
        public bool Visible { get; set; } = true;
        public double Opacity { get; set; } = 1.0;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Locked { get; set; }

        /// <summary>normal, add, screen or multiply; unknown values load as normal.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Blend { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Group { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Reference { get; set; }
    }

    private sealed class FrameEntry
    {
        public int DurationMs { get; set; } = Frame.DefaultDurationMs;
    }

    private sealed class GroupEntry
    {
        public string Name { get; set; } = "";
        public bool Visible { get; set; } = true;
        public double Opacity { get; set; } = 1.0;
    }

    private sealed class TagEntry
    {
        public string Name { get; set; } = "";
        public int First { get; set; }
        public int Last { get; set; }
    }

    /// <summary>The cel at (frame, layer) is the same cel as frame <see cref="Source"/> of that layer.</summary>
    private sealed class LinkEntry
    {
        public int Frame { get; set; }
        public int Layer { get; set; }
        public int Source { get; set; }
    }
}
