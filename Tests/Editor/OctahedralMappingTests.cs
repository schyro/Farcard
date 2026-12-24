using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Farcard.Editor.Tests
{
    public class OctahedralMappingTests
    {
        const float Tolerance = 1e-5f;

        static IEnumerable<Vector3> Directions()
        {
            foreach (int x in new[] { -1, 0, 1 })
                foreach (int y in new[] { -1, 0, 1 })
                    foreach (int z in new[] { -1, 0, 1 })
                        if (x != 0 || y != 0 || z != 0)
                            yield return new Vector3(x, y, z).normalized;

            var random = new System.Random(1234);
            for (int i = 0; i < 2000; i++)
            {
                var d = new Vector3(Next(random), Next(random), Next(random));
                if (d.sqrMagnitude > 0.01f)
                    yield return d.normalized;
            }
        }

        static float Next(System.Random random) => (float)(random.NextDouble() * 2.0 - 1.0);

        [TestCase(true)]
        [TestCase(false)]
        public void DecodeInvertsEncode(bool fullSphere)
        {
            foreach (Vector3 direction in Directions())
            {
                Vector3 d = direction;
                if (!fullSphere)
                {
                    d.y = Mathf.Abs(d.y);
                    d.Normalize();
                }

                Vector3 decoded = OctahedralMapping.Decode(OctahedralMapping.Encode(d, fullSphere), fullSphere);

                Assert.That(Vector3.Distance(decoded, d), Is.LessThan(Tolerance), d.ToString("F6"));
            }
        }

        [TestCase(2, true)]
        [TestCase(2, false)]
        [TestCase(5, true)]
        [TestCase(5, false)]
        [TestCase(12, true)]
        [TestCase(12, false)]
        public void ViewDirectionsAreUnitAndStayInTheirHemisphere(int grid, bool fullSphere)
        {
            for (int y = 0; y < grid; y++)
            {
                for (int x = 0; x < grid; x++)
                {
                    Vector3 d = OctahedralMapping.ViewDirection(x, y, grid, fullSphere);

                    Assert.That(d.magnitude, Is.EqualTo(1f).Within(Tolerance));
                    if (!fullSphere)
                        Assert.That(d.y, Is.GreaterThanOrEqualTo(-1e-6f));
                }
            }
        }

        [Test]
        public void ViewBasisIsOrthonormal()
        {
            foreach (Vector3 d in Directions())
                AssertOrthonormal(d);
        }

        [TestCase(1f)]
        [TestCase(-1f)]
        public void ViewBasisIsOrthonormalStraightUpAndDown(float y)
        {
            AssertOrthonormal(new Vector3(0f, y, 0f));
        }

        static void AssertOrthonormal(Vector3 direction)
        {
            OctahedralMapping.ViewBasis(direction, out Vector3 right, out Vector3 up);
            string message = direction.ToString("F6");

            Assert.That(right.magnitude, Is.EqualTo(1f).Within(Tolerance), message);
            Assert.That(up.magnitude, Is.EqualTo(1f).Within(Tolerance), message);
            Assert.That(Vector3.Dot(right, up), Is.EqualTo(0f).Within(Tolerance), message);
            Assert.That(Vector3.Dot(right, direction), Is.EqualTo(0f).Within(Tolerance), message);
            Assert.That(Vector3.Dot(up, direction), Is.EqualTo(0f).Within(Tolerance), message);
        }
    }
}
