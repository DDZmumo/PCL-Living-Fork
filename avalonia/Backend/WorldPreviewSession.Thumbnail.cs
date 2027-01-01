// SPDX-License-Identifier: MPL-2.0
using System.Numerics;
using PCLLF.WorldPreview.Core.VoxelEngine;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorldPreviewSession
{
    // Same isometric axes and face lighting as SchematicKit's BlockIconProjection.
    // Rasterize the resolved material once, before releasing the game's asset archives.
    private static int[] SchematicThumbnail(VoxelMaterial material, CancellationToken token)
    {
        const int size = 24;
        token.ThrowIfCancellationRequested();
        // Limit icon work independently of the complexity of a resource-pack model.
        var faces = material.Triangles is { Length: > 0 and <= 512 } model ? model : ThumbnailCube(material);
        var pixels = new int[size * size];
        Span<float> depth = stackalloc float[size * size];
        depth.Fill(float.NegativeInfinity);
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (ref readonly var face in faces.AsSpan())
        {
            if (!Project(face, out var a, out var b, out var c)) continue;
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
        }
        float extent = Math.Max(max.X - min.X, max.Y - min.Y);
        if (!float.IsFinite(extent) || extent <= 0) return pixels;
        float scale = (size - 2) / extent;
        var center = (min + max) * .5f;
        Vector3 Fit(Vector3 p) => new((p.X - center.X) * scale + size * .5f,
            (p.Y - center.Y) * scale + size * .5f, p.Z);

        foreach (ref readonly var face in faces.AsSpan())
        {
            token.ThrowIfCancellationRequested();
            if (!Project(face, out var a, out var b, out var c)) continue;
            a = Fit(a);
            b = Fit(b);
            c = Fit(c);
            var lo = Vector3.Min(a, Vector3.Min(b, c));
            var hi = Vector3.Max(a, Vector3.Max(b, c));
            var across = b - a;
            var down = c - a;
            float area = Cross(across, down);
            if (Math.Abs(area) <= 1e-9f) continue;
            var n = Vector3.Abs(face.Normal);
            float light = (.64f * n.X + n.Y + .82f * n.Z) / (n.X + n.Y + n.Z);
            for (int y = Math.Max(0, (int)lo.Y); y < Math.Min(size, hi.Y); y++)
            for (int x = Math.Max(0, (int)lo.X); x < Math.Min(size, hi.X); x++)
            {
                var offset = new Vector3(x + .5f - a.X, y + .5f - a.Y, 0);
                float u = Cross(offset, down) / area, v = Cross(across, offset) / area;
                if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                int index = y * size + x;
                float distance = a.Z + across.Z * u + down.Z * v;
                if (distance <= depth[index]) continue;
                var uv = face.Uv + face.U * u + face.V * v;
                int color = face.Texture.Sample(uv.X, uv.Y, 0);
                int alpha = (int)((uint)color >> 24);
                if (alpha == 0) continue;
                depth[index] = distance;
                float gain = light * alpha / 255;
                int Channel(int shift) => (int)MathF.Round(((color >> shift) & 255) * gain) << shift;
                pixels[index] = (alpha << 24) | Channel(16) | Channel(8) | Channel(0);
            }
        }
        return pixels;

        static float Cross(Vector3 u, Vector3 v) => u.X * v.Y - u.Y * v.X;
        static Vector3 Iso(Vector3 p) => new((p.X - p.Z) / MathF.Sqrt(2),
            (p.X + p.Z - 2 * p.Y) / MathF.Sqrt(6), p.X + p.Y + p.Z);
        static bool Project(in RayTriangle face, out Vector3 a, out Vector3 b, out Vector3 c)
        {
            // The ray tracer stores dual vectors instead of the original two edges.
            a = Iso(face.A);
            b = Iso(face.A + Vector3.Cross(face.AlongV, face.Normal));
            c = Iso(face.A + Vector3.Cross(face.Normal, face.AlongU));
            float area = Cross(b - a, c - a);
            return float.IsFinite(area) && Math.Abs(area) > 1e-9f && float.IsFinite(a.Z + b.Z + c.Z);
        }
    }

    private static RayTriangle[] ThumbnailCube(VoxelMaterial material)
    {
        var faces = new RayTriangle[6];
        Add(0, new(0, 1, 0), new(1, 1, 0), new(0, 1, 1), material.Top);
        Add(2, new(0, 1, 1), new(1, 1, 1), new(0, 0, 1), material.Side);
        Add(4, new(1, 1, 1), new(1, 1, 0), new(1, 0, 1), material.Side);
        return faces;

        void Add(int i, Vector3 a, Vector3 b, Vector3 d, VoxelTexture texture)
        {
            var c = b + d - a;
            faces[i] = new(a, b, c, Vector2.Zero, Vector2.UnitX, Vector2.One, texture);
            faces[i + 1] = new(a, c, d, Vector2.Zero, Vector2.One, Vector2.UnitY, texture);
        }
    }
}
