using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Farcard.Editor
{
    /// <summary>
    /// Fits eight horizontal strips to the silhouette of every baked view.
    /// Each strip keeps its first and last covered column out of 16, 4 bits each, so a view takes 8 bytes.
    /// </summary>
    /// <remarks>
    /// The shader blends the three views around the viewer and draws the union of their strips. So the
    /// strips of a single view need not cover anything on their own. For every triangle of views this
    /// class measures what has to be covered for all viewers inside it, then hands the edges out to the
    /// three views in a way that adds the least to the other triangles they belong to.
    /// </remarks>
    public static class StripBuilder
    {
        public const int StripCount = 8;
        public const int ColumnCount = 16;

        /// <summary>Closest viewer the strips are made for, in bounding radii. Must match FarcardCommon.hlsl.</summary>
        public const float MinViewerDistance = 5f;

        /// <summary>Lowest viewer the strips of a half sphere are made for, as direction.y. Must match FarcardCommon.hlsl.</summary>
        public const float LowestViewer = -0.25f;

        // First column 15 and last column 0: neutral when strips are merged with min and max.
        const uint EmptyStrip = 0x0F;

        const int StepsPerCell = 5;
        const float MinCoverage = 1f / 16f;

        // Above this roll between two sampled viewers, points could skip a strip.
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

        /// <summary>Horizontal range of every strip in half card widths. Empty when min is above max.</summary>
        public sealed class Coverage
        {
            public readonly float[] min = new float[StripCount];
            public readonly float[] max = new float[StripCount];

            public Coverage()
            {
                Array.Fill(min, float.MaxValue);
                Array.Fill(max, float.MinValue);
            }

            public void Add(int strip, float left, float right)
            {
                min[strip] = Mathf.Min(min[strip], left);
                max[strip] = Mathf.Max(max[strip], right);
            }
        }

        struct Frame
        {
            public Vector3 right, up, direction;
            public Vector2 halfSize;
        }

        /// <summary>Returns two packed values per view: strips 0-3 from the bottom, then strips 4-7.</summary>
        public static uint[] Build(Vector4[] albedo, Vector4[] surface, Input input)
        {
            int viewCount = input.grid * input.grid;
            var points = new Vector3[viewCount][];
            Parallel.For(0, viewCount, view => points[view] = CollectPoints(albedo, surface, input, view));

            var required = new Coverage[TriangleCount(input.grid)];
            Parallel.For(0, required.Length, triangle => required[triangle] = Measure(points, input, triangle));
            return Distribute(required, input.grid);
        }

        public static int TriangleCount(int grid)
        {
            return (grid - 1) * (grid - 1) * 2;
        }

        /// <summary>The three views the shader blends inside a triangle. Each grid cell has two triangles.</summary>
        public static void TriangleViews(int triangle, int grid, out int a, out int b, out int c)
        {
            int cell = triangle / 2;
            a = cell / (grid - 1) * grid + cell % (grid - 1);
            b = triangle % 2 == 0 ? a + 1 : a + grid;
            c = a + grid + 1;
        }

        /// <summary>Half size of the card for a viewer direction, in object units. Must match FarcardCommon.hlsl.</summary>
        public static Vector2 CardHalfSize(Vector3 direction, float cylinderRadius, float cylinderHalfHeight, int tileSize)
        {
            float horizontal = new Vector2(direction.x, direction.z).magnitude;
            return new Vector2(cylinderRadius, cylinderRadius * Mathf.Abs(direction.y) + cylinderHalfHeight * horizontal)
                * (1f + 4f / tileSize);
        }

        /// <summary>Gives every view strips whose union covers what each triangle requires.</summary>
        public static uint[] Distribute(Coverage[] required, int grid)
        {
            var packed = new uint[grid * grid * 2];
            var first = new int[required.Length];
            var last = new int[required.Length];
            for (int strip = 0; strip < StripCount; strip++)
            {
                for (int i = 0; i < required.Length; i++)
                {
                    uint bits = Pack(required[i].min[strip], required[i].max[strip]);
                    first[i] = (int)(bits & 0xF);
                    last[i] = ColumnCount - 1 - (int)(bits >> 4);   // mirrored, so that both edges are minimized
                }

                int[] left = DistributeEdge(first, grid), right = DistributeEdge(last, grid);
                for (int view = 0; view < left.Length; view++)
                {
                    uint bits = (uint)(left[view] | (ColumnCount - 1 - right[view]) << 4);
                    packed[view * 2 + strip / 4] |= bits << (strip % 4 * 8);
                }
            }
            return packed;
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

        // Finds one value per view so that the smallest value in each triangle is at most the required
        // one, and little smaller than that.
        static int[] DistributeEdge(int[] required, int grid)
        {
            var trianglesOfView = new List<int>[grid * grid];
            for (int view = 0; view < trianglesOfView.Length; view++)
                trianglesOfView[view] = new List<int>(6);
            var order = new int[required.Length];
            var views = new int[3];
            for (int triangle = 0; triangle < required.Length; triangle++)
            {
                order[triangle] = triangle;
                TriangleViews(triangle, grid, out views[0], out views[1], out views[2]);
                foreach (int view in views)
                    trianglesOfView[view].Add(triangle);
            }

            // No view starts with more than any of its triangles asks for.
            var values = new int[trianglesOfView.Length];
            for (int view = 0; view < values.Length; view++)
                foreach (int triangle in trianglesOfView[view])
                    values[view] = Mathf.Max(values[view], required[triangle]);

            // The widest demands go first, because they often settle their neighbours too.
            Array.Sort(order, (a, b) => required[a] != required[b] ? required[a].CompareTo(required[b]) : a.CompareTo(b));
            foreach (int triangle in order)
            {
                if (Smallest(values, triangle, grid) <= required[triangle])
                    continue;

                TriangleViews(triangle, grid, out views[0], out views[1], out views[2]);
                int bestView = views[0], bestCost = int.MaxValue;
                foreach (int view in views)
                {
                    int cost = 0;
                    foreach (int other in trianglesOfView[view])
                        cost += Mathf.Max(0, Mathf.Min(Smallest(values, other, grid), required[other]) - required[triangle]);
                    if (cost < bestCost)
                        (bestView, bestCost) = (view, cost);
                }
                values[bestView] = required[triangle];
            }
            return values;
        }

        static int Smallest(int[] values, int triangle, int grid)
        {
            TriangleViews(triangle, grid, out int a, out int b, out int c);
            return Mathf.Min(values[a], Mathf.Min(values[b], values[c]));
        }

        static Vector3[] CollectPoints(Vector4[] albedo, Vector4[] surface, Input input, int view)
        {
            int atlasSize = input.grid * input.tileSize;
            int viewX = view % input.grid, viewY = view / input.grid;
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

        // Projects the points of the three views for viewers all over their triangle.
        static Coverage Measure(Vector3[][] points, Input input, int triangle)
        {
            int cell = triangle / 2;
            var corner = new Vector2(cell % (input.grid - 1), cell / (input.grid - 1));
            var frames = new List<Frame>();
            var previous = new Frame[StepsPerCell + 1];
            float rotation = 0f;
            for (int i = 0; i <= StepsPerCell; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    Vector2 offset = new Vector2(i, j) / StepsPerCell;
                    if (triangle % 2 == 1)
                        offset = new Vector2(offset.y, offset.x);
                    Vector3 direction = OctahedralMapping.Decode((corner + offset) / (input.grid - 1), input.fullSphere);
                    Frame frame = CreateFrame(direction, input);
                    if (j > 0)
                        rotation = Mathf.Max(rotation, Rotation(frame, frames[frames.Count - 1]));
                    if (j < i)
                        rotation = Mathf.Max(rotation, Rotation(frame, previous[j]));
                    previous[j] = frame;
                    frames.Add(frame);
                }
            }

            // Viewers below the horizon use the lowest views of a half sphere.
            if (!input.fullSphere)
            {
                int count = frames.Count;
                for (int i = 0; i < count; i++)
                {
                    Vector3 d = frames[i].direction;
                    if (d.y > 1e-4f)
                        continue;
                    for (int step = 1; step <= 3; step++)
                    {
                        float y = LowestViewer * step / 3f;
                        float scale = Mathf.Sqrt(1f - y * y) / new Vector2(d.x, d.z).magnitude;
                        frames.Add(CreateFrame(new Vector3(d.x * scale, y, d.z * scale), input));
                    }
                }
            }

            float texel = Mathf.Max(input.halfTile.x, input.halfTile.y) / input.tileSize;
            float margin = texel + input.radius * Mathf.Pow(Mathf.Min(rotation, MaxFrameRotation), 2f) / 8f;
            var result = new Coverage();
            TriangleViews(triangle, input.grid, out int a, out int b, out int c);
            foreach (int view in new[] { a, b, c })
            {
                foreach (Frame frame in frames)
                {
                    if (rotation > MaxFrameRotation)
                        AddDisc(points[view], frame, margin, input.radius, result);
                    else
                        AddPoints(points[view], frame, margin, input.radius, result);
                }
            }
            return result;
        }

        // Every point is projected for a viewer at infinity and for the closest one.
        static void AddPoints(Vector3[] points, Frame frame, float margin, float radius, Coverage result)
        {
            float closest = MinViewerDistance * radius;
            foreach (Vector3 point in points)
            {
                float u = Vector3.Dot(point, frame.right), v = Vector3.Dot(point, frame.up);
                float scale = closest / (closest - Vector3.Dot(point, frame.direction));
                AddRange(Mathf.Min(u, u * scale) - margin, Mathf.Max(u, u * scale) + margin,
                    Mathf.Min(v, v * scale) - margin, Mathf.Max(v, v * scale) + margin, frame.halfSize, result);
            }
        }

        // Around the pole the image rolls freely, so the strips cover the disc the points sweep.
        static void AddDisc(Vector3[] points, Frame frame, float margin, float radius, Coverage result)
        {
            if (points.Length == 0)
                return;

            float closest = MinViewerDistance * radius;
            float reach = 0f;
            foreach (Vector3 point in points)
            {
                float u = Vector3.Dot(point, frame.right), v = Vector3.Dot(point, frame.up);
                float scale = Mathf.Max(1f, closest / (closest - Vector3.Dot(point, frame.direction)));
                reach = Mathf.Max(reach, (u * u + v * v) * scale * scale);
            }

            reach = Mathf.Sqrt(reach) + margin;
            for (int strip = 0; strip < StripCount; strip++)
            {
                float bottom = (strip / (StripCount * 0.5f) - 1f) * frame.halfSize.y;
                float top = ((strip + 1) / (StripCount * 0.5f) - 1f) * frame.halfSize.y;
                float nearest = bottom > 0f ? bottom : top < 0f ? -top : 0f;
                if (nearest >= reach)
                    continue;
                float half = Mathf.Sqrt(reach * reach - nearest * nearest) / frame.halfSize.x;
                result.Add(strip, -half, half);
            }
        }

        static void AddRange(float left, float right, float bottom, float top, Vector2 halfSize, Coverage result)
        {
            int first = Mathf.Clamp((int)((bottom / halfSize.y * 0.5f + 0.5f) * StripCount), 0, StripCount - 1);
            int last = Mathf.Clamp((int)((top / halfSize.y * 0.5f + 0.5f) * StripCount), 0, StripCount - 1);
            for (int strip = first; strip <= last; strip++)
                result.Add(strip, left / halfSize.x, right / halfSize.x);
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
