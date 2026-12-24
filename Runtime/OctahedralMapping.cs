using UnityEngine;

namespace Farcard
{
    /// <summary>Maps view directions to atlas positions. Must match FarcardCommon.hlsl.</summary>
    public static class OctahedralMapping
    {
        /// <summary>Encodes a direction (object to viewer) into the 0-1 square.</summary>
        public static Vector2 Encode(Vector3 direction, bool fullSphere)
        {
            if (!fullSphere)
                direction.y = Mathf.Max(direction.y, 0f);

            float sum = Mathf.Abs(direction.x) + Mathf.Abs(direction.y) + Mathf.Abs(direction.z);
            var p = new Vector2(direction.x, direction.z) / sum;

            if (!fullSphere)
                return new Vector2(p.x + p.y, p.y - p.x) * 0.5f + new Vector2(0.5f, 0.5f);

            if (direction.y < 0f)
                p = Fold(p);
            return p * 0.5f + new Vector2(0.5f, 0.5f);
        }

        /// <summary>Decodes a 0-1 square position into a direction from the object to the viewer.</summary>
        public static Vector3 Decode(Vector2 uv, bool fullSphere)
        {
            Vector2 e = uv * 2f - Vector2.one;
            Vector2 p = fullSphere ? e : new Vector2(e.x - e.y, e.x + e.y) * 0.5f;
            float y = 1f - Mathf.Abs(p.x) - Mathf.Abs(p.y);
            if (fullSphere && y < 0f)
                p = Fold(p);
            return new Vector3(p.x, y, p.y).normalized;
        }

        /// <summary>Direction of the baked view at a grid cell.</summary>
        public static Vector3 ViewDirection(int x, int y, int grid, bool fullSphere)
        {
            return Decode(new Vector2(x, y) / (grid - 1), fullSphere);
        }

        /// <summary>Image axes of a viewer looking along -direction.</summary>
        public static void ViewBasis(Vector3 direction, out Vector3 right, out Vector3 up)
        {
            float lengthSquared = direction.x * direction.x + direction.z * direction.z;
            right = lengthSquared < 1e-8f
                ? Vector3.left
                : new Vector3(-direction.z, 0f, direction.x) / Mathf.Sqrt(lengthSquared);
            up = Vector3.Cross(right, direction);
        }

        static Vector2 Fold(Vector2 p)
        {
            return new Vector2(
                (1f - Mathf.Abs(p.y)) * (p.x >= 0f ? 1f : -1f),
                (1f - Mathf.Abs(p.x)) * (p.y >= 0f ? 1f : -1f));
        }
    }
}
