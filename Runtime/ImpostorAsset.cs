using UnityEngine;

namespace Farcard
{
    /// <summary>
    /// Result of a bake. The atlases, card mesh and material are stored as sub-assets of this file.
    /// Serialized as binary because text serialization doubles the size of the atlases.
    /// </summary>
    [PreferBinarySerialization]
    public sealed class ImpostorAsset : ScriptableObject
    {
        [Tooltip("Number of baked views along one side of the atlas.")]
        public int grid;

        [Tooltip("Size of one baked view in pixels.")]
        public int tileSize;

        [Tooltip("Whether views from below the object were baked too.")]
        public bool fullSphere;

        [HideInInspector, Tooltip("Editor id of the baked object, so that baking it again updates this file.")]
        public string sourceId;

        public Texture2D albedoAtlas;
        public Texture2D surfaceAtlas;

        [Tooltip("Strip edges of every view: eight strips, 4 + 4 bits each.")]
        public Texture2D stripTexture;

        [Tooltip("Card cut into eight strips that follow the silhouette.")]
        public Mesh stripMesh;

        [Tooltip("Uncut card with two triangles, for objects that cover only a few pixels.")]
        public Mesh quadMesh;

        public Material material;
    }
}
