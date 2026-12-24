using UnityEditor;
using UnityEngine;

namespace Farcard.Editor
{
    /// <summary>Bakes the selected object with custom settings and previews the result.</summary>
    sealed class FarcardWindow : EditorWindow
    {
        static readonly int[] Grids = { 8, 10, 12, 16 };
        static readonly string[] GridNames = { "8 x 8", "10 x 10", "12 x 12", "16 x 16" };
        static readonly int[] TileSizes = { 96, 128, 160, 224, 320 };
        static readonly string[] TileNames = { "96 px", "128 px", "160 px", "224 px", "320 px" };

        [SerializeField] GameObject source;
        [SerializeField] BakeSettings settings;
        [SerializeField] float transition = ImpostorSetup.DefaultTransition;
        [SerializeField] ImpostorAsset result;
        [SerializeField] bool showStrips = true;

        UnityEditor.Editor resultEditor;

        [MenuItem("Window/Farcard/Impostor Baker")]
        static void Open()
        {
            GetWindow<FarcardWindow>("Farcard").minSize = new Vector2(320f, 420f);
        }

        void OnEnable()
        {
            if (settings.grid == 0)
                settings = BakeSettings.Default;
            if (source == null)
                source = Selection.activeGameObject;
        }

        void OnDisable()
        {
            DestroyImmediate(resultEditor);
        }

        void OnGUI()
        {
            source = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Object", "Prefab or scene object to bake."), source, typeof(GameObject), true);
            settings.grid = EditorGUILayout.IntPopup(
                "Views", settings.grid, GridNames, Grids);
            settings.tileSize = EditorGUILayout.IntPopup(
                "View Size", settings.tileSize, TileNames, TileSizes);
            settings.fullSphere = EditorGUILayout.Toggle(
                new GUIContent("Views From Below", "Bake a full sphere, for objects seen from underneath."), settings.fullSphere);
            transition = EditorGUILayout.Slider(
                new GUIContent("Transition Height", "Screen height below which the impostor replaces the mesh. Used when the impostor is added; later, edit the LODGroup."), transition, 0.02f, 0.5f);

            int size = settings.grid * settings.tileSize;
            float megabytes = 2f * size * size * 4f / 3f / (1024f * 1024f);
            bool tooLarge = size > SystemInfo.maxTextureSize;
            EditorGUILayout.HelpBox(tooLarge
                ? $"A {size} px atlas is larger than this GPU supports."
                : $"Two {size} px atlases, about {megabytes:F1} MB of GPU memory.", tooLarge ? MessageType.Error : MessageType.Info);

            using (new EditorGUI.DisabledScope(source == null || tooLarge))
                if (GUILayout.Button("Bake", GUILayout.Height(28f)))
                {
                    result = FarcardMenu.TryBake(source, settings, transition);
                    GUIUtility.ExitGUI();
                }

            result = (ImpostorAsset)EditorGUILayout.ObjectField("Preview", result, typeof(ImpostorAsset), false);
            if (result == null)
                return;

            UnityEditor.Editor.CreateCachedEditor(result, typeof(ImpostorAssetEditor), ref resultEditor);
            showStrips = EditorGUILayout.Toggle(
                new GUIContent("Show Strips", "Colours the eight strips. Red pixels are drawn and then discarded."), showStrips);
            ((ImpostorAssetEditor)resultEditor).ShowStrips = showStrips;
            Rect rect = GUILayoutUtility.GetRect(100f, 4000f, 160f, 4000f);
            if (resultEditor.HasPreviewGUI())
                resultEditor.OnInteractivePreviewGUI(rect, GUI.skin.box);
        }
    }
}
