using System;
using UnityEngine;

namespace UnityEditor.Rendering.Universal.Tests
{
    // Test-only, linear CPU storage. Tiles are row-major with 8 probes per row.
    internal sealed class ProbeHalfAtlas
    {
        internal readonly int Interior, Channels;
        internal int Pitch => Interior + 2;
        internal readonly ushort[] Words;

        internal ProbeHalfAtlas(int interior, int channels)
        {
            Interior = interior;
            Channels = channels;
            Words = new ushort[256 * Pitch * Pitch * channels];
        }

        // x,y are interior-relative; -1 and Interior are the one-texel gutters.
        internal int Address(int probe, int x, int y) => Channels *
            (((probe / 8 * Pitch + y + 1) * 8 + probe % 8) * Pitch + x + 1);

        internal void Store(int probe, int x, int y, Vector4 value)
        {
            int address = Address(probe, x, y);
            for (int c = 0; c < Channels; ++c)
            {
                ushort bits = Mathf.FloatToHalf(value[c]);
                Words[address + c] = (bits & 0x7c00) == 0x7c00 ? (ushort)0 : bits;
            }
        }

        internal Vector4 Read(int probe, int x, int y)
        {
            var result = Vector4.zero;
            int address = Address(probe, x, y);
            for (int c = 0; c < Channels; ++c)
                result[c] = Mathf.HalfToFloat(Words[address + c]);
            return result;
        }

        // Octahedral seam borders, RTXGI order: (srcX, srcY, dstX, dstY) in tile coordinates
        // with one texel of border. A border texel copies the interior texel the seam folds
        // onto; a tile-edge mirror would be wrong away from the corners.
        internal static readonly (int sx, int sy, int dx, int dy)[] Gutter6 =
        {
            (6,6,0,0),
            (6,1,1,0),(5,1,2,0),(4,1,3,0),(3,1,4,0),(2,1,5,0),(1,1,6,0),
            (1,6,7,0),
            (1,6,0,1),(1,5,0,2),(1,4,0,3),(1,3,0,4),(1,2,0,5),(1,1,0,6),
            (6,1,0,7),
            (6,6,7,1),(6,5,7,2),(6,4,7,3),(6,3,7,4),(6,2,7,5),(6,1,7,6),
            (1,1,7,7),
            (6,6,1,7),(5,6,2,7),(4,6,3,7),(3,6,4,7),(2,6,5,7),(1,6,6,7)
        };

        internal static readonly (int sx, int sy, int dx, int dy)[] Gutter14 =
        {
            (14,14,0,0),
            (14,1,1,0),(13,1,2,0),(12,1,3,0),(11,1,4,0),(10,1,5,0),(9,1,6,0),(8,1,7,0),
            (7,1,8,0),(6,1,9,0),(5,1,10,0),(4,1,11,0),(3,1,12,0),(2,1,13,0),(1,1,14,0),
            (1,14,15,0),
            (1,14,0,1),(1,13,0,2),(1,12,0,3),(1,11,0,4),(1,10,0,5),(1,9,0,6),(1,8,0,7),
            (1,7,0,8),(1,6,0,9),(1,5,0,10),(1,4,0,11),(1,3,0,12),(1,2,0,13),(1,1,0,14),
            (14,1,0,15),
            (14,14,15,1),(14,13,15,2),(14,12,15,3),(14,11,15,4),(14,10,15,5),(14,9,15,6),(14,8,15,7),
            (14,7,15,8),(14,6,15,9),(14,5,15,10),(14,4,15,11),(14,3,15,12),(14,2,15,13),(14,1,15,14),
            (1,1,15,15),
            (14,14,1,15),(13,14,2,15),(12,14,3,15),(11,14,4,15),(10,14,5,15),(9,14,6,15),(8,14,7,15),
            (7,14,8,15),(6,14,9,15),(5,14,10,15),(4,14,11,15),(3,14,12,15),(2,14,13,15),(1,14,14,15)
        };

        internal static (int sx, int sy, int dx, int dy)[] Gutter(int interior) =>
            interior == 6 ? Gutter6 : Gutter14;

        internal void FillGutter(int probe)
        {
            // Tile coordinate t spans -1..Interior after the border offset; Address() takes
            // interior-relative coordinates.
            foreach (var e in Gutter(Interior))
                Array.Copy(Words, Address(probe, e.sx - 1, e.sy - 1),
                    Words, Address(probe, e.dx - 1, e.dy - 1), Channels);
        }

        internal static Vector2 Oct(Vector3 dir)
        {
            dir /= Mathf.Abs(dir.x) + Mathf.Abs(dir.y) + Mathf.Abs(dir.z);
            return dir.z >= 0 ? new Vector2(dir.x, dir.y) : new Vector2(
                Mathf.Sign(dir.x) * (1 - Mathf.Abs(dir.y)), Mathf.Sign(dir.y) * (1 - Mathf.Abs(dir.x)));
        }

        internal static Vector3 Normal(int n, int x, int y)
        {
            float u = (2f * x + 1) / n - 1, v = (2f * y + 1) / n - 1;
            float z = 1 - Mathf.Abs(u) - Mathf.Abs(v);
            return new Vector3(u - Mathf.Sign(u) * Mathf.Max(0, -z),
                v - Mathf.Sign(v) * Mathf.Max(0, -z), z).normalized;
        }
    }

    internal static class ProbeMathReference
    {
        // RTXGI: a backface hit adds no irradiance sample, enters the distance moments at 20% of
        // its distance, and abandons the whole tile once it reaches this share of the random rays.
        internal const float BackfaceDistanceScale = .2f;
        internal const float RandomRayBackfaceRatio = .1f;
        // Irradiance tiles store pow(E_est, 1/5); the query averages sqrt(E_est), squares and
        // multiplies 2*pi to recover E. E_est is the half cosine mean sum(w L) / (2 sum w).
        internal const float IrradianceEncodingGamma = 5f;

        static float EncodeComponent(float estimator) =>
            Mathf.Pow(Mathf.Max(estimator, 0f), 1f / IrradianceEncodingGamma);

        static float DecodeComponent(float stored) =>
            Mathf.Pow(Mathf.Max(stored, 0f), IrradianceEncodingGamma * .5f);

        static Vector3 EncodeEstimator(Vector3 estimator) => new Vector3(
            EncodeComponent(estimator.x), EncodeComponent(estimator.y), EncodeComponent(estimator.z));

        // E -> stored tile value, for fixtures that seed a known irradiance.
        internal static Vector3 EncodeIrradiance(Vector3 irradiance) =>
            EncodeEstimator(irradiance / (2f * Mathf.PI));

        // Stored tile value -> sqrt(E_est), the domain the weighted average happens in.
        internal static Vector3 DecodeIrradianceRoot(Vector4 stored) => new Vector3(
            DecodeComponent(stored.x), DecodeComponent(stored.y), DecodeComponent(stored.z));

        // One texel -> E (irradiance); tests use this for raw readbacks.
        internal static Vector3 DecodeIrradiance(Vector4 stored)
        {
            Vector3 root = DecodeIrradianceRoot(stored);
            return Vector3.Scale(root, root) * (2f * Mathf.PI);
        }

        internal enum Kind { Hit, Sky, Blocked, Truncated, Missing, Unserved, Backface }
        internal struct Ray
        {
            internal Vector3 Direction, Radiance;
            internal float Distance;
            internal Kind Category;
        }

        internal sealed class TraceLog
        {
            internal readonly int[] Counts = new int[7];
            internal int SkyReads;
            internal string Mask;
        }

        // Normalized cosine quadrature. Unknown rays carry no measurement. If no ray
        // supports the texel, leave its packed contents untouched and return invalid.
        internal static bool Convolve(ProbeHalfAtlas atlas, int probe, int x, int y,
            Ray[] rays, Func<Ray, Vector3> sky, out TraceLog log)
        {
            log = new TraceLog();
            var mask = new char[rays.Length];
            var n = ProbeHalfAtlas.Normal(atlas.Interior, x, y);
            Vector3 sum = Vector3.zero;
            float denominator = 0;
            int backfaces = 0;
            for (int i = 0; i < rays.Length; ++i)
            {
                if (i < 32) { mask[i] = 'P'; continue; }
                Ray r = rays[i];
                int k = (int)r.Category;
                ++log.Counts[k];
                mask[i] = "HSBTMUK"[k];
                if (r.Category == Kind.Backface)
                {
                    // No radiance and no weight, so the geometry the probe sits in cannot darken
                    // the lobe by eating its denominator; the moments keep the shortened distance.
                    ++backfaces;
                    if (atlas.Channels == 4) continue;
                }
                else if (k > (int)Kind.Blocked) continue;
                float w = Mathf.Max(0, Vector3.Dot(n, r.Direction));
                if (w == 0) continue;
                denominator += w;
                if (atlas.Channels == 2)
                {
                    float d = r.Category == Kind.Backface ? r.Distance * BackfaceDistanceScale : r.Distance;
                    sum += w * new Vector3(d, d * d, 0);
                }
                else if (r.Category == Kind.Sky)
                {
                    ++log.SkyReads;
                    sum += w * sky(r);
                }
                else if (r.Category == Kind.Hit) sum += w * r.Radiance;
            }
            log.Mask = new string(mask);
            if (backfaces >= (int)((rays.Length - 32) * RandomRayBackfaceRatio)) return false;
            if (denominator == 0) return false;
            if (atlas.Channels == 4)
            {
                Vector3 estimator = sum / (2f * denominator);
                Vector3 encoded = EncodeEstimator(estimator);
                atlas.Store(probe, x, y, new Vector4(encoded.x, encoded.y, encoded.z, 1));
            }
            else
            {
                sum /= denominator;
                atlas.Store(probe, x, y, new Vector4(sum.x, sum.y, sum.z, 1));
            }
            return true;
        }

        internal static uint Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352du;
            x ^= x >> 15; x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        internal static float Hash01(uint x) => (float)(Hash(x) >> 8) * (1f / 16777216f);

        internal static Vector4 UniformQuaternion(uint seed)
        {
            uint baseSeed = seed * 4u;
            float u1 = Mathf.Clamp01(Hash01(baseSeed));
            float u2 = Hash01(baseSeed + 1u);
            float u3 = Hash01(baseSeed + 2u);
            float a = Mathf.Sqrt(1f - u1), b = Mathf.Sqrt(u1);
            float s2 = Mathf.Sin(2f * Mathf.PI * u2), c2 = Mathf.Cos(2f * Mathf.PI * u2);
            float s3 = Mathf.Sin(2f * Mathf.PI * u3), c3 = Mathf.Cos(2f * Mathf.PI * u3);
            return new Vector4(a * s2, a * c2, b * s3, b * c3);
        }

        internal static Vector3 Rotate(Vector3 v, Vector4 q)
        {
            Vector3 u = new Vector3(q.x, q.y, q.z);
            Vector3 t = 2f * Vector3.Cross(u, v);
            return v + q.w * t + Vector3.Cross(u, t);
        }

        internal static Vector3 Feedback(Vector3 albedo, Vector3 previousE) =>
            Vector3.Scale(Vector3.Min(albedo, Vector3.one * .9f), previousE) / Mathf.PI;

        // RTXGI's SampleDDGIIrradiance visibility: the Chebyshev bound only applies behind the
        // directional mean depth. A receiver in front of the mean is fully visible.
        internal static float ChebyshevVisibility(float mean, float meanSquare, float distance)
        {
            if (distance <= mean) return 1f;
            float variance = Mathf.Abs(mean * mean - meanSquare);
            float delta = mean - distance;
            float chebyshev = variance / (variance + delta * delta);
            return Mathf.Max(chebyshev * chebyshev * chebyshev, 0f);
        }

        // RTXGI's volume blend: 1 inside the box spanned by the outermost probes, fading to 0 one
        // spacing past it on each axis independently. The box may be rotated, so the receiver is
        // measured in volume space.
        internal static float VolumeWeight(Vector3 position, Vector3 center, Vector3 extents,
            Vector3 spacing, Quaternion rotation)
        {
            Vector3 local = Quaternion.Inverse(rotation) * (position - center);
            Vector3 delta = new Vector3(Mathf.Abs(local.x) - extents.x,
                Mathf.Abs(local.y) - extents.y,
                Mathf.Abs(local.z) - extents.z);
            if (delta.x < 0 && delta.y < 0 && delta.z < 0) return 1f;
            return (1 - Mathf.Clamp01(delta.x / spacing.x)) * (1 - Mathf.Clamp01(delta.y / spacing.y)) *
                (1 - Mathf.Clamp01(delta.z / spacing.z));
        }

        internal struct Data { internal Vector3 Offset; internal bool Active, Published; }
        // Y-up linear index: slices are Y planes, probes inside a slice are X-major.
        internal static int Index(Vector3Int p, Vector3Int counts) => p.x + counts.x * (p.z + counts.z * p.y);

        // Synthetic binary radial visibility fixture (not a production moment filter).
        internal static bool Query(ProbeHalfAtlas atlas, Data[] data, Vector3Int counts, Vector3Int cell,
            Vector3 fraction, float visibleRadius, out Vector3 color)
        {
            color = Vector3.zero;
            float total = 0;
            for (int corner = 0; corner < 8; ++corner)
            {
                var step = new Vector3Int(corner & 1, corner >> 1 & 1, corner >> 2);
                // RTXGI clamps a corner past the grid onto the boundary probe; its trilinear weight
                // then counts twice, so the axis total stays 1 instead of renormalising.
                Vector3Int coord = new Vector3Int(
                    Mathf.Clamp(cell.x + step.x, 0, counts.x - 1),
                    Mathf.Clamp(cell.y + step.y, 0, counts.y - 1),
                    Mathf.Clamp(cell.z + step.z, 0, counts.z - 1));
                int i = Index(coord, counts);
                var p = data[i];
                if (!p.Active || !p.Published || ((Vector3)step + p.Offset - fraction).magnitude > visibleRadius) continue;
                float w = (step.x == 0 ? 1 - fraction.x : fraction.x) *
                    (step.y == 0 ? 1 - fraction.y : fraction.y) * (step.z == 0 ? 1 - fraction.z : fraction.z);
                color += w * DecodeIrradianceRoot(atlas.Read(i, 3, 3));
                total += w;
            }
            if (total == 0) return false;
            color /= total; // average sqrt(E_est)
            color = Vector3.Scale(color, color) * (2f * Mathf.PI); // E
            color /= Mathf.PI; // Pgi, the radiance the material blends
            return true;
        }
    }
}
