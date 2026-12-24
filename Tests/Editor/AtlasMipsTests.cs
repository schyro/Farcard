using NUnit.Framework;
using UnityEngine;

namespace Farcard.Editor.Tests
{
    public class AtlasMipsTests
    {
        [Test]
        public void DecodeNormalInvertsEncodeNormal()
        {
            const int steps = 36;
            for (int i = 0; i <= steps; i++)
            {
                for (int j = 0; j < steps * 2; j++)
                {
                    float polar = Mathf.PI * i / steps, azimuth = Mathf.PI * j / steps;
                    var n = new Vector3(Mathf.Sin(polar) * Mathf.Cos(azimuth), Mathf.Sin(polar) * Mathf.Sin(azimuth),
                        Mathf.Cos(polar));

                    Vector2 encoded = AtlasMips.EncodeNormal(n);

                    Assert.That(Mathf.Max(Mathf.Abs(encoded.x), Mathf.Abs(encoded.y)), Is.LessThanOrEqualTo(1.00001f));
                    Assert.That(Vector3.Distance(AtlasMips.DecodeNormal(encoded), n), Is.LessThan(1e-5f), n.ToString("F6"));
                }
            }
        }

        [TestCase(32, 4, 3)]
        [TestCase(96, 3, 4)]
        [TestCase(128, 8, 5)]
        [TestCase(160, 12, 6)]
        public void MipCountKeepsTilesWholeAndBlockAligned(int tileSize, int grid, int expected)
        {
            int count = AtlasMips.MipCount(tileSize, tileSize * grid);

            Assert.That(count, Is.EqualTo(expected));
            for (int mip = 0; mip < count; mip++)
            {
                Assert.That(tileSize % (1 << mip), Is.Zero);
                Assert.That((tileSize * grid >> mip) % 4, Is.Zero);
            }
            Assert.That(tileSize >> (count - 1), Is.GreaterThan(4));
        }

        [Test]
        public void BuildDoesNotMixNeighbouringViews()
        {
            const int tile = 32, size = tile * 2;
            var colors = new[] { Color.red, Color.green, Color.blue, Color.white };
            var albedo = new Vector4[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    albedo[y * size + x] = colors[y / tile * 2 + x / tile];

            AtlasMips.Level[] levels = AtlasMips.Build(albedo, new Vector4[size * size], size,
                AtlasMips.MipCount(tile, size), 0.5f);

            foreach (AtlasMips.Level level in levels)
            {
                int half = level.size / 2;
                for (int y = 0; y < level.size; y++)
                {
                    for (int x = 0; x < level.size; x++)
                    {
                        Vector4 expected = colors[y / half * 2 + x / half];
                        Vector4 actual = level.albedo[y * level.size + x];
                        actual.w = expected.w;   // coverage is rescaled per level

                        Assert.That((actual - expected).magnitude, Is.LessThan(1e-5f), $"size {level.size}, {x},{y}");
                    }
                }
            }
        }

        // Squared noise: plain averaging would push nearly every texel of the small mips below the cutoff.
        [Test]
        public void BuildKeepsTheCoveredShareOverMips()
        {
            const int size = 128;
            const float cutoff = 0.5f;
            var random = new System.Random(7);
            var albedo = new Vector4[size * size];
            for (int i = 0; i < albedo.Length; i++)
            {
                float value = (float)random.NextDouble();
                albedo[i] = new Vector4(1f, 1f, 1f, value * value);
            }

            AtlasMips.Level[] levels = AtlasMips.Build(albedo, new Vector4[size * size], size, 4, cutoff);

            float target = CoveredShare(levels[0], cutoff);
            for (int mip = 1; mip < levels.Length; mip++)
                Assert.That(CoveredShare(levels[mip], cutoff), Is.InRange(target, target + 0.02f), $"mip {mip}");
        }

        static float CoveredShare(AtlasMips.Level level, float cutoff)
        {
            int covered = 0;
            foreach (Vector4 texel in level.albedo)
                if (texel.w >= cutoff)
                    covered++;
            return covered / (float)level.albedo.Length;
        }
    }
}
