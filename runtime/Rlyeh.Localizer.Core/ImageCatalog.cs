using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Rlyeh.Localizer.Core;

public sealed class ImageCatalog
{
    public sealed class Entry
    {
        public string Kind { get; set; } = "sprite";
        public string Name { get; set; } = "";
        public string Scope { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public string File { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public int Bytes { get; set; }
        internal byte[] Fingerprint { get; private set; } = Array.Empty<byte>();
        public string SourceSignature
        {
            get => Convert.ToHexString(Fingerprint).ToLowerInvariant();
            set
            {
                if (value == null || (value.Length != 0 && value.Length != 16384) ||
                    value.Any(c => !"0123456789abcdef".Contains(c)))
                    throw new InvalidDataException("Invalid image signature");
                Fingerprint = Convert.FromHexString(value);
            }
        }
        public string SourcePixelHash { get; set; } = "";
        public string Key => MakeKey(Kind, Name, Width, Height, Scope) + "\u001f" + (SourcePixelHash.Length != 0 ? SourcePixelHash : Fingerprint.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Fingerprint)));
    }
    public sealed class Document
    {
        public int Version { get; set; } = 1;
        public List<Entry> Entries { get; set; } = new();
    }
    public sealed record Asset(Entry Entry, string Path)
    {
        public byte[] ReadVerified()
        {
            // Check the same open handle that supplies the bytes. No payload
            // survives in the catalog after Unity has decoded it.
            using var input = File.OpenRead(Path);
            if (input.Length != Entry.Bytes) throw new InvalidDataException("Image byte count mismatch");
            byte[] result = new byte[Entry.Bytes];
            int read = 0;
            while (read < result.Length)
            {
                int n = input.Read(result,read,result.Length-read);
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            ValidatePng(Entry,result);
            return result;
        }
    }
    private readonly Dictionary<string, Asset> assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Asset>> targets = new(StringComparer.Ordinal);
    public int Count => assets.Count;
    public static string MakeKey(string kind, string name, int width, int height, string scope)
        => string.Join("\u001f", scope, kind, name, width.ToString(), height.ToString());

    public static ImageCatalog Load(string directory)
    {
        var catalog = new ImageCatalog();
        string path = Path.Combine(directory, "catalog.json");
        if (!System.IO.File.Exists(path)) return catalog;
        using var stream = File.OpenRead(path);
        var doc = JsonSerializer.Deserialize<Document>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (doc == null || doc.Version != 1 || doc.Entries == null || doc.Entries.Count > 4096)
            throw new InvalidDataException("Unsupported image catalog");
        long total = 0;
        var payloads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in doc.Entries)
        {
            if (entry == null || entry.Kind is not ("sprite" or "texture") ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 160 || entry.Name.Contains('\u001f') ||
                entry.Scope == null || entry.Scope.Length > 160 || entry.Scope.Contains('\u001f') ||
                entry.Width < 1 || entry.Width > 4096 || entry.Height < 1 || entry.Height > 4096 ||
                entry.Bytes < 33 || entry.Bytes > 8 * 1024 * 1024 || entry.Sha256 == null ||
                entry.Sha256.Length != 64 || entry.Sha256.Any(c => !"0123456789abcdef".Contains(c)) ||
                entry.SourcePixelHash == null || (entry.SourcePixelHash.Length != 0 &&
                    (entry.SourcePixelHash.Length != 64 || entry.SourcePixelHash.Any(c => !"0123456789abcdef".Contains(c)))) ||
                entry.File != "files/" + entry.Sha256 + ".png" || catalog.assets.ContainsKey(entry.Key))
                throw new InvalidDataException("Invalid or duplicate image target");
            string file = Path.Combine(directory, entry.File);
            if (payloads.Add(entry.Sha256))
            {
                total += entry.Bytes;
                if (total > 512L * 1024 * 1024) throw new InvalidDataException("Image catalog exceeds 512 MiB of unique payloads");
            }
            var asset = new Asset(entry, file);
            catalog.assets.Add(entry.Key, asset);
            string target = MakeKey(entry.Kind, entry.Name, entry.Width, entry.Height, entry.Scope);
            if (!catalog.targets.TryGetValue(target, out var list)) catalog.targets[target] = list = new();
            list.Add(asset);
        }
        return catalog;
    }
    public static void ValidatePng(Entry entry, byte[] png)
    {
        ReadOnlySpan<byte> signature = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        if (png.Length < 33 || png.Length != entry.Bytes || !png.AsSpan(0, 8).SequenceEqual(signature) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)) != entry.Width ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)) != entry.Height ||
            Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant() != entry.Sha256)
            throw new InvalidDataException("Image hash, PNG header, or dimensions mismatch");
    }
    public bool NeedsSignature(string kind, string name, int width, int height, string scope)
        => Candidates(kind, name, width, height, scope)?.Any(x => x.Entry.Fingerprint.Length != 0) == true;
    private List<Asset>? Candidates(string kind, string name, int width, int height, string scope)
    {
        if (targets.TryGetValue(MakeKey(kind, name, width, height, scope), out var list)) return list;
        return targets.GetValueOrDefault(MakeKey(kind, name, width, height, ""));
    }
    public Asset? Find(string kind, string name, int width, int height, string scope, byte[]? signature = null, string? pixelHash = null)
    {
        var list = Candidates(kind, name, width, height, scope);
        if (list == null) return null;
        var legacy = list.FirstOrDefault(x => x.Entry.Fingerprint.Length == 0);
        if (legacy != null) return legacy;
        var exact = list.FirstOrDefault(x => x.Entry.SourcePixelHash.Length != 0 && x.Entry.SourcePixelHash == pixelHash);
        if (exact != null) return exact;
        if (signature == null || signature.Length != 8192) return null;
        var scores = list.Where(x => WithinGpuTolerance(signature, x.Entry.Fingerprint))
            .Select(x => (asset: x, distance: SignatureDistance(signature, x.Entry.Fingerprint)))
            .OrderBy(x => x.distance).ToArray();
        // BCn GPU decoding differs slightly from CPU extraction. Every 64x32 RGBA cell must
        // stay within the bounded decoder tolerance and whole-grid average 0.25. No broad nearest match.
        if (scores.Length == 0 || scores.Any(x => x.asset.Entry.Sha256 != scores[0].asset.Entry.Sha256)) return null;
        return scores[0].asset;
    }
    private static bool WithinGpuTolerance(byte[] a, byte[] b)
    {
        if (a.Length != 8192 || b.Length != 8192) return false;
        long sum = 0; int largerColorDifferences = 0;
        // Live DXT5 readback differs by up to six green levels in a few cells.
        // Allow at most 128 color cells above two levels; alpha remains within two.
        for (int i = 0; i < a.Length; i++)
        {
            int d = Math.Abs(a[i] - b[i]);
            if (d > (i % 4 == 3 ? 2 : 8)) return false;
            if (d > 2 && ++largerColorDifferences > 128) return false;
            sum += d;
        }
        return sum <= 8192 / 4;
    }
    public static double SignatureDistance(byte[] a, byte[] b)
    {
        if (a.Length != 8192 || b.Length != 8192) return double.PositiveInfinity;
        long sum = 0; for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / 8192d;
    }
    // Readback is bottom-up RGBA; atlas padding is reconstructed using native textureRectOffset.
    public static byte[] CreateSignature(byte[] rgba, int cropWidth, int cropHeight, int width, int height, int offsetX, int offsetY)
    {
        if (rgba.Length != checked(cropWidth * cropHeight * 4) || width < 1 || height < 1 || offsetX < 0 || offsetY < 0 ||
            offsetX + cropWidth > width || offsetY + cropHeight > height) throw new ArgumentException("Invalid source image geometry");
        var result = new byte[8192]; int index = 0;
        for (int gy = 0; gy < 32; gy++) for (int gx = 0; gx < 64; gx++)
        {
            int y0 = gy * height / 32, y1 = Math.Max(y0 + 1, (gy + 1) * height / 32);
            int x0 = gx * width / 64, x1 = Math.Max(x0 + 1, (gx + 1) * width / 64);
            long red = 0, green = 0, blue = 0, alpha = 0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++)
            {
                int cx = x - offsetX, cy = height - 1 - y - offsetY;
                if (cx < 0 || cx >= cropWidth || cy < 0 || cy >= cropHeight) continue;
                int p = (cy * cropWidth + cx) * 4, a = rgba[p + 3];
                red += (rgba[p] * a + 127) / 255; green += (rgba[p + 1] * a + 127) / 255;
                blue += (rgba[p + 2] * a + 127) / 255; alpha += a;
            }
            int count = (x1 - x0) * (y1 - y0);
            result[index++] = (byte)(red / count); result[index++] = (byte)(green / count);
            result[index++] = (byte)(blue / count); result[index++] = (byte)(alpha / count);
        }
        return result;
    }
    public static string CreatePixelHash(byte[] rgba, int cropWidth, int cropHeight, int width, int height, int offsetX, int offsetY)
    {
        if (rgba.Length != checked(cropWidth * cropHeight * 4) || offsetX < 0 || offsetY < 0 ||
            offsetX + cropWidth > width || offsetY + cropHeight > height) throw new ArgumentException("Invalid source image geometry");
        byte[] canvas = new byte[checked(width * height * 4)];
        for (int y = 0; y < cropHeight; y++) for (int x = 0; x < cropWidth; x++)
        {
            int p = (y * cropWidth + x) * 4, d = ((height - 1 - y - offsetY) * width + x + offsetX) * 4;
            if (rgba[p + 3] == 0) continue;
            canvas[d] = rgba[p]; canvas[d + 1] = rgba[p + 1]; canvas[d + 2] = rgba[p + 2]; canvas[d + 3] = rgba[p + 3];
        }
        return Convert.ToHexString(SHA256.HashData(canvas)).ToLowerInvariant();
    }
}
