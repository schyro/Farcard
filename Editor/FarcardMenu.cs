using System;
using UnityEditor;
using UnityEngine;

namespace Farcard.Editor
{
    static class FarcardMenu
    {
        const string AssetPath = "Assets/Farcard/Bake Impostor";
        const string ObjectPath = "GameObject/Farcard/Bake Impostor";

        [MenuItem(AssetPath, true)]
        static bool CanBakeAssets()
        {
            return Selection.GetFiltered<GameObject>(SelectionMode.Assets).Length > 0;
        }

        [MenuItem(AssetPath)]
        static void BakeAssets()
        {
            Bake(Selection.GetFiltered<GameObject>(SelectionMode.Assets));
        }

        [MenuItem(ObjectPath, true)]
        static bool CanBakeObjects()
        {
            return Selection.gameObjects.Length > 0;
        }

        [MenuItem(ObjectPath, false, 30)]
        static void BakeObjects(MenuCommand command)
        {
            // The hierarchy runs this once per selected object.
            if (command.context == null || command.context == Selection.gameObjects[0])
                Bake(Selection.gameObjects);
        }

        static void Bake(GameObject[] targets)
        {
            try
            {
                for (int i = 0; i < targets.Length; i++)
                {
                    EditorUtility.DisplayProgressBar("Farcard", $"Baking {targets[i].name}", i / (float)targets.Length);
                    TryBake(targets[i], BakeSettings.Default, ImpostorSetup.DefaultTransition);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>Bakes one object and reports the result. A failure does not stop the other objects.</summary>
        internal static ImpostorAsset TryBake(GameObject target, BakeSettings settings, float transition)
        {
            try
            {
                double start = EditorApplication.timeSinceStartup;
                ImpostorAsset asset = ImpostorSetup.Create(target, settings, transition);
                Debug.Log($"Baked '{target.name}' in {EditorApplication.timeSinceStartup - start:F1} s: " +
                    AssetDatabase.GetAssetPath(asset), asset);
                return asset;
            }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Debug.LogError($"Farcard could not bake '{target.name}'. {e.Message}", target);
                return null;
            }
        }
    }
}
