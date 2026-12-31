using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace SpoonerSystems.Server;

internal static class ReleasePackage
{
    private const string PublicKey = "785a92cd90c225c0b9f63ea857047c83dc8097f8c854eb891c1a65ddd4ad100a";
    private const long ExpandedLimit = 5_000_000_000;
    private static string Folder(string root) => Path.Combine(root, "data", "update");

    internal static string? Active(string root)
    {
        try
        {
            var marker = Path.Combine(Folder(root), "active");
            if (File.Exists(marker) && Guid.TryParseExact(File.ReadAllText(marker), "N", out var id))
            {
                var path = Path.Combine(Folder(root), id.ToString("N"));
                if (File.Exists(Path.Combine(path, "app", "index.html")) && File.Exists(Path.Combine(path, "VERSION")))
                    return path;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static byte[] Read(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length > limit) throw new InvalidDataException("Release metadata too large");
        using var stream = entry.Open();
        var bytes = new byte[entry.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static Dictionary<string, (long Size, string Hash)> Manifest(byte[] data, byte[] signature, string version)
    {
        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromHexString(PublicKey), 0));
        verifier.BlockUpdate(data, 0, data.Length);
        var hex = Encoding.ASCII.GetString(signature).Trim();
        if (hex.Length != 128 || !hex.All(Uri.IsHexDigit) || !verifier.VerifySignature(Convert.FromHexString(hex)))
            throw new InvalidDataException("Invalid release signature");
        var lines = Encoding.UTF8.GetString(data).TrimEnd().Split('\n');
        if (lines.Length < 3 || lines[0] != "spooner-systems-manifest 1" || lines[1] != "version " + version)
            throw new InvalidDataException("Incorrect release version");
        Dictionary<string, (long, string)> files = new(StringComparer.Ordinal);
        long total = 0;
        foreach (var line in lines.Skip(2))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length != 3 || parts[0].Length != 64 || !long.TryParse(parts[1], out var size) ||
                size < 0 || size > ExpandedLimit - total || !files.TryAdd(parts[2], (size, parts[0])))
                throw new InvalidDataException("Invalid manifest entry");
            total += size;
        }
        return files;
    }

    internal static async Task Install(string root, string archive, string version, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToArray();
        if (entries.Length is 0 or > 30000) throw new InvalidDataException("Invalid release archive");
        var prefix = entries.Any(e => e.FullName == "MANIFEST.txt") ? "" :
            entries[0].FullName[..(entries[0].FullName.IndexOf('/') + 1)];
        Dictionary<string, ZipArchiveEntry> index = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.Ordinal) ||
                entry.FullName.Split('/').Any(s => s is "" or "." or ".." || s.EndsWith('.') || s.EndsWith(' ') ||
                    s.Contains('\\') || s.Contains(':') || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !index.TryAdd(entry.FullName[prefix.Length..], entry))
                throw new InvalidDataException("Unsafe release path");
        }
        if (!index.Remove("MANIFEST.txt", out var manifest) || !index.Remove("MANIFEST.sig", out var signature) ||
            !index.ContainsKey("bin/SpoonerSystems.exe") || !index.ContainsKey("app/index.html") ||
            !index.TryGetValue("VERSION", out var stamp) || Encoding.UTF8.GetString(Read(stamp, 128)).Trim() != version)
            throw new InvalidDataException("Incomplete Spooner Systems release");
        var expected = Manifest(Read(manifest, 4_000_000), Read(signature, 256), version);
        if (expected.Count != index.Count) throw new InvalidDataException("Unexpected files in release");

        // Authenticate every file, but only publish the assets the native port consumes.
        var id = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(Folder(root), id);
        Directory.CreateDirectory(stage);
        try
        {
            var buffer = new byte[128 * 1024];
            foreach (var (name, entry) in index)
            {
                token.ThrowIfCancellationRequested();
                if (!expected.TryGetValue(name, out var item) || item.Size != entry.Length)
                    throw new InvalidDataException("File missing or size changed");
                var keep = name is "VERSION" or "keybinds/LIVE.json" or "keybinds/PTU.json" or
                    "server/contract_rewards.json" or "server/game_words.json" or "server/kit_map.json" or
                    "server/ship_names.json" or "server/weapon_names.json" || name.StartsWith("app/", StringComparison.Ordinal) ||
                    name.StartsWith("models/", StringComparison.Ordinal);
                var path = Path.Combine(stage, name);
                if (keep) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var output = keep ? File.Open(path, FileMode.CreateNew, FileAccess.Write) : null;
                using var source = entry.Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long remaining = item.Size;
                while (remaining > 0)
                {
                    int n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
                    if (n == 0) throw new InvalidDataException("Truncated release file");
                    hash.AppendData(buffer, 0, n);
                    if (output != null) await output.WriteAsync(buffer.AsMemory(0, n), token);
                    remaining -= n;
                }
                if (source.ReadByte() != -1 || !Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(item.Hash, StringComparison.Ordinal))
                    throw new InvalidDataException("Release file failed checksum");
            }
            token.ThrowIfCancellationRequested();
            Files.Replace(Path.Combine(Folder(root), "active"), Encoding.ASCII.GetBytes(id));
        }
        catch
        {
            Directory.Delete(stage, recursive: true);
            throw;
        }
    }
}
