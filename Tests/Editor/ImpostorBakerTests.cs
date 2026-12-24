using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Farcard.Editor.Tests
{
    public class ImpostorBakerTests
    {
        const string Folder = "Assets/FarcardTests_Temp";
        const string AssetPath = Folder + "/Cube_Impostor.asset";
        const string OtherPath = Folder + "/Other.mat";

        static readonly BakeSettings Settings = new BakeSettings { grid = 4, tileSize = 32, superSample = 2 };

        GameObject source;

        [OneTimeSetUp]
        public void RequireGraphics()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Baking needs a graphics device.");
        }

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder))
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
            source = GameObject.CreatePrimitive(PrimitiveType.Cube);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(source);
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void BakeCreatesAllSubAssets()
        {
            ImpostorAsset asset = ImpostorBaker.Bake(source, Settings, AssetPath);

            foreach (Object part in Parts(asset))
            {
                Assert.That(part != null, Is.True);
                Assert.That(AssetDatabase.GetAssetPath(part), Is.EqualTo(AssetPath), part.name);
            }
        }

        [Test]
        public void RebakeKeepsIdsAndLeavesNeighboursAlone()
        {
            Material neighbour = CreateMaterialAsset(OtherPath);
            string[] before = Ids(ImpostorBaker.Bake(source, Settings, AssetPath));
            byte[] bytes = File.ReadAllBytes(OtherPath);

            // A dirty neighbour shows whether the bake saves more than its own file.
            neighbour.color = Color.red;
            EditorUtility.SetDirty(neighbour);
            string[] after = Ids(ImpostorBaker.Bake(source, Settings, AssetPath));

            Assert.That(after, Is.EqualTo(before));
            Assert.That(File.ReadAllBytes(OtherPath), Is.EqualTo(bytes));
        }

        [Test]
        public void BakeOntoAnotherAssetThrowsAndLeavesItAlone()
        {
            CreateMaterialAsset(OtherPath);
            byte[] bytes = File.ReadAllBytes(OtherPath);

            Assert.Throws<InvalidOperationException>(() => ImpostorBaker.Bake(source, Settings, OtherPath));
            Assert.That(File.ReadAllBytes(OtherPath), Is.EqualTo(bytes));
        }

        [Test]
        public void BakeWithoutMeshRenderersThrows()
        {
            Object.DestroyImmediate(source);
            source = new GameObject("Empty");

            Assert.Throws<InvalidOperationException>(() => ImpostorBaker.Bake(source, Settings, AssetPath));
        }

        [Test]
        public void CardHasStripsAndTheWholeCardAsMeshLods()
        {
            Mesh mesh = ImpostorBaker.Bake(source, Settings, AssetPath).mesh;

            Assert.That(mesh.lodCount, Is.EqualTo(2));
            Assert.That(mesh.GetLod(0, 0).indexCount, Is.EqualTo(StripBuilder.StripCount * 6));
            Assert.That(mesh.GetLod(0, 1).indexCount, Is.EqualTo(6));
        }

        // The first level lacks a side that the second one has, so drawing both would close the hole.
        [Test]
        public void OnlyTheFirstMeshLodIsBaked()
        {
            var filter = source.GetComponent<MeshFilter>();
            int[] cube = filter.sharedMesh.triangles;
            int[] open = cube[6..];
            Mesh mesh = Object.Instantiate(filter.sharedMesh);
            filter.sharedMesh = mesh;
            mesh.triangles = open;
            Color32[] expected = ReadAtlas(ImpostorBaker.Bake(source, Settings, AssetPath).albedoAtlas);

            var both = new int[open.Length + cube.Length];
            open.CopyTo(both, 0);
            cube.CopyTo(both, open.Length);
            mesh.triangles = both;
            mesh.lodCount = 2;
            mesh.SetLods(new[]
            {
                new MeshLodRange { indexStart = 0, indexCount = (uint)open.Length },
                new MeshLodRange { indexStart = (uint)open.Length, indexCount = (uint)cube.Length },
            }, 0);
            Color32[] actual = ReadAtlas(ImpostorBaker.Bake(source, Settings, AssetPath).albedoAtlas);
            Object.DestroyImmediate(mesh);

            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void SimpleLitWithoutSpecularIsBakedMatte()
        {
            var material = new Material(Shader.Find("Universal Render Pipeline/Simple Lit"));
            source.GetComponent<MeshRenderer>().sharedMaterial = material;
            material.DisableKeyword("_SPECULAR_COLOR");
            Color32[] matte = ReadAtlas(ImpostorBaker.Bake(source, Settings, AssetPath).surfaceAtlas);
            bool untouched = !material.IsKeywordEnabled("_SPECULAR_COLOR");

            material.EnableKeyword("_SPECULAR_COLOR");
            material.SetColor("_SpecColor", new Color(1f, 1f, 1f, 0.5f));
            Color32[] glossy = ReadAtlas(ImpostorBaker.Bake(source, Settings, AssetPath).surfaceAtlas);
            Object.DestroyImmediate(material);

            Assert.That(untouched, Is.True);
            Assert.That(Array.ConvertAll(matte, c => (int)c.a), Is.All.LessThan(4));
            Assert.That(Array.ConvertAll(glossy, c => (int)c.a), Has.Some.InRange(120, 136));
        }

        // The atlas is not readable, so it is copied through the GPU.
        static Color32[] ReadAtlas(Texture2D atlas)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture target = RenderTexture.GetTemporary(atlas.width, atlas.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(atlas, target);
            RenderTexture.active = target;
            var copy = new Texture2D(atlas.width, atlas.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, atlas.width, atlas.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            Color32[] pixels = copy.GetPixels32();
            Object.DestroyImmediate(copy);
            return pixels;
        }

        static Material CreateMaterialAsset(string path)
        {
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        static Object[] Parts(ImpostorAsset asset) => new Object[]
        {
            asset.albedoAtlas, asset.surfaceAtlas, asset.stripTexture, asset.mesh, asset.material,
        };

        static string[] Ids(ImpostorAsset asset)
        {
            return Array.ConvertAll(Parts(asset), part =>
            {
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(part, out string guid, out long id), Is.True);
                return $"{guid}:{id}";
            });
        }
    }
}
