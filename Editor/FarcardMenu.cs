using UnityEditor;
using UnityEngine;

namespace Farcard.Editor
{
    static class FarcardMenu
    {
        const string BakePath = "Assets/Farcard/Bake Impostor";

        [MenuItem(BakePath, true)]
        static bool CanBake()
        {
            return Selection.activeObject is GameObject && AssetDatabase.Contains(Selection.activeObject);
        }

        [MenuItem(BakePath)]
        static void Bake()
        {
            var source = (GameObject)Selection.activeObject;
            string path = $"Assets/Farcard/{source.name}/{source.name}_Impostor.asset";
            double start = EditorApplication.timeSinceStartup;
            ImpostorAsset asset = ImpostorBaker.Bake(source, BakeSettings.Default, path);
            Debug.Log($"Baked '{source.name}' in {EditorApplication.timeSinceStartup - start:F1} s: {path}", asset);
            EditorGUIUtility.PingObject(asset);
        }
    }
}
