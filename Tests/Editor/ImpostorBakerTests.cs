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

        static Material CreateMaterialAsset(string path)
        {
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        static Object[] Parts(ImpostorAsset asset) => new Object[]
        {
            asset.albedoAtlas, asset.surfaceAtlas, asset.stripTexture, asset.stripMesh, asset.quadMesh, asset.material,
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
