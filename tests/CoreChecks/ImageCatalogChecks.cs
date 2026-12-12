using System.Security.Cryptography;
using System.Text.Json;
using Rlyeh.Localizer.Core;

internal static class ImageCatalogChecks
{
    internal static void Run(Action<bool, string> check)
    {
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        string hash = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        ImageCatalog.Entry Entry(string scope) => new()
        {
            Name = "theme_title", Scope = scope, Width = 1, Height = 1,
            File = "files/" + hash + ".png", Sha256 = hash, Bytes = png.Length
        };
        string directory = Path.Combine(Path.GetTempPath(), "rlyeh-image-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "files"));
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "files", hash + ".png"), png);
            void Write(params ImageCatalog.Entry[] entries) => File.WriteAllText(Path.Combine(directory, "catalog.json"),
                JsonSerializer.Serialize(new ImageCatalog.Document { Entries = entries.ToList() }));
            bool PayloadRejected()
            {
                try { ImageCatalog.Load(directory).Find("sprite", "theme_title", 1, 1, "")?.ReadVerified(); return false; }
                catch (InvalidDataException) { return true; }
            }
            bool Rejected()
            {
                try { ImageCatalog.Load(directory); return false; }
                catch (InvalidDataException) { return true; }
            }
            Write(Entry("rogue:1"), Entry("rogue:2"));
            var catalog = ImageCatalog.Load(directory);
            check(catalog.Count == 2 && catalog.Find("sprite", "theme_title", 1, 1, "rogue:2")?.Entry.Scope == "rogue:2",
                "same-named theme images resolve by native theme identity");
            check(catalog.Find("sprite", "theme_title", 1, 1, "rogue:3") == null &&
                catalog.Find("sprite", "theme_title", 2, 1, "rogue:1") == null,
                "unknown themes and changed sprite dimensions retain the source");
            Write(Entry("rogue:1"), Entry("rogue:1"));
            check(Rejected(), "duplicate image targets reject the whole catalog");
            var unsafeEntry = Entry(""); unsafeEntry.File = "../outside.png"; Write(unsafeEntry);
            check(Rejected(), "image payload paths are fixed to content hashes");
            var dimensions = Entry(""); dimensions.Width = 2; Write(dimensions);
            bool badDimensions = false;
            try { ImageCatalog.Load(directory).Find("sprite","theme_title",2,1,"")!.ReadVerified(); }
            catch (InvalidDataException) { badDimensions = true; }
            check(badDimensions,"cropped sprite exports cannot silently change the original canvas");
            Write(Entry(""));
            var first = Entry(""); first.SourceSignature = new string('0', 16384);
            var second = Entry(""); second.SourceSignature = new string('f', 16384);
            Write(first, second);
            catalog = ImageCatalog.Load(directory);
            check(catalog.Find("sprite", "theme_title", 1, 1, "") == null &&
                catalog.Find("sprite", "theme_title", 1, 1, "", new byte[8192])?.Entry.SourceSignature == first.SourceSignature &&
                catalog.Find("sprite", "theme_title", 1, 1, "", Enumerable.Repeat((byte)255, 8192).ToArray())?.Entry.SourceSignature == second.SourceSignature,
                "same name and size require matching source pixels; missing identity never selects a banner");
            check(catalog.Find("sprite", "theme_title", 1, 1, "", Enumerable.Repeat((byte)128, 8192).ToArray()) == null,
                "unknown source pixels retain original rather than closest unrelated banner");
            var red = ImageCatalog.CreateSignature(new byte[] { 255, 0, 0, 255 }, 1, 1, 16, 16, 0, 0);
            check(red.Take(30 * 64 * 4).All(x => x == 0) && red[30 * 64 * 4] == 255 && red[30 * 64 * 4 + 3] == 255,
                "native bottom-up atlas offset is reconstructed without stretching cropped sprites");
            var invisible = ImageCatalog.CreateSignature(new byte[] { 255, 42, 190, 0 }, 1, 1, 1, 1, 0, 0);
            check(invisible.All(x => x == 0), "transparent source RGB does not affect visual identity");
            first.SourcePixelHash = new string('0', 64); second.SourcePixelHash = new string('f', 64);
            Write(first, second); catalog = ImageCatalog.Load(directory);
            check(catalog.Find("sprite", "theme_title", 1, 1, "") == null &&
                catalog.Find("sprite", "theme_title", 1, 1, "", new byte[8192], second.SourcePixelHash)?.Entry.SourcePixelHash == second.SourcePixelHash,
                "exact source pixels take precedence; no source evidence never selects an image");
            check(ImageCatalog.CreatePixelHash(new byte[] {255,42,190,0},1,1,1,1,0,0) ==
                ImageCatalog.CreatePixelHash(new byte[] {0,0,0,0},1,1,1,1,0,0), "exact identity ignores only invisible RGB");
            var gpuNoise = new byte[8192]; Array.Fill(gpuNoise, (byte)1, 0, 800);
            check(catalog.Find("sprite", "theme_title", 1, 1, "", gpuNoise, new string('1',64))?.Entry.SourcePixelHash == first.SourcePixelHash,
                "bounded low-level GPU decode noise can match the same source artwork");
            gpuNoise[4101] = 6;
            check(catalog.Find("sprite", "theme_title", 1, 1, "", gpuNoise, new string('1',64)) != null,
                "sparse DXT5 color decoder differences remain within the mean bound");
            gpuNoise[4100] = 9;
            check(catalog.Find("sprite", "theme_title", 1, 1, "", gpuNoise, new string('1',64)) == null,
                "a local artwork change outside GPU tolerance rejects even a low average difference");
            var alphaChange = new byte[8192]; alphaChange[3] = 3;
            check(catalog.Find("sprite", "theme_title", 1, 1, "", alphaChange) == null,
                "alpha changes are not treated as compressed color decoder noise");
            var manyColorChanges = new byte[8192];
            for (int i = 0; i < 129; i++) manyColorChanges[i * 4] = 3;
            check(catalog.Find("sprite", "theme_title", 1, 1, "", manyColorChanges) == null,
                "widespread color changes reject despite a small global average");
            Write(Enumerable.Range(0, 300).Select(i => Entry("test:" + i)).ToArray());
            check(ImageCatalog.Load(directory).Count == 300, "expanded catalogs load with deduplicated PNG payloads");
            Write(Entry(""));
            byte[] corrupt = png.ToArray(); corrupt[^1] ^= 1;
            File.WriteAllBytes(Path.Combine(directory, "files", hash + ".png"), corrupt);
            check(PayloadRejected(), "modified PNG bytes are rejected before Unity decoding");
            File.Delete(Path.Combine(directory, "files", hash + ".png"));
            var lazy = ImageCatalog.Load(directory).Find("sprite","theme_title",1,1,"")!;
            File.WriteAllBytes(Path.Combine(directory, "files", hash + ".png"), png);
            check(lazy.ReadVerified().SequenceEqual(png), "only the requested PNG is opened at use time");
        }
        finally { Directory.Delete(directory, true); }
    }
}
