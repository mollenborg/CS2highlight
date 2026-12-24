using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CS2highlight;

/// <summary>
/// The map's real collision geometry (walls, floors, props) as a voxel grid, read from
/// Maps/space_&lt;map&gt;.bin. Two versions are kept: the solid voxels grown by a safety margin decide where a camera
/// may stand (well clear of walls and floors); the voxels without margin decide what can be seen. A line of sight that
/// had to keep the margin too would be refused in almost half of the cases where the view is in fact free.
/// </summary>
public sealed class MapGeometry
{
    /// <summary>Safety margin around all geometry (walls, floors, ceilings, props), in units.</summary>
    public const float MarginUnits = 16f;

    /// <summary>Extra free space a camera needs around itself (on top of the margin), in units.</summary>
    public const float CameraClearance = 16f;

    private readonly Vector3 _origin;
    private readonly float _size;
    private readonly int _nx, _ny, _nz;
    private readonly ulong[] _raw;      // solid, as in the file: for sight lines
    private readonly ulong[] _thick;    // solid + safety margin: for where a camera may stand

    private MapGeometry(Vector3 origin, float size, int nx, int ny, int nz, ulong[] raw)
    {
        (_origin, _size, _nx, _ny, _nz) = (origin, size, nx, ny, nz);
        _raw = raw;
        _thick = Grow(raw, (int)MathF.Ceiling(MarginUnits / size));
    }

    /// <summary>
    /// Reads the grid section of a space file: origin x, y, z and voxel size (float32), nx, ny, nz and the compressed
    /// length (int32), then Deflate-compressed bits: voxel (x, y, z) = bit (z * ny + y) * nx + x, 1 = solid.
    /// </summary>
    public static MapGeometry Read(BinaryReader r)
    {
        var origin = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var size = r.ReadSingle();
        int nx = r.ReadInt32(), ny = r.ReadInt32(), nz = r.ReadInt32();
        var bits = new ulong[((long)nx * ny * nz + 63) / 64];
        var compressed = r.ReadBytes(r.ReadInt32());
        using var deflate = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress);
        deflate.ReadExactly(MemoryMarshal.AsBytes(bits.AsSpan()));
        return new MapGeometry(origin, size, nx, ny, nz, bits);
    }

    private long Index(int x, int y, int z) => ((long)z * _ny + y) * _nx + x;

    private static bool Bit(ulong[] bits, long i) => (bits[i >> 6] & (1UL << (int)(i & 63))) != 0;

    private bool Cell(Vec3 p, out int x, out int y, out int z)
    {
        x = (int)MathF.Floor((p.X - _origin.X) / _size);
        y = (int)MathF.Floor((p.Y - _origin.Y) / _size);
        z = (int)MathF.Floor((p.Z - _origin.Z) / _size);
        return x >= 0 && y >= 0 && z >= 0 && x < _nx && y < _ny && z < _nz;
    }

    /// <summary>Inside or within the safety margin of map geometry (outside the map counts as solid).</summary>
    public bool IsSolid(Vec3 p) => !Cell(p, out var x, out var y, out var z) || Bit(_thick, Index(x, y, z));

    /// <summary>
    /// A camera may stand here: free of geometry with the safety margin, also CameraClearance units around it
    /// (so the camera is at least MarginUnits + CameraClearance from any wall, floor or ceiling).
    /// </summary>
    public bool IsCameraSpot(Vec3 p)
    {
        const float c = CameraClearance;
        for (var dx = -1; dx <= 1; dx++)
        for (var dy = -1; dy <= 1; dy++)
        for (var dz = -1; dz <= 1; dz++)
            if (IsSolid(new Vec3(p.X + dx * c, p.Y + dy * c, p.Z + dz * c))) return false;
        return true;
    }

    /// <summary>
    /// True if a wall, floor or prop is in the way of the line a→b (no margin). The last <paramref name="clearance"/>
    /// units at each end are not checked: a player's body can touch a wall.
    /// </summary>
    public bool Blocks(Vec3 a, Vec3 b, float clearance)
    {
        var d = b - a;
        var len = d.Length;
        if (len <= 2 * clearance) return false;
        var n = Math.Max(1, (int)MathF.Ceiling((len - 2 * clearance) / (_size / 2)));
        var p = a + d * (clearance / len);
        var step = d * ((len - 2 * clearance) / len / n);
        for (var i = 0; i <= n; i++, p += step)
            if (!Cell(p, out var x, out var y, out var z) || Bit(_raw, Index(x, y, z))) return true;
        return false;
    }

    /// <summary>Highest raise above feet (up to max) where the column from eye height up is free.</summary>
    public float MaxRaise(Vec3 feet, float max)
    {
        var best = 0f;
        for (var r = 64f; r <= max; r += _size / 2)
        {
            if (IsSolid(feet with { Z = feet.Z + r })) break;
            best = r;
        }
        return best;
    }

    /// <summary>Grows the solid voxels by `radius` voxels in every direction (a box), one axis at a time.</summary>
    private ulong[] Grow(ulong[] src, int radius)
    {
        if (radius <= 0) return src;
        var a = GrowAxis(src, radius, 0);
        a = GrowAxis(a, radius, 1);
        return GrowAxis(a, radius, 2);
    }

    private ulong[] GrowAxis(ulong[] src, int radius, int axis)
    {
        var dst = (ulong[])src.Clone();
        var total = (long)_nx * _ny * _nz;
        var stride = axis switch { 0 => 1L, 1 => _nx, _ => (long)_nx * _ny };
        var size = axis switch { 0 => _nx, 1 => _ny, _ => _nz };
        for (long w = 0; w < src.Length; w++)
        {
            var word = src[w];
            while (word != 0)
            {
                var i = w * 64 + BitOperations.TrailingZeroCount(word);
                word &= word - 1;
                if (i >= total) break;
                var pos = (int)(i / stride % size);
                for (var d = -radius; d <= radius; d++)
                {
                    if (d == 0 || pos + d < 0 || pos + d >= size) continue;
                    var j = i + d * stride;
                    dst[j >> 6] |= 1UL << (int)(j & 63);
                }
            }
        }
        return dst;
    }
}
