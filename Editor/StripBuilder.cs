using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Farcard.Editor
{
    /// <summary>
    /// Fits eight horizontal strips to the silhouette of every baked view.
    /// Each strip keeps its first and last covered column out of 16, 4 bits each, so a view takes 8 bytes.
    /// </summary>
    /// <remarks>
    /// A baked view is also used for viewers around its own direction, where the silhouette differs.
    /// Its texels are therefore turned back into points with the baked depth and projected for the
    /// whole range of directions that use the view. The strips cover all of them.
    /// </remarks>
    public static class StripBuilder
    {
        public const int StripCount = 8;
        public const int ColumnCount = 16;

        // First column 15 and last column 0: neutral when strips are merged with min and max.
        const uint EmptyStrip = 0x0F;

        const int StepsPerCell = 4;
        const float MinCoverage = 1f / 16f;

        // Between two sampled viewers a point must not skip a strip. Above this roll it could.
        const float MaxFrameRotation = 0.15f;

        public struct Input
        {
            public int grid;
            public int tileSize;
            public bool fullSphere;
            public Vector2 halfTile;
            public float radius;
            public float cylinderRadius;
            public float cylinderHalfHeight;
        }

        struct Frame
        {
            public Vector3 right, up, direction;
            public Vector2 halfSize;
        }

        /// <summary>Returns two packed values per view: strips 0-3 from the bottom, then strips 4-7.</summary>
        public static uint[] Build(Vector4[] albedo, Vector4[] surface, Input input)
        {
            var packed = new uint[input.grid * input.grid * 2];
            Parallel.For(0, input.grid * input.grid, view =>
            {
                int x = view % input.grid, y = view / input.grid;
                Vector3[] points = CollectPoints(albedo, surface, input, x, y);
                var min = new float[StripCount];
                var max = new float[StripCount];
                Array.Fill(min, float.MaxValue);
                Array.Fill(max, float.MinValue);

                for (int cellY = -1; cellY <= 0; cellY++)
                    for (int cellX = -1; cellX <= 0; cellX++)
                        AddCell(points, input, x, y, cellX, cellY, min, max);

                for (int strip = 0; strip < StripCount; strip++)
                    packed[view * 2 + strip / 4] |= Pack(min[strip], max[strip]) << (strip % 4 * 8);
            });
            return packed;
        }

        /// <summary>Half size of the card for a viewer direction, in object units. Must match FarcardCommon.hlsl.</summary>
        public static Vector2 CardHalfSize(Vector3 direction, float cylinderRadius, float cylinderHalfHeight, int tileSize)
        {
            float horizontal = new Vector2(direction.x, direction.z).magnitude;
            return new Vector2(cylinderRadius, cylinderRadius * Mathf.Abs(direction.y) + cylinderHalfHeight * horizontal)
                * (1f + 4f / tileSize);
        }

        /// <summary>Packs a horizontal range in -1 to 1 into 4 + 4 bits, rounded outwards.</summary>
        public static uint Pack(float min, float max)
        {
            if (min > max)
                return EmptyStrip;
            int first = Mathf.Clamp(Mathf.FloorToInt((min * 0.5f + 0.5f) * ColumnCount), 0, ColumnCount - 1);
            int last = Mathf.Clamp(Mathf.CeilToInt((max * 0.5f + 0.5f) * ColumnCount) - 1, first, ColumnCount - 1);
            return (uint)(first | last << 4);
        }

        /// <summary>Reads a strip back as a range in -1 to 1. Returns false for an empty strip.</summary>
        public static bool Unpack(uint low, uint high, int strip, out float min, out float max)
        {
            uint bits = (strip < 4 ? low : high) >> (strip % 4 * 8) & 0xFF;
            int first = (int)(bits & 0xF), last = (int)(bits >> 4);
            min = first / (ColumnCount * 0.5f) - 1f;
            max = (last + 1) / (ColumnCount * 0.5f) - 1f;
            return last >= first;
        }

        static Vector3[] CollectPoints(Vector4[] albedo, Vector4[] surface, Input input, int viewX, int viewY)
        {
            int atlasSize = input.grid * input.tileSize;
            Vector3 direction = OctahedralMapping.ViewDirection(viewX, viewY, input.grid, input.fullSphere);
            OctahedralMapping.ViewBasis(direction, out Vector3 right, out Vector3 up);

            var points = new Vector3[input.tileSize * input.tileSize];
            int count = 0;
            for (int y = 0; y < input.tileSize; y++)
            {
                for (int x = 0; x < input.tileSize; x++)
                {
                    int index = (viewY * input.tileSize + y) * atlasSize + viewX * input.tileSize + x;
                    if (albedo[index].w < MinCoverage)
                        continue;
                    float u = ((x + 0.5f) / input.tileSize * 2f - 1f) * input.halfTile.x;
                    float v = ((y + 0.5f) / input.tileSize * 2f - 1f) * input.halfTile.y;
                    points[count++] = right * u + up * v + direction * ((surface[index].z * 2f - 1f) * input.radius);
                }
            }
            Array.Resize(ref points, count);
            return points;
        }

        // Projects the points for the viewers inside one of the four grid cells that touch the view.
        static void AddCell(Vector3[] points, Input input, int viewX, int viewY, int cellX, int cellY, float[] min, float[] max)
        {
            if (viewX + cellX < 0 || viewY + cellY < 0 || viewX + cellX + 1 >= input.grid || viewY + cellY + 1 >= input.grid)
                return;

            var frames = new Frame[(StepsPerCell + 1) * (StepsPerCell + 1)];
            float rotation = 0f;
            for (int j = 0; j <= StepsPerCell; j++)
            {
                for (int i = 0; i <= StepsPerCell; i++)
                {
                    int index = j * (StepsPerCell + 1) + i;
                    var uv = new Vector2(viewX + cellX + i / (float)StepsPerCell, viewY + cellY + j / (float)StepsPerCell);
                    frames[index] = CreateFrame(OctahedralMapping.Decode(uv / (input.grid - 1), input.fullSphere), input);
                    if (i > 0)
                        rotation = Mathf.Max(rotation, Rotation(frames[index], frames[index - 1]));
                    if (j > 0)
                        rotation = Mathf.Max(rotation, Rotation(frames[index], frames[index - StepsPerCell - 1]));
                }
            }

            // Half a texel, plus how far a point can bulge out between two sampled viewers.
            float texel = Mathf.Max(input.halfTile.x, input.halfTile.y) / input.tileSize;
            float margin = texel + input.radius * Mathf.Min(rotation, MaxFrameRotation) * Mathf.Min(rotation, MaxFrameRotation) / 8f;

            for (int j = 0; j <= StepsPerCell; j++)
            {
                for (int i = 0; i <= StepsPerCell; i++)
                {
                    // Only the triangles that blend this view: the other two corners of the square do not.
                    int offsetX = cellX * StepsPerCell + i, offsetY = cellY * StepsPerCell + j;
                    if (Mathf.Abs(offsetX - offsetY) > StepsPerCell)
                        continue;

                    Frame frame = frames[j * (StepsPerCell + 1) + i];
                    if (rotation > MaxFrameRotation)
                        AddDisc(points, frame, margin, min, max);
                    else
                        AddPoints(points, frame, margin, min, max);
                }
            }
        }

        static void AddPoints(Vector3[] points, Frame frame, float margin, float[] min, float[] max)
        {
            foreach (Vector3 point in points)
            {
                float u = Vector3.Dot(point, frame.right), v = Vector3.Dot(point, frame.up);
                AddRange(u - margin, u + margin, v - margin, v + margin, frame.halfSize, min, max);
            }
        }

        // Around the pole the image rolls freely, so the strips cover the disc the points sweep.
        static void AddDisc(Vector3[] points, Frame frame, float margin, float[] min, float[] max)
        {
            float radius = 0f;
            foreach (Vector3 point in points)
            {
                float u = Vector3.Dot(point, frame.right), v = Vector3.Dot(point, frame.up);
                radius = Mathf.Max(radius, u * u + v * v);
            }
            if (points.Length == 0)
                return;

            radius = Mathf.Sqrt(radius) + margin;
            for (int strip = 0; strip < StripCount; strip++)
            {
                float bottom = (strip / (StripCount * 0.5f) - 1f) * frame.halfSize.y;
                float top = ((strip + 1) / (StripCount * 0.5f) - 1f) * frame.halfSize.y;
                float nearest = bottom > 0f ? bottom : top < 0f ? -top : 0f;
                if (nearest >= radius)
                    continue;
                float half = Mathf.Sqrt(radius * radius - nearest * nearest) / frame.halfSize.x;
                min[strip] = Mathf.Min(min[strip], -half);
                max[strip] = Mathf.Max(max[strip], half);
            }
        }

        static void AddRange(float left, float right, float bottom, float top, Vector2 halfSize, float[] min, float[] max)
        {
            int first = Mathf.Clamp((int)((bottom / halfSize.y * 0.5f + 0.5f) * StripCount), 0, StripCount - 1);
            int last = Mathf.Clamp((int)((top / halfSize.y * 0.5f + 0.5f) * StripCount), 0, StripCount - 1);
            for (int strip = first; strip <= last; strip++)
            {
                min[strip] = Mathf.Min(min[strip], left / halfSize.x);
                max[strip] = Mathf.Max(max[strip], right / halfSize.x);
            }
        }

        static Frame CreateFrame(Vector3 direction, Input input)
        {
            var frame = new Frame
            {
                direction = direction,
                halfSize = CardHalfSize(direction, input.cylinderRadius, input.cylinderHalfHeight, input.tileSize),
            };
            OctahedralMapping.ViewBasis(direction, out frame.right, out frame.up);
            return frame;
        }

        // Angle of the rotation between two frames, from the trace of the rotation matrix.
        static float Rotation(Frame a, Frame b)
        {
            float trace = Vector3.Dot(a.right, b.right) + Vector3.Dot(a.up, b.up) + Vector3.Dot(a.direction, b.direction);
            return Mathf.Acos(Mathf.Clamp((trace - 1f) * 0.5f, -1f, 1f));
        }
    }
}
