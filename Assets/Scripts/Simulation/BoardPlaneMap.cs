using UnityEngine;

namespace Brick2Life.Simulation
{
    // Normalized top-left image coordinates. Corners are TL, TR, BR, BL.
    public readonly struct BoardPlaneMap
    {
        private readonly Matrix4x4 forward;

        private BoardPlaneMap(Matrix4x4 forward) => this.forward = forward;

        public static bool TryCreate(Vector2[] corners, out BoardPlaneMap map)
        {
            map = default;
            if (corners == null || corners.Length != 4) return false;
            for (int i = 0; i < 4; i++)
            {
                Vector2 point = corners[i];
                if (!(point.x >= 0 && point.x <= 1 && point.y >= 0 && point.y <= 1)) return false;
                Vector2 a = corners[(i + 1) % 4] - point;
                Vector2 b = corners[(i + 2) % 4] - corners[(i + 1) % 4];
                if (Cross(a, b) <= 0.0005f) return false;
            }

            Vector2 origin = corners[0];
            Vector2 horizontal = corners[1];
            Vector2 opposite = corners[2];
            Vector2 vertical = corners[3];
            Vector2 towardRight = horizontal - opposite;
            Vector2 towardBottom = vertical - opposite;
            Vector2 closure = origin + opposite - horizontal - vertical;
            float determinant = Cross(towardRight, towardBottom);
            float g = Cross(closure, towardBottom) / determinant;
            float h = Cross(towardRight, closure) / determinant;
            if (1 + g < 0.001f || 1 + h < 0.001f || 1 + g + h < 0.001f) return false;

            Vector2 u = horizontal * (1 + g) - origin;
            Vector2 v = vertical * (1 + h) - origin;
            var matrix = Matrix4x4.identity;
            matrix.SetRow(0, new Vector4(u.x, v.x, origin.x, 0));
            matrix.SetRow(1, new Vector4(u.y, v.y, origin.y, 0));
            matrix.SetRow(2, new Vector4(g, h, 1, 0));
            map = new BoardPlaneMap(matrix);
            return true;
        }

        public Vector2 Map(float u, float v)
        {
            Vector3 value = forward.MultiplyVector(new Vector3(u, v, 1));
            return new Vector2(value.x / value.z, value.y / value.z);
        }

        public bool TryUnmap(Vector2 imageUv, out float u, out float v)
        {
            u = v = 0;
            Matrix4x4 inverse = forward.inverse;
            Vector3 value = inverse.MultiplyVector(new Vector3(imageUv.x, imageUv.y, 1));
            if (Mathf.Abs(value.z) < 1e-6f || float.IsNaN(value.z)) return false;
            u = value.x / value.z;
            v = value.y / value.z;
            return !float.IsNaN(u) && !float.IsNaN(v);
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
