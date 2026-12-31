using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeshOptimizer;

namespace SpoonerSystems.Desktop;

internal sealed record HologramMesh(Vector3[] Points, uint[] Indices, Dictionary<string, Matrix4x4> Mounts)
{
    internal static Matrix4x4 Matrix(float[] a) => a.Length switch
    {
        16 => new(a[0],a[1],a[2],a[3], a[4],a[5],a[6],a[7], a[8],a[9],a[10],a[11], a[12],a[13],a[14],a[15]),
        7 => Matrix4x4.CreateFromQuaternion(new(a[3],a[4],a[5],a[6])) * Matrix4x4.CreateTranslation(a[0],a[1],a[2]),
        _ => throw new InvalidDataException("Invalid attachment matrix.")
    };

    // The distributed GLBs use signed normalized 16-bit positions in padded
    // 8-byte records. Normals and texture coordinates need no decompression.
    private sealed class Reader(JsonElement root, byte[] binary)
    {
        private readonly Dictionary<int, byte[]> buffers = [];
        private readonly JsonElement views = root.GetProperty("bufferViews"), accessors = root.GetProperty("accessors");
        private readonly List<Vector3> vertices = [];
        private readonly List<uint> triangles = [];
        private readonly Dictionary<string, Matrix4x4> mounts = [];
        private static readonly Regex Hidden = new("decal|stencil|nameplate|physics.?proxy|collision|nodraw|occluder|trigger|light.?beam|lens.flare", RegexOptions.IgnoreCase);

        private unsafe ReadOnlySpan<byte> Data(JsonElement a, int stride, string mode)
        {
            int id = a.GetProperty("bufferView").GetInt32();
            var view = views[id];
            var ext = view.GetProperty("extensions").GetProperty("EXT_meshopt_compression");
            int count = ext.GetProperty("count").GetInt32();
            if (stride != ext.GetProperty("byteStride").GetInt32() || ext.GetProperty("mode").GetString() != mode ||
                count is < 1 or > 32_000_000) throw new InvalidDataException("Unexpected mesh stream.");
            if (!buffers.TryGetValue(id, out var output))
            {
                var compressed = binary.AsSpan(Offset(ext), ext.GetProperty("byteLength").GetInt32());
                output = new byte[checked(stride * count)];
                // Pass explicit element counts and byte strides to the native codec.
                int status;
                fixed (byte* dest = output)
                fixed (byte* src = compressed)
                {
                    status = stride == 8
                        ? Meshopt.DecodeVertexBuffer(dest, (nuint)count, 8, src, (nuint)compressed.Length)
                        : Meshopt.DecodeIndexBuffer(dest, (nuint)count, (nuint)stride, src, (nuint)compressed.Length);
                }
                if (status != 0) throw new InvalidDataException("Model decompression failed.");
                buffers.Add(id, output);
            }
            return output.AsSpan(Offset(a), checked(stride * a.GetProperty("count").GetInt32()));
        }

        private static int Offset(JsonElement x) => x.TryGetProperty("byteOffset", out var b) ? b.GetInt32() : 0;

        private void Primitive(JsonElement p, Matrix4x4 transform)
        {
            if (p.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) return;
            var a = accessors[p.GetProperty("attributes").GetProperty("POSITION").GetInt32()];
            if (a.GetProperty("componentType").GetInt32() != 5122 || !a.GetProperty("normalized").GetBoolean())
                throw new InvalidDataException("Unsupported model coordinates.");
            var packed = MemoryMarshal.Cast<byte,short>(Data(a, 8, "ATTRIBUTES"));
            uint first = (uint)vertices.Count;
            for (int i = 0; i < packed.Length; i += 4)
            {
                var position = new Vector3(packed[i], packed[i+1], packed[i+2]) / 32767;
                vertices.Add(Vector3.Transform(position, transform));
            }
            if (!p.TryGetProperty("indices", out var index))
            {
                for (uint i = first; i < vertices.Count; i++) triangles.Add(i);
                return;
            }
            var item = accessors[index.GetInt32()];
            if (item.GetProperty("componentType").GetInt32() == 5123)
                foreach (ushort v in MemoryMarshal.Cast<byte, ushort>(Data(item, 2, "TRIANGLES"))) triangles.Add(first + v);
            else
                foreach (uint v in MemoryMarshal.Cast<byte, uint>(Data(item, 4, "TRIANGLES"))) triangles.Add(checked(first + v));
        }

        private static float[] Values(JsonElement a) => a.EnumerateArray().Select(v => v.GetSingle()).ToArray();
        private static Vector3 Vector(JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
        private void Visit(int index, Matrix4x4 parent, string? layer, int depth)
        {
            if (depth > 64) throw new InvalidDataException();
            var n = root.GetProperty("nodes")[index];
            var name = n.TryGetProperty("name", out var label) ? label.GetString() ?? "" : "";
            if (Hidden.IsMatch(name) || layer != null && depth == 0 && !name.StartsWith(layer)) return;
            var local = Matrix4x4.Identity;
            if (n.TryGetProperty("matrix", out var mat)) local = Matrix(Values(mat));
            else
            {
                if (n.TryGetProperty("scale", out var s)) local = Matrix4x4.CreateScale(Vector(s));
                if (n.TryGetProperty("rotation", out var q))
                    local *= Matrix4x4.CreateFromQuaternion(new(q[0].GetSingle(), q[1].GetSingle(), q[2].GetSingle(), q[3].GetSingle()));
                if (n.TryGetProperty("translation", out var t)) local.Translation = Vector(t);
            }
            var world = local * parent;
            var node=name.StartsWith("hp@") ? name[3..].Split('/')[0] : name;
            if(node.StartsWith("hardpoint_")) mounts.TryAdd(node[10..].ToLowerInvariant(),world);
            if (n.TryGetProperty("extras", out var extras) && extras.ValueKind == JsonValueKind.Object)
            {
                if (extras.TryGetProperty("gear", out var gear))
                    foreach (var m in gear.EnumerateObject()) mounts[m.Name] = Matrix(Values(m.Value));
                foreach (var key in new[] { "right", "grip" })
                    if (extras.TryGetProperty(key, out var at) && at.ValueKind == JsonValueKind.Array)
                        mounts[key] = Matrix(Values(at));
            }
            if (n.TryGetProperty("mesh", out var mId))
                foreach (var p in root.GetProperty("meshes")[mId.GetInt32()].GetProperty("primitives").EnumerateArray())
                    Primitive(p, world);
            if (n.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray()) Visit(child.GetInt32(), world, layer, depth+1);
        }

        internal unsafe HologramMesh Read(int budget, string? layer)
        {
            var scene = root.GetProperty("scenes")[root.TryGetProperty("scene", out var s) ? s.GetInt32() : 0];
            foreach (var node in scene.GetProperty("nodes").EnumerateArray()) Visit(node.GetInt32(), Matrix4x4.Identity, layer, 0);
            var positions = CollectionsMarshal.AsSpan(vertices);
            var indices = CollectionsMarshal.AsSpan(triangles);
            if (indices.Length == 0 || indices.Length % 3 != 0) throw new InvalidDataException("Empty model.");
            foreach (var i in indices) if (i >= positions.Length) throw new InvalidDataException("Invalid triangle.");
            // Cluster the full scene in world coordinates, then discard unused vertices.
            if (indices.Length > 3 * budget)
            {
                var reduced = new uint[indices.Length];
                int size;
                fixed (uint* dest = reduced)
                fixed (uint* src = indices)
                fixed (Vector3* points = positions)
                    size = (int)Meshopt.SimplifySloppy(dest, src, (nuint)indices.Length, (float*)points,
                        (nuint)positions.Length, 12, null, (nuint)(budget * 3), 1f, null);
                if (size > 0) indices = reduced.AsSpan(0, size);
            }
            var remap = new uint[positions.Length];
            var compact = new List<Vector3>();
            for (int i = 0; i < indices.Length; i++)
            {
                ref var ix = ref remap[indices[i]];
                if (ix == 0) { compact.Add(positions[(int)indices[i]]); ix = (uint)compact.Count; }
                indices[i] = ix - 1;
            }
            return new(compact.ToArray(), indices.ToArray(), mounts);
        }
    }

    internal static HologramMesh Load(string file, int budget, string? layer = null)
    {
        using var reader = new BinaryReader(File.OpenRead(file));
        if (reader.ReadUInt32() != 0x46546C67 || reader.ReadUInt32() != 2 || reader.ReadUInt32() != reader.BaseStream.Length)
            throw new InvalidDataException("Invalid GLB header.");
        byte[] Chunk(uint type)
        {
            var size = reader.ReadInt32();
            if (reader.ReadUInt32() != type || size is < 0 or > 64_000_000 || size > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid GLB chunk.");
            return reader.ReadBytes(size);
        }
        using var json = JsonDocument.Parse(Chunk(0x4E4F534A));
        return new Reader(json.RootElement, Chunk(0x004E4942)).Read(budget, layer);
    }
}
