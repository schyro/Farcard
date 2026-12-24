using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Farcard.Editor
{
    /// <summary>Bakes an object and adds the impostor as the last level of its LODGroup.</summary>
    public static class ImpostorSetup
    {
        public const string OutputFolder = "Assets/Farcard";
        public const string ChildName = "Farcard Impostor";

        /// <summary>Screen height at which one texel of a default bake covers about one pixel at 1080p.</summary>
        public const float DefaultTransition = 0.15f;

        const float DefaultCullHeight = 0.005f;
        const float FadeWidth = 0.1f;

        /// <summary>Bakes a prefab or scene object and gives it an impostor LOD. Supports Undo for scene objects.</summary>
        public static ImpostorAsset Create(GameObject target, BakeSettings settings, float transition = DefaultTransition)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            ImpostorAsset asset = ImpostorBaker.Bake(target, settings, AssetPath(target));
            if (!AssetDatabase.Contains(target))
            {
                AddLod(target, asset, transition);
                return asset;
            }

            if (PrefabUtility.GetPrefabAssetType(target) == PrefabAssetType.Model)
            {
                Debug.Log($"Baked '{target.name}'. Imported models cannot hold a LODGroup; " +
                    "bake a prefab or a scene object made from the model to get one.", asset);
                return asset;
            }

            string prefabPath = AssetDatabase.GetAssetPath(target);
            GameObject contents = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                if (AddLod(contents, asset, transition))
                    PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
            return asset;
        }

        /// <summary>
        /// Adds the impostor behind the existing levels, or creates a LODGroup when there is none.
        /// An impostor that is already there is replaced and keeps its level.
        /// Returns false when nothing changed.
        /// </summary>
        public static bool AddLod(GameObject target, ImpostorAsset asset, float transition = DefaultTransition)
        {
            MeshRenderer current = FindImpostor(target);
            if (current != null)
                return Replace(current, asset);

            var group = target.GetComponent<LODGroup>();
            if (group == null && target.GetComponentInChildren<LODGroup>(true) != null)
            {
                Debug.LogWarning($"'{target.name}' has LODGroups on its children but none on itself, " +
                    "so the impostor was baked but not added.", target);
                return false;
            }

            List<Renderer> sources = ImpostorBaker.CollectRenderers(target);
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Add Farcard Impostor");

            LOD[] levels;
            float cullHeight = DefaultCullHeight;
            if (group == null)
            {
                group = Undo.AddComponent<LODGroup>(target);
                group.fadeMode = LODFadeMode.CrossFade;
                levels = new[] { new LOD(transition, sources.ToArray()) { fadeTransitionWidth = FadeWidth } };
                WriteLevels(group, levels);
                group.RecalculateBounds();
            }
            else
            {
                levels = group.GetLODs();

                // A level left behind by a deleted impostor is replaced.
                if (levels.Length > 1 && !Array.Exists(levels[levels.Length - 1].renderers, r => r != null))
                    Array.Resize(ref levels, levels.Length - 1);

                // The last mesh level keeps part of its range, so no level of the group is lost.
                int last = levels.Length - 1;
                float lastStart = last > 0 ? levels[last - 1].screenRelativeTransitionHeight : 1f;
                cullHeight = Mathf.Min(levels[last].screenRelativeTransitionHeight, DefaultCullHeight);
                transition = Mathf.Max(transition, levels[last].screenRelativeTransitionHeight);
                levels[last].screenRelativeTransitionHeight = Mathf.Min(transition, lastStart * 0.9f);
                transition = levels[last].screenRelativeTransitionHeight;
            }

            Array.Resize(ref levels, levels.Length + 1);
            levels[levels.Length - 1] = new LOD(Mathf.Min(cullHeight, transition * 0.5f),
                new Renderer[] { CreateChild(target, asset, sources) }) { fadeTransitionWidth = FadeWidth };
            WriteLevels(group, levels);
            return true;
        }

        /// <summary>Unlike LODGroup.SetLODs, changes made this way can be undone and redone.</summary>
        static void WriteLevels(LODGroup group, LOD[] levels)
        {
            var serialized = new SerializedObject(group);
            SerializedProperty list = serialized.FindProperty("m_LODs");
            list.arraySize = levels.Length;
            for (int i = 0; i < levels.Length; i++)
            {
                SerializedProperty level = list.GetArrayElementAtIndex(i);
                level.FindPropertyRelative("screenRelativeHeight").floatValue = levels[i].screenRelativeTransitionHeight;
                level.FindPropertyRelative("fadeTransitionWidth").floatValue = levels[i].fadeTransitionWidth;
                SerializedProperty renderers = level.FindPropertyRelative("renderers");
                renderers.arraySize = levels[i].renderers.Length;
                for (int j = 0; j < levels[i].renderers.Length; j++)
                    renderers.GetArrayElementAtIndex(j).FindPropertyRelative("renderer").objectReferenceValue = levels[i].renderers[j];
            }
            serialized.ApplyModifiedProperties();
        }

        /// <summary>The impostor among the levels of the object's own LODGroup.</summary>
        static MeshRenderer FindImpostor(GameObject target)
        {
            if (!target.TryGetComponent(out LODGroup group))
                return null;
            foreach (LOD level in group.GetLODs())
                foreach (Renderer renderer in level.renderers)
                    if (renderer is MeshRenderer mesh && ImpostorBaker.IsImpostor(mesh) && mesh.TryGetComponent(out MeshFilter _))
                        return mesh;
            return null;
        }

        static bool Replace(MeshRenderer renderer, ImpostorAsset asset)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter.sharedMesh == asset.mesh && renderer.sharedMaterial == asset.material)
                return false;

            Undo.RecordObjects(new Object[] { filter, renderer }, "Replace Farcard Impostor");
            filter.sharedMesh = asset.mesh;
            renderer.sharedMaterial = asset.material;
            return true;
        }

        /// <summary>
        /// Path of the impostor asset of an object. An object that already has an impostor keeps its file,
        /// unless that file belongs to another object. A second object of the same name gets its own file.
        /// </summary>
        public static string AssetPath(GameObject target)
        {
            MeshRenderer current = FindImpostor(target);
            if (current != null)
            {
                string currentPath = AssetDatabase.GetAssetPath(current.sharedMaterial);
                var currentAsset = AssetDatabase.LoadAssetAtPath<ImpostorAsset>(currentPath);
                if (currentAsset != null
                    && (currentAsset.sourceId == ImpostorBaker.SourceId(target) || !SourceExists(currentAsset.sourceId)))
                    return currentPath;
            }

            string name = target.name;
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');

            string sourceId = ImpostorBaker.SourceId(target);
            for (int i = 0; ; i++)
            {
                string unique = i == 0 ? name : $"{name} {i}";
                string path = $"{OutputFolder}/{unique}/{unique}_Impostor.asset";
                if (!File.Exists(path))
                    return path;
                var existing = AssetDatabase.LoadAssetAtPath<ImpostorAsset>(path);
                if (existing != null && existing.sourceId == sourceId)
                    return path;
            }
        }

        // Ids of objects in unsaved scenes change, so an impostor can outlive the id it was baked from.
        static bool SourceExists(string sourceId)
        {
            if (!GlobalObjectId.TryParse(sourceId, out GlobalObjectId id))
                return false;
            if (GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) != null)
                return true;
            string path = AssetDatabase.GUIDToAssetPath(id.assetGUID);
            return path.EndsWith(".unity") && !SceneManager.GetSceneByPath(path).isLoaded;
        }

        static Renderer CreateChild(GameObject target, ImpostorAsset asset, List<Renderer> sources)
        {
            var child = new GameObject(ChildName) { layer = target.layer };
            Undo.RegisterCreatedObjectUndo(child, "Add Farcard Impostor");
            child.transform.SetParent(target.transform, false);
            GameObjectUtility.SetStaticEditorFlags(child, GameObjectUtility.GetStaticEditorFlags(target));

            child.AddComponent<MeshFilter>().sharedMesh = asset.stripMesh;
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = asset.material;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            foreach (Renderer source in sources)
            {
                renderer.renderingLayerMask = source.renderingLayerMask;
                if (source.shadowCastingMode != ShadowCastingMode.Off)
                    renderer.shadowCastingMode = ShadowCastingMode.On;
            }
            return renderer;
        }
    }
}
