using NUnit.Framework;
using UnityEngine;

namespace Farcard.Editor.Tests
{
    public class StripBuilderTests
    {
        const float Column = 2f / StripBuilder.ColumnCount;
        const float Tolerance = 1e-6f;

        static float Range(System.Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

        [Test]
        public void UnpackedRangeContainsPackedRangeWithinOneColumn()
        {
            var random = new System.Random(42);
            for (int i = 0; i < 10000; i++)
            {
                float a = Range(random, -1.5f, 1.5f), b = Range(random, -1.5f, 1.5f);
                AssertRoundTrip(Mathf.Min(a, b), Mathf.Max(a, b), i % StripBuilder.StripCount);
            }
        }

        [TestCase(-1f, 1f)]
        [TestCase(0f, 0f)]
        [TestCase(-1f, -1f)]
        [TestCase(1f, 1f)]
        [TestCase(-0.125f, 0.125f)]
        [TestCase(1.2f, 1.4f)]
        [TestCase(-1.4f, -1.2f)]
        public void UnpackedRangeContainsBoundaryRange(float min, float max)
        {
            AssertRoundTrip(min, max, 5);
        }

        static void AssertRoundTrip(float min, float max, int strip)
        {
            uint bits = StripBuilder.Pack(min, max) << (strip % 4 * 8);
            bool covered = StripBuilder.Unpack(strip < 4 ? bits : 0, strip < 4 ? 0 : bits, strip,
                out float left, out float right);
            float clampedMin = Mathf.Clamp(min, -1f, 1f), clampedMax = Mathf.Clamp(max, -1f, 1f);
            string message = $"[{min}, {max}] became [{left}, {right}]";

            Assert.That(covered, Is.True, message);
            Assert.That(left, Is.InRange(clampedMin - Column - Tolerance, clampedMin + Tolerance), message);
            Assert.That(right, Is.InRange(clampedMax - Tolerance, clampedMax + Column + Tolerance), message);
        }

        [Test]
        public void EmptyRangeStaysEmpty()
        {
            var coverage = new StripBuilder.Coverage();
            uint bits = StripBuilder.Pack(coverage.min[0], coverage.max[0]);

            Assert.That(StripBuilder.Unpack(bits, 0, 0, out _, out _), Is.False);
        }

        [TestCase(2)]
        [TestCase(4)]
        [TestCase(12)]
        public void TriangleViewsAreDistinctAndInRange(int grid)
        {
            for (int triangle = 0; triangle < StripBuilder.TriangleCount(grid); triangle++)
            {
                StripBuilder.TriangleViews(triangle, grid, out int a, out int b, out int c);

                Assert.That(new[] { a, b, c }, Is.All.InRange(0, grid * grid - 1));
                Assert.That(new[] { a, b, c }, Is.Unique);
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void DistributedStripsCoverWhatEveryTriangleRequires(int seed)
        {
            const int grid = 6;
            var random = new System.Random(seed);
            var required = new StripBuilder.Coverage[StripBuilder.TriangleCount(grid)];
            for (int triangle = 0; triangle < required.Length; triangle++)
            {
                required[triangle] = new StripBuilder.Coverage();
                for (int strip = 0; strip < StripBuilder.StripCount; strip++)
                {
                    if (random.Next(4) == 0)
                        continue;
                    float a = Range(random, -1.2f, 1.2f), b = Range(random, -1.2f, 1.2f);
                    required[triangle].Add(strip, Mathf.Min(a, b), Mathf.Max(a, b));
                }
            }

            uint[] packed = StripBuilder.Distribute(required, grid);

            Assert.That(packed.Length, Is.EqualTo(grid * grid * 2));
            for (int triangle = 0; triangle < required.Length; triangle++)
            {
                for (int strip = 0; strip < StripBuilder.StripCount; strip++)
                {
                    float min = required[triangle].min[strip], max = required[triangle].max[strip];
                    if (min > max)
                        continue;
                    Merge(packed, grid, triangle, strip, out float left, out float right);
                    string message = $"triangle {triangle}, strip {strip}";

                    Assert.That(left, Is.LessThanOrEqualTo(Mathf.Clamp(min, -1f, 1f) + Tolerance), message);
                    Assert.That(right, Is.GreaterThanOrEqualTo(Mathf.Clamp(max, -1f, 1f) - Tolerance), message);
                }
            }
        }

        // Every view shows a flat disc through the center, so a viewer at a triangle corner must see
        // all texels of that corner's disc inside the merged strips.
        [TestCase(true)]
        [TestCase(false)]
        public void BuiltStripsCoverTheDiscAtTriangleCorners(bool fullSphere)
        {
            StripBuilder.Input input = DiscInput(fullSphere);
            uint[] packed = BuildDisc(input);

            for (int triangle = 0; triangle < StripBuilder.TriangleCount(input.grid); triangle++)
            {
                StripBuilder.TriangleViews(triangle, input.grid, out int a, out int b, out int c);
                foreach (int view in new[] { a, b, c })
                {
                    Vector3 direction = OctahedralMapping.ViewDirection(
                        view % input.grid, view / input.grid, input.grid, fullSphere);
                    Vector2 half = StripBuilder.CardHalfSize(
                        direction, input.cylinderRadius, input.cylinderHalfHeight, input.tileSize);
                    for (int y = 0; y < input.tileSize; y++)
                    {
                        for (int x = 0; x < input.tileSize; x++)
                        {
                            if (!InDisc(x, y, input.tileSize))
                                continue;
                            float u = TexelCenter(x, input.tileSize) / half.x;
                            float v = TexelCenter(y, input.tileSize) / half.y;
                            int strip = (int)((v * 0.5f + 0.5f) * StripBuilder.StripCount);
                            Merge(packed, input.grid, triangle, strip, out float left, out float right);

                            Assert.That(u, Is.InRange(left - Tolerance, right + Tolerance),
                                $"triangle {triangle}, view {view}, texel {x},{y}");
                        }
                    }
                }
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void BuiltStripsFarFromTheDiscStayEmpty(bool fullSphere)
        {
            StripBuilder.Input input = DiscInput(fullSphere);
            uint[] packed = BuildDisc(input);

            for (int view = 0; view < input.grid * input.grid; view++)
                foreach (int strip in new[] { 0, StripBuilder.StripCount - 1 })
                    Assert.That(StripBuilder.Unpack(packed[view * 2], packed[view * 2 + 1], strip, out _, out _),
                        Is.False, $"view {view}, strip {strip}");
        }

        // Merges like MergedStrip in FarcardCommon.hlsl: the edges of a single view may be inverted
        // and still count, so Unpack's return value is ignored.
        static void Merge(uint[] packed, int grid, int triangle, int strip, out float left, out float right)
        {
            StripBuilder.TriangleViews(triangle, grid, out int a, out int b, out int c);
            left = float.MaxValue;
            right = float.MinValue;
            foreach (int view in new[] { a, b, c })
            {
                StripBuilder.Unpack(packed[view * 2], packed[view * 2 + 1], strip, out float min, out float max);
                left = Mathf.Min(left, min);
                right = Mathf.Max(right, max);
            }
        }

        static StripBuilder.Input DiscInput(bool fullSphere) => new StripBuilder.Input
        {
            grid = 4,
            tileSize = 32,
            fullSphere = fullSphere,
            halfTile = Vector2.one,
            radius = 1f,
            cylinderRadius = 1f,
            cylinderHalfHeight = 1f,
        };

        static float TexelCenter(int i, int tileSize) => (i + 0.5f) / tileSize * 2f - 1f;

        static bool InDisc(int x, int y, int tileSize) =>
            new Vector2(TexelCenter(x, tileSize), TexelCenter(y, tileSize)).magnitude <= 0.5f;

        static uint[] BuildDisc(StripBuilder.Input input)
        {
            int size = input.grid * input.tileSize;
            var albedo = new Vector4[size * size];
            var surface = new Vector4[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (InDisc(x % input.tileSize, y % input.tileSize, input.tileSize))
                        albedo[y * size + x] = Vector4.one;
                    surface[y * size + x] = new Vector4(0f, 0f, 0.5f, 0f);   // depth of the center plane
                }
            }
            return StripBuilder.Build(albedo, surface, input);
        }
    }
}
