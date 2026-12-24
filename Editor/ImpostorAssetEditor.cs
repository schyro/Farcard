using UnityEditor;
using UnityEngine;

namespace Farcard.Editor
{
    /// <summary>Shows a baked impostor from any side, with an option to colour its strips.</summary>
    [CustomEditor(typeof(ImpostorAsset))]
    sealed class ImpostorAssetEditor : UnityEditor.Editor
    {
        const string StripsKeyword = "_SHOW_STRIPS";

        PreviewRenderUtility preview;
        Material material;
        Vector2 orbit = new Vector2(35f, 20f);

        internal bool ShowStrips { get; set; }

        void OnDisable()
        {
            preview?.Cleanup();
            preview = null;
            DestroyImmediate(material);
        }

        public override void OnInspectorGUI()
        {
            var asset = (ImpostorAsset)target;
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.LabelField("Views", $"{asset.grid} x {asset.grid}, {(asset.fullSphere ? "full" : "half")} sphere");
                EditorGUILayout.LabelField("Atlas", $"2 x {asset.grid * asset.tileSize} px, {asset.tileSize} px per view");
                EditorGUILayout.ObjectField("Material", asset.material, typeof(Material), false);
            }
        }

        public override bool HasPreviewGUI()
        {
            var asset = (ImpostorAsset)target;
            return asset.stripMesh != null && asset.material != null;
        }

        public override void OnPreviewSettings()
        {
            ShowStrips = GUILayout.Toggle(ShowStrips, "Strips", EditorStyles.toolbarButton);
        }

        public override void OnInteractivePreviewGUI(Rect rect, GUIStyle background)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            if (current.type == EventType.MouseDown && rect.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = id;
                current.Use();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == id)
            {
                GUIUtility.hotControl = 0;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == id)
            {
                orbit.x += current.delta.x;
                orbit.y = Mathf.Clamp(orbit.y + current.delta.y, ((ImpostorAsset)target).fullSphere ? -89f : 0f, 89f);
                current.Use();
                Repaint();
            }

            if (current.type == EventType.Repaint && rect.width > 1f && rect.height > 1f)
                GUI.DrawTexture(rect, Render(rect, background), ScaleMode.StretchToFill, false);
        }

        Texture Render(Rect rect, GUIStyle background)
        {
            var asset = (ImpostorAsset)target;
            preview ??= new PreviewRenderUtility();
            if (material == null)
                material = new Material(asset.material) { hideFlags = HideFlags.HideAndDontSave };
            material.CopyPropertiesFromMaterial(asset.material);
            if (ShowStrips)
                material.EnableKeyword(StripsKeyword);
            else
                material.DisableKeyword(StripsKeyword);

            // Far enough for the strips to be used, see StripBuilder.MinViewerDistance.
            Bounds bounds = asset.stripMesh.bounds;
            float radius = bounds.extents.magnitude;
            float distance = radius * (StripBuilder.MinViewerDistance + 3f);
            Quaternion rotation = Quaternion.Euler(orbit.y, orbit.x, 0f);
            Camera camera = preview.camera;
            camera.transform.SetPositionAndRotation(bounds.center - rotation * Vector3.forward * distance, rotation);
            camera.fieldOfView = 2f * Mathf.Asin(1.1f * radius / distance) * Mathf.Rad2Deg;
            camera.nearClipPlane = distance - radius * 2f;
            camera.farClipPlane = distance + radius * 2f;
            preview.lights[0].intensity = 1.2f;
            preview.lights[0].transform.rotation = Quaternion.Euler(45f, orbit.x - 40f, 0f);
            preview.ambientColor = new Color(0.35f, 0.35f, 0.35f);

            preview.BeginPreview(rect, background);
            preview.DrawMesh(asset.stripMesh, Matrix4x4.identity, material, 0);

            // The placeholder drawn while a shader compiles would ignore the card layout.
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            try
            {
                preview.Render(true);
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
            }
            return preview.EndPreview();
        }
    }
}
