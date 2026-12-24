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

        public Texture2D albedoAtlas;
        public Texture2D surfaceAtlas;
        public Mesh mesh;
        public Material material;
    }
}
