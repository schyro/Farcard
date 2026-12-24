using System.Threading.Tasks;
using UnityEngine;

namespace Farcard.Editor
{
    /// <summary>
    /// Builds atlas mips without mixing neighbouring views, and fills empty texels from coarser
    /// levels so that filtering and compression never pull in the background.
    /// </summary>
    public static class AtlasMips
    {
        public struct Level
        {
            public int size;
            public Vector4[] albedo;    // rgb, coverage
            public Vector4[] surface;   // octahedral normal, depth, smoothness
        }

        /// <summary>Levels that keep tiles whole and the atlas divisible into 4x4 compression blocks.</summary>
        public static int MipCount(int tileSize, int atlasSize)
        {
            int count = 1;
            while (tileSize % 2 == 0 && tileSize > 8 && atlasSize % 8 == 0)
            {
                tileSize /= 2;
                atlasSize /= 2;
                count++;
            }
            return count;
        }

        public static Level[] Build(Vector4[] albedo, Vector4[] surface, int size, int mipCount, float cutoff)
        {
            var levels = new Level[mipCount];
            levels[0] = new Level { size = size, albedo = albedo, surface = surface };
            for (int i = 1; i < mipCount; i++)
                levels[i] = Downsample(levels[i - 1]);

            FillFromAverage(levels[mipCount - 1]);
            for (int i = mipCount - 2; i >= 0; i--)
                FillFromCoarser(levels[i], levels[i + 1]);

            float target = CoveredFraction(levels[0], cutoff, 1f);
            for (int i = 1; i < mipCount; i++)
                PreserveCoverage(levels[i], cutoff, target);
            return levels;
        }

        static Level Downsample(Level source)
        {
            int size = source.size / 2;
            var result = new Level { size = size, albedo = new Vector4[size * size], surface = new Vector4[size * size] };
            Parallel.For(0, size, y =>
            {
                for (int x = 0; x < size; x++)
                {
                    Vector4 albedo = Vector4.zero, surface = Vector4.zero;
                    Vector3 normal = Vector3.zero;
                    float coverage = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        int index = (y * 2 + (k >> 1)) * source.size + x * 2 + (k & 1);
                        float w = source.albedo[index].w;
                        albedo += source.albedo[index] * w;
                        surface += source.surface[index] * w;
                        normal += DecodeNormal(source.surface[index]) * w;
                        coverage += w;
                    }

                    if (coverage > 0f)
                    {
                        // Same rule as in FarcardBake.compute: rough detail reflects less.
                        float length = Mathf.Clamp01(normal.magnitude / coverage);
                        albedo *= length / coverage;
                        surface /= coverage;
                        if (length > 1e-3f)
                        {
                            Vector2 encoded = EncodeNormal(normal);
                            surface.x = encoded.x;
                            surface.y = encoded.y;
                        }
                    }
                    albedo.w = coverage * 0.25f;
                    result.albedo[y * size + x] = albedo;
                    result.surface[y * size + x] = surface;
                }
            });
            return result;
        }

        public static Vector2 EncodeNormal(Vector3 n)
        {
            Vector2 p = new Vector2(n.x, n.y) / (Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z));
            return n.z >= 0f ? p : Fold(p);
        }

        public static Vector3 DecodeNormal(Vector2 e)
        {
            float z = 1f - Mathf.Abs(e.x) - Mathf.Abs(e.y);
            Vector2 p = z >= 0f ? e : Fold(e);
            return new Vector3(p.x, p.y, z).normalized;
        }

        static Vector2 Fold(Vector2 p)
        {
            return new Vector2(
                (1f - Mathf.Abs(p.y)) * (p.x >= 0f ? 1f : -1f),
                (1f - Mathf.Abs(p.x)) * (p.y >= 0f ? 1f : -1f));
        }

        static void FillFromCoarser(Level fine, Level coarse)
        {
            Parallel.For(0, fine.size, y =>
            {
                for (int x = 0; x < fine.size; x++)
                {
                    int index = y * fine.size + x;
                    if (fine.albedo[index].w > 0f)
                        continue;
                    int parent = y / 2 * coarse.size + x / 2;
                    Vector4 albedo = coarse.albedo[parent];
                    albedo.w = 0f;
                    fine.albedo[index] = albedo;
                    fine.surface[index] = coarse.surface[parent];
                }
            });
        }

        // The coarsest level has nothing below it. One atlas-wide average is close enough there.
        static void FillFromAverage(Level level)
        {
            Vector4 albedo = Vector4.zero, surface = Vector4.zero;
            float weight = 0f;
            for (int i = 0; i < level.albedo.Length; i++)
            {
                float w = level.albedo[i].w;
                albedo += level.albedo[i] * w;
                surface += level.surface[i] * w;
                weight += w;
            }
            if (weight <= 0f)
                return;

            albedo /= weight;
            surface /= weight;
            albedo.w = 0f;
            for (int i = 0; i < level.albedo.Length; i++)
            {
                if (level.albedo[i].w > 0f)
                    continue;
                level.albedo[i] = albedo;
                level.surface[i] = surface;
            }
        }

        static float CoveredFraction(Level level, float cutoff, float scale)
        {
            int covered = 0;
            foreach (Vector4 texel in level.albedo)
                if (texel.w * scale >= cutoff)
                    covered++;
            return covered / (float)level.albedo.Length;
        }

        static void PreserveCoverage(Level level, float cutoff, float target)
        {
            float low = 0.25f, high = 4f;
            for (int i = 0; i < 12; i++)
            {
                float middle = (low + high) * 0.5f;
                if (CoveredFraction(level, cutoff, middle) < target)
                    low = middle;
                else
                    high = middle;
            }
            for (int i = 0; i < level.albedo.Length; i++)
                level.albedo[i].w = Mathf.Clamp01(level.albedo[i].w * high);
        }
    }
}
