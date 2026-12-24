using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Farcard.Editor.Tests
{
    /// <summary>AddLod only needs the card mesh and material, so these run without baking.</summary>
    public class ImpostorSetupTests
    {
        GameObject target;
        ImpostorAsset asset;
        int undoGroup;

        [SetUp]
        public void SetUp()
        {
            Undo.IncrementCurrentGroup();
            undoGroup = Undo.GetCurrentGroup();
            target = GameObject.CreatePrimitive(PrimitiveType.Cube);
            asset = ScriptableObject.CreateInstance<ImpostorAsset>();
            asset.mesh = new Mesh();
            asset.material = new Material(Shader.Find("Farcard/Impostor"));
        }

        [TearDown]
        public void TearDown()
        {
            // The test runner undoes what is left on the stack, which would bring the target back into the open scene.
            Undo.RevertAllDownToGroup(undoGroup);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(asset.mesh);
            Object.DestroyImmediate(asset.material);
            Object.DestroyImmediate(asset);
        }

        [Test]
        public void AddLodWithoutGroupCreatesTwoLevels()
        {
            Assert.That(ImpostorSetup.AddLod(target, asset), Is.True);

            Assert.That(target.GetComponent<LODGroup>().GetLODs().Length, Is.EqualTo(2));
        }

        [TestCase(0.2f)]
        [TestCase(0.01f)]
        public void AddLodAppendsBehindExistingLevels(float lastHeight)
        {
            LODGroup group = AddGroup(0.5f, lastHeight);

            Assert.That(ImpostorSetup.AddLod(target, asset), Is.True);

            LOD[] levels = group.GetLODs();
            Assert.That(levels.Length, Is.EqualTo(3));
            for (int i = 1; i < levels.Length; i++)
                Assert.That(levels[i].screenRelativeTransitionHeight,
                    Is.LessThan(levels[i - 1].screenRelativeTransitionHeight), $"level {i}");
        }

        [Test]
        public void AddLodReplacesAnotherImpostor()
        {
            ImpostorSetup.AddLod(target, asset);
            var other = ScriptableObject.CreateInstance<ImpostorAsset>();
            other.mesh = new Mesh();
            other.material = new Material(asset.material);

            Assert.That(ImpostorSetup.AddLod(target, other), Is.True);

            LOD[] levels = target.GetComponent<LODGroup>().GetLODs();
            Assert.That(levels.Length, Is.EqualTo(2));
            Assert.That(levels[1].renderers[0].GetComponent<MeshFilter>().sharedMesh, Is.SameAs(other.mesh));
            Assert.That(levels[1].renderers[0].sharedMaterial, Is.SameAs(other.material));

            Object.DestroyImmediate(other.mesh);
            Object.DestroyImmediate(other.material);
            Object.DestroyImmediate(other);
        }

        [Test]
        public void SecondAddLodAddsNothing()
        {
            ImpostorSetup.AddLod(target, asset);

            Assert.That(ImpostorSetup.AddLod(target, asset), Is.False);
            Assert.That(target.GetComponent<LODGroup>().GetLODs().Length, Is.EqualTo(2));
            Assert.That(target.transform.childCount, Is.EqualTo(1));
        }

        [Test]
        public void UndoAndRedoRestoreTheExistingGroup()
        {
            LODGroup group = AddGroup(0.5f, 0.2f);
            ImpostorSetup.AddLod(target, asset);

            Undo.PerformUndo();

            LOD[] levels = group.GetLODs();
            Assert.That(levels.Length, Is.EqualTo(2));
            Assert.That(levels[0].screenRelativeTransitionHeight, Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(levels[1].screenRelativeTransitionHeight, Is.EqualTo(0.2f).Within(1e-5f));
            Assert.That(target.transform.Find(ImpostorSetup.ChildName) == null, Is.True);

            Undo.PerformRedo();

            levels = group.GetLODs();
            Assert.That(levels.Length, Is.EqualTo(3));
            AssertImpostorLevel(levels[2]);
        }

        [Test]
        public void UndoAndRedoRemoveAndRestoreACreatedGroup()
        {
            ImpostorSetup.AddLod(target, asset);

            Undo.PerformUndo();

            Assert.That(target.GetComponent<LODGroup>() == null, Is.True);
            Assert.That(target.transform.childCount, Is.Zero);

            Undo.PerformRedo();

            LOD[] levels = target.GetComponent<LODGroup>().GetLODs();
            Assert.That(levels.Length, Is.EqualTo(2));
            AssertImpostorLevel(levels[1]);
        }

        void AssertImpostorLevel(LOD level)
        {
            Transform child = target.transform.Find(ImpostorSetup.ChildName);
            Assert.That(child != null, Is.True);
            Assert.That(child.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(asset.mesh));
            Assert.That(level.renderers, Is.EqualTo(new Renderer[] { child.GetComponent<MeshRenderer>() }));
        }

        LODGroup AddGroup(float firstHeight, float lastHeight)
        {
            GameObject simple = GameObject.CreatePrimitive(PrimitiveType.Cube);
            simple.transform.SetParent(target.transform, false);
            var group = target.AddComponent<LODGroup>();
            group.SetLODs(new[]
            {
                new LOD(firstHeight, new Renderer[] { target.GetComponent<MeshRenderer>() }),
                new LOD(lastHeight, new Renderer[] { simple.GetComponent<MeshRenderer>() }),
            });
            return group;
        }
    }
}
