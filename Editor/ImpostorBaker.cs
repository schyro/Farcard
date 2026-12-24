using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Farcard.Editor
{
    [Serializable]
    public struct BakeSettings
    {
        [Tooltip("Views along one side of the atlas.")]
        public int grid;

        [Tooltip("Size of one view in pixels. Must be a multiple of 32.")]
        public int tileSize;

        [Tooltip("Samples per pixel along each axis while baking.")]
        public int superSample;

        [Tooltip("Also bake views from below, for objects seen from underneath.")]
        public bool fullSphere;

        public static BakeSettings Default => new BakeSettings { grid = 12, tileSize = 160, superSample = 4 };
    }

    /// <summary>
    /// Renders an object from many directions with the G-buffer pass of its own materials, so any
    /// shader that supports deferred rendering can be baked.
    /// </summary>
    public static class ImpostorBaker
    {
        const string ComputePath = "Packages/com.schyro.farcard/Shaders/FarcardBake.compute";
        const string ShaderName = "Farcard/Impostor";
        const float Cutoff = 0.5f;
        const float MaxShadowBias = 6f;
        const float FoliageNormalLength = 0.82f;
        const float SolidNormalLength = 0.95f;

        // Diagonal of the bounds, in pixels, below which one card is drawn instead of the strips. For small
        // objects the pixels that strips save cost less than their vertices. Measured on an RTX 4050 Laptop.
        const float WholeCardSize = 120f;

        // URP leaves these on after rendering a camera; they change what the G-buffer pass writes.
        static readonly string[] DisabledKeywords =
        {
            "_GBUFFER_NORMALS_OCT", "_RENDER_PASS_ENABLED", "_CLUSTER_LIGHT_LOOP", "_SCREEN_SPACE_IRRADIANCE",
            "_DBUFFER_MRT1", "_DBUFFER_MRT2", "_DBUFFER_MRT3", "LOD_FADE_CROSSFADE", "PROBE_VOLUMES_L1",
            "PROBE_VOLUMES_L2", "_WRITE_RENDERING_LAYERS",
        };

        struct Part
        {
            public Mesh mesh;
            public int submesh;
            public Material material;
            public int pass;
            public Matrix4x4 matrix;
        }

        struct Shape
        {
            public Vector3 center;
            public float radius;            // bounding sphere
            public float cylinderRadius;
            public float cylinderHalfHeight;
            public Vector2 halfTile;        // half size of a view in object units
        }

        /// <summary>Bakes the object and writes the result to an asset file. Object space is the source's root.</summary>
        public static ImpostorAsset Bake(GameObject source, BakeSettings settings, string assetPath)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (settings.grid < 2 || settings.superSample < 1 || settings.tileSize < 32 || settings.tileSize % 32 != 0)
                throw new ArgumentException("The grid must be at least 2 and the tile size a multiple of 32.");
            if (settings.grid * settings.tileSize > SystemInfo.maxTextureSize)
                throw new ArgumentException($"A {settings.grid * settings.tileSize} px atlas is larger than this GPU supports.");
            var existing = AssetDatabase.LoadMainAssetAtPath(assetPath) as ImpostorAsset;
            if (existing == null && File.Exists(assetPath))
                throw new InvalidOperationException($"'{assetPath}' exists and is not a Farcard impostor.");

            ActivatePipeline();
            List<Part> parts = CollectParts(source);
            Shape shape = Measure(parts, settings);
            Vector4[] albedo, surface;
            Vector2 average;
            var copies = new List<UnityEngine.Object>();
            copies.AddRange(ReplaceMeshLods(parts));
            copies.AddRange(ReplaceSimpleMaterials(parts));
            try
            {
                RenderAtlases(parts, shape, settings, out albedo, out surface, out average);
            }
            finally
            {
                copies.ForEach(UnityEngine.Object.DestroyImmediate);
            }

            int size = settings.grid * settings.tileSize;
            int mipCount = AtlasMips.MipCount(settings.tileSize, size);
            uint[] strips = StripBuilder.Build(albedo, surface, new StripBuilder.Input
            {
                grid = settings.grid,
                tileSize = settings.tileSize,
                fullSphere = settings.fullSphere,
                halfTile = shape.halfTile,
                radius = shape.radius,
                cylinderRadius = shape.cylinderRadius,
                cylinderHalfHeight = shape.cylinderHalfHeight,
            });
            AtlasMips.Level[] levels = AtlasMips.Build(albedo, surface, size, mipCount, Cutoff);

            var asset = ScriptableObject.CreateInstance<ImpostorAsset>();
            asset.sourceId = SourceId(source);
            asset.grid = settings.grid;
            asset.tileSize = settings.tileSize;
            asset.fullSphere = settings.fullSphere;
            asset.albedoAtlas = CreateAtlas("Albedo", levels, true);
            asset.surfaceAtlas = CreateAtlas("Surface", levels, false);
            asset.stripTexture = CreateStripTexture(strips, settings.grid);
            asset.mesh = CreateCard(shape);
            asset.material = CreateMaterial(asset, shape, average, mipCount);

            return Save(asset, existing, assetPath);
        }

        // An existing impostor keeps its file and object ids, so scenes and prefabs that use it stay linked.
        static ImpostorAsset Save(ImpostorAsset asset, ImpostorAsset existing, string assetPath)
        {
            if (existing == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
                AssetDatabase.CreateAsset(asset, assetPath);
                existing = asset;
            }

            existing.sourceId = asset.sourceId;
            existing.grid = asset.grid;
            existing.tileSize = asset.tileSize;
            existing.fullSphere = asset.fullSphere;
            existing.albedoAtlas = Store(asset.albedoAtlas, existing != asset ? existing.albedoAtlas : null, existing);
            existing.surfaceAtlas = Store(asset.surfaceAtlas, existing != asset ? existing.surfaceAtlas : null, existing);
            existing.stripTexture = Store(asset.stripTexture, existing != asset ? existing.stripTexture : null, existing);
            existing.mesh = Store(asset.mesh, existing != asset ? existing.mesh : null, existing);

            asset.material.SetTexture("_AlbedoAtlas", existing.albedoAtlas);
            asset.material.SetTexture("_SurfaceAtlas", existing.surfaceAtlas);
            asset.material.SetTexture("_StripTexture", existing.stripTexture);
            existing.material = Store(asset.material, existing != asset ? existing.material : null, existing);

            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssetIfDirty(existing);
            if (existing != asset)
                UnityEngine.Object.DestroyImmediate(asset);
            return existing;
        }

        static T Store<T>(T baked, T stored, ImpostorAsset owner) where T : UnityEngine.Object
        {
            if (stored == null)
            {
                AssetDatabase.AddObjectToAsset(baked, owner);
                return baked;
            }
            EditorUtility.CopySerialized(baked, stored);
            UnityEngine.Object.DestroyImmediate(baked);
            return stored;
        }

        /// <summary>Visible mesh renderers of the most detailed level, without impostors.</summary>
        internal static List<Renderer> CollectRenderers(GameObject source)
        {
            var excluded = new HashSet<Renderer>();
            foreach (LODGroup group in source.GetComponentsInChildren<LODGroup>())
            {
                LOD[] levels = group.GetLODs();
                for (int i = 1; i < levels.Length; i++)
                    excluded.UnionWith(levels[i].renderers);
                if (levels.Length > 0)
                    excluded.ExceptWith(levels[0].renderers);
            }

            var renderers = new List<Renderer>();
            foreach (MeshRenderer renderer in source.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled || excluded.Contains(renderer) || renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly
                    || !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null
                    || IsImpostor(renderer))
                    continue;
                renderers.Add(renderer);
            }
            return renderers;
        }

        // CommandBuffer.DrawMesh draws all Mesh LODs of a submesh on top of each other, so meshes that have
        // them are drawn through a copy of their most detailed level.
        static List<Mesh> ReplaceMeshLods(List<Part> parts)
        {
            var copies = new Dictionary<Mesh, Mesh>();
            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                if (part.mesh.lodCount < 2)
                    continue;
                if (!copies.TryGetValue(part.mesh, out Mesh copy))
                    copies.Add(part.mesh, copy = CopyFirstMeshLod(part.mesh));
                part.mesh = copy;
                parts[i] = part;
            }
            return new List<Mesh>(copies.Values);
        }

        // Simple Lit without a specular color writes full smoothness, which it never uses. The impostor would
        // take it for a mirror, so such materials are drawn through a matte copy.
        static List<Material> ReplaceSimpleMaterials(List<Part> parts)
        {
            var copies = new Dictionary<Material, Material>();
            for (int i = 0; i < parts.Count; i++)
            {
                Part part = parts[i];
                Material material = part.material;
                if (!material.shader.keywordSpace.FindKeyword("_SPECULAR_COLOR").isValid
                    || material.IsKeywordEnabled("_SPECULAR_COLOR") || material.IsKeywordEnabled("_SPECGLOSSMAP"))
                    continue;
                if (!copies.TryGetValue(material, out Material copy))
                {
                    copy = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
                    copy.EnableKeyword("_SPECULAR_COLOR");
                    copy.DisableKeyword("_GLOSSINESS_FROM_BASE_ALPHA");
                    copy.SetColor("_SpecColor", Color.clear);
                    copies.Add(material, copy);
                }
                part.material = copy;
                parts[i] = part;
            }
            return new List<Material>(copies.Values);
        }

        static Mesh CopyFirstMeshLod(Mesh mesh)
        {
            using Mesh.MeshDataArray sourceArray = MeshUtility.AcquireReadOnlyMeshData(mesh);
            Mesh.MeshData source = sourceArray[0];
            Mesh.MeshDataArray targetArray = Mesh.AllocateWritableMeshData(1);
            Mesh.MeshData target = targetArray[0];

            target.SetVertexBufferParams(source.vertexCount, mesh.GetVertexAttributes());
            for (int stream = 0; stream < source.vertexBufferCount; stream++)
                target.GetVertexData<byte>(stream).CopyFrom(source.GetVertexData<byte>(stream));

            int indexCount = 0;
            for (int i = 0; i < source.subMeshCount; i++)
                indexCount += (int)mesh.GetLod(i, 0).indexCount;
            target.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
            NativeArray<int> indices = target.GetIndexData<int>();
            target.subMeshCount = source.subMeshCount;
            int start = 0;
            for (int i = 0; i < source.subMeshCount; i++)
            {
                int count = (int)mesh.GetLod(i, 0).indexCount;
                source.GetIndices(indices.GetSubArray(start, count), i, 0);
                target.SetSubMesh(i, new SubMeshDescriptor(start, count, source.GetSubMesh(i).topology),
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                start += count;
            }

            var copy = new Mesh { name = mesh.name, hideFlags = HideFlags.HideAndDontSave };
            Mesh.ApplyAndDisposeWritableMeshData(targetArray, copy);
            copy.bounds = mesh.bounds;
            return copy;
        }

        internal static bool IsImpostor(Renderer renderer)
        {
            return renderer.sharedMaterial != null && renderer.sharedMaterial.shader.name == ShaderName;
        }

        /// <summary>Stable id of the object. Unmodified instances share the id of their prefab.</summary>
        internal static string SourceId(GameObject source)
        {
            if (PrefabUtility.IsAnyPrefabInstanceRoot(source) && !PrefabUtility.HasPrefabInstanceAnyOverrides(source, false))
                source = PrefabUtility.GetCorrespondingObjectFromSource(source);
            return GlobalObjectId.GetGlobalObjectIdSlow(source).ToString();
        }

        // Unity creates the pipeline when it first renders, which has not happened yet in batch mode.
        // Until then materials do not show the passes of their URP subshader.
        static void ActivatePipeline()
        {
            if (RenderPipelineManager.currentPipeline != null || GraphicsSettings.currentRenderPipeline == null)
                return;

            var target = RenderTexture.GetTemporary(16, 16, 24);
            var holder = new GameObject("Farcard Pipeline Activation") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var camera = holder.AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 0;
                camera.targetTexture = target;
                camera.Render();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(holder);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        static List<Part> CollectParts(GameObject source)
        {
            var parts = new List<Part>();
            Matrix4x4 toRoot = source.transform.worldToLocalMatrix;
            foreach (Renderer renderer in CollectRenderers(source))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                Material[] materials = renderer.sharedMaterials;
                if (materials.Length == 0)
                    continue;
                for (int i = 0; i < filter.sharedMesh.subMeshCount; i++)
                {
                    Material material = materials[Mathf.Min(i, materials.Length - 1)];
                    if (material == null)
                        continue;
                    parts.Add(new Part
                    {
                        mesh = filter.sharedMesh,
                        submesh = i,
                        material = material,
                        pass = FindGBufferPass(material),
                        matrix = toRoot * renderer.transform.localToWorldMatrix,
                    });
                }
            }

            if (parts.Count == 0)
                throw new InvalidOperationException($"'{source.name}' has no visible mesh renderer with a material to bake.");
            return parts;
        }

        static int FindGBufferPass(Material material)
        {
            var lightMode = new ShaderTagId("LightMode");
            for (int i = 0; i < material.passCount; i++)
                if (material.shader.FindPassTagValue(i, lightMode).name == "UniversalGBuffer")
                    return i;
            throw new NotSupportedException(
                $"Material '{material.name}' uses '{material.shader.name}', which has no UniversalGBuffer pass and cannot be baked.");
        }

        static Shape Measure(List<Part> parts, BakeSettings settings)
        {
            var collected = new List<Vector3>();
            foreach (Part part in parts)
            {
                using Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(part.mesh);
                using var vertices = new NativeArray<Vector3>(data[0].vertexCount, Allocator.Temp);
                data[0].GetVertices(vertices);
                foreach (Vector3 vertex in vertices)
                    collected.Add(part.matrix.MultiplyPoint3x4(vertex));
            }
            Vector3[] points = collected.ToArray();

            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (Vector3 point in points)
                bounds.Encapsulate(point);

            var shape = new Shape { center = bounds.center, cylinderHalfHeight = bounds.extents.y };
            foreach (Vector3 point in points)
            {
                Vector3 p = point - shape.center;
                shape.radius = Mathf.Max(shape.radius, p.magnitude);
                shape.cylinderRadius = Mathf.Max(shape.cylinderRadius, new Vector2(p.x, p.z).magnitude);
            }

            // The small margin keeps the outermost geometry off the tile border and the far plane.
            shape.radius = Mathf.Max(shape.radius * 1.01f, 1e-4f);
            var halfTiles = new Vector2[settings.grid * settings.grid];
            Vector3 center = shape.center;
            Parallel.For(0, halfTiles.Length, view =>
            {
                Vector3 direction = OctahedralMapping.ViewDirection(
                    view % settings.grid, view / settings.grid, settings.grid, settings.fullSphere);
                OctahedralMapping.ViewBasis(direction, out Vector3 right, out Vector3 up);
                float width = 0f, height = 0f;
                foreach (Vector3 point in points)
                {
                    float x = point.x - center.x, y = point.y - center.y, z = point.z - center.z;
                    width = Math.Max(width, Math.Abs(x * right.x + y * right.y + z * right.z));
                    height = Math.Max(height, Math.Abs(x * up.x + y * up.y + z * up.z));
                }
                halfTiles[view] = new Vector2(width, height);
            });
            foreach (Vector2 half in halfTiles)
                shape.halfTile = Vector2.Max(shape.halfTile, half);
            shape.halfTile = Vector2.Max(shape.halfTile * (1f + 4f / settings.tileSize), Vector2.one * 1e-4f);
            return shape;
        }

        static void RenderAtlases(List<Part> parts, Shape shape, BakeSettings settings,
            out Vector4[] albedo, out Vector4[] surface, out Vector2 average)
        {
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            int size = settings.grid * settings.tileSize;
            int viewSize = settings.tileSize * settings.superSample;

            var targets = new RenderTexture[4];
            for (int i = 0; i < targets.Length; i++)
                targets[i] = CreateTarget(viewSize, GraphicsFormat.R16G16B16A16_SFloat, false);
            var depth = new RenderTexture(viewSize, viewSize, GraphicsFormat.None, GraphicsFormat.D32_SFloat);
            depth.Create();
            RenderTexture albedoTarget = CreateTarget(size, GraphicsFormat.R32G32B32A32_SFloat, true);
            RenderTexture surfaceTarget = CreateTarget(size, GraphicsFormat.R32G32B32A32_SFloat, true);
            RenderTexture extraTarget = CreateTarget(size, GraphicsFormat.R32G32_SFloat, true);

            var enabledKeywords = new List<string>();
            foreach (string keyword in DisabledKeywords)
                if (Shader.IsKeywordEnabled(keyword))
                    enabledKeywords.Add(keyword);

            using var cmd = new CommandBuffer { name = "Farcard Bake" };
            try
            {
                foreach (string keyword in enabledKeywords)
                    Shader.DisableKeyword(keyword);

                var colors = new RenderTargetIdentifier[4];
                for (int i = 0; i < 4; i++)
                    colors[i] = targets[i];

                Matrix4x4 projection = Matrix4x4.Ortho(-shape.halfTile.x, shape.halfTile.x,
                    -shape.halfTile.y, shape.halfTile.y, shape.radius, shape.radius * 3f);

                for (int y = 0; y < settings.grid; y++)
                {
                    for (int x = 0; x < settings.grid; x++)
                    {
                        Vector3 direction = OctahedralMapping.ViewDirection(x, y, settings.grid, settings.fullSphere);
                        OctahedralMapping.ViewBasis(direction, out Vector3 right, out Vector3 up);
                        Vector3 eye = shape.center + direction * (shape.radius * 2f);

                        ShaderUtil.SetAsyncCompilation(cmd, false);
                        cmd.SetRenderTarget(colors, depth);
                        cmd.ClearRenderTarget(true, true, Color.clear, 1f);
                        cmd.SetViewProjectionMatrices(ViewMatrix(eye, right, up, direction), projection);
                        cmd.SetGlobalVector("_WorldSpaceCameraPos", eye);
                        foreach (Part part in parts)
                            cmd.DrawMesh(part.mesh, part.matrix, part.material, part.submesh, part.pass);

                        cmd.SetComputeTextureParam(compute, 0, "_GBuffer0", targets[0]);
                        cmd.SetComputeTextureParam(compute, 0, "_GBuffer1", targets[1]);
                        cmd.SetComputeTextureParam(compute, 0, "_GBuffer2", targets[2]);
                        cmd.SetComputeTextureParam(compute, 0, "_ViewDepth", depth, 0, RenderTextureSubElement.Depth);
                        cmd.SetComputeTextureParam(compute, 0, "_Albedo", albedoTarget);
                        cmd.SetComputeTextureParam(compute, 0, "_Surface", surfaceTarget);
                        cmd.SetComputeTextureParam(compute, 0, "_Extra", extraTarget);
                        cmd.SetComputeIntParams(compute, "_TileOffset", x * settings.tileSize, y * settings.tileSize);
                        cmd.SetComputeIntParam(compute, "_TileSize", settings.tileSize);
                        cmd.SetComputeIntParam(compute, "_SuperSample", settings.superSample);
                        cmd.SetComputeIntParam(compute, "_ReversedZ", SystemInfo.usesReversedZBuffer ? 1 : 0);
                        cmd.SetComputeVectorParam(compute, "_ViewRight", right);
                        cmd.SetComputeVectorParam(compute, "_ViewUp", up);
                        cmd.SetComputeVectorParam(compute, "_ViewDirection", direction);
                        int groups = (settings.tileSize + 7) / 8;
                        cmd.DispatchCompute(compute, 0, groups, groups, 1);

                        ShaderUtil.RestoreAsyncCompilation(cmd);

                        // One submission per view keeps heavy meshes from hitting the driver timeout.
                        Graphics.ExecuteCommandBuffer(cmd);
                        cmd.Clear();
                    }
                }

                albedo = ReadBack<Vector4>(albedoTarget);
                surface = ReadBack<Vector4>(surfaceTarget);
                average = WeightedAverage(ReadBack<Vector2>(extraTarget), albedo);
            }
            finally
            {
                foreach (string keyword in enabledKeywords)
                    Shader.EnableKeyword(keyword);
                foreach (RenderTexture target in targets)
                    Release(target);
                Release(depth);
                Release(albedoTarget);
                Release(surfaceTarget);
                Release(extraTarget);
            }
        }

        static Matrix4x4 ViewMatrix(Vector3 eye, Vector3 right, Vector3 up, Vector3 back)
        {
            var view = Matrix4x4.identity;
            view.SetRow(0, new Vector4(right.x, right.y, right.z, -Vector3.Dot(right, eye)));
            view.SetRow(1, new Vector4(up.x, up.y, up.z, -Vector3.Dot(up, eye)));
            view.SetRow(2, new Vector4(back.x, back.y, back.z, -Vector3.Dot(back, eye)));
            return view;
        }

        static RenderTexture CreateTarget(int size, GraphicsFormat format, bool randomWrite)
        {
            var target = new RenderTexture(size, size, format, GraphicsFormat.None) { enableRandomWrite = randomWrite };
            target.Create();
            return target;
        }

        static void Release(RenderTexture target)
        {
            target.Release();
            UnityEngine.Object.DestroyImmediate(target);
        }

        static T[] ReadBack<T>(RenderTexture target) where T : struct
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target, 0);
            request.WaitForCompletion();
            if (request.hasError)
                throw new InvalidOperationException("Reading the baked views back from the GPU failed.");
            return request.GetData<T>().ToArray();
        }

        static Vector2 WeightedAverage(Vector2[] values, Vector4[] coverage)
        {
            double x = 0, y = 0, weight = 0;
            for (int i = 0; i < values.Length; i++)
            {
                x += values[i].x * coverage[i].w;
                y += values[i].y * coverage[i].w;
                weight += coverage[i].w;
            }
            if (weight <= 0)
                throw new InvalidOperationException("Every baked view is empty.");
            return new Vector2((float)(x / weight), (float)(y / weight));
        }

        static Texture2D CreateAtlas(string name, AtlasMips.Level[] levels, bool isAlbedo)
        {
            int size = levels[0].size;
            var format = isAlbedo ? GraphicsFormat.RGBA_BC7_SRGB : GraphicsFormat.RGBA_BC7_UNorm;
            var atlas = new Texture2D(size, size, format, levels.Length, TextureCreationFlags.MipChain)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
            };

            // Unity refuses to compress a mip chain whose size is not a power of two, so every level
            // is compressed on its own.
            for (int mip = 0; mip < levels.Length; mip++)
            {
                AtlasMips.Level level = levels[mip];
                var texture = new Texture2D(level.size, level.size, TextureFormat.RGBA32, false, !isAlbedo);
                texture.SetPixels32(isAlbedo ? EncodeAlbedo(level.albedo) : EncodeSurface(level.surface));
                texture.Apply(false);
                EditorUtility.CompressTexture(texture, TextureFormat.BC7, TextureCompressionQuality.Normal);
                atlas.SetPixelData(texture.GetRawTextureData<byte>(), mip);
                UnityEngine.Object.DestroyImmediate(texture);
            }

            atlas.Apply(false, true);
            return atlas;
        }

        static Color32[] EncodeAlbedo(Vector4[] source)
        {
            var pixels = new Color32[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                Color color = new Color(Mathf.Clamp01(source[i].x), Mathf.Clamp01(source[i].y), Mathf.Clamp01(source[i].z)).gamma;
                color.a = source[i].w;
                pixels[i] = color;
            }
            return pixels;
        }

        static Color32[] EncodeSurface(Vector4[] source)
        {
            var pixels = new Color32[source.Length];
            for (int i = 0; i < source.Length; i++)
                pixels[i] = new Color(source[i].x * 0.5f + 0.5f, source[i].y * 0.5f + 0.5f, source[i].z, source[i].w);
            return pixels;
        }

        static Texture2D CreateStripTexture(uint[] strips, int grid)
        {
            // Two strips per channel. Unity has no sampled textures with integer formats of this size.
            var texture = new Texture2D(grid, grid, GraphicsFormat.R16G16B16A16_UNorm, TextureCreationFlags.None)
            {
                name = "Strips",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixelData(strips, 0);
            texture.Apply(false, true);
            return texture;
        }

        // Eight strips, with the whole card as a second Mesh LOD.
        // x: side, y: bottom or top of the strip, z: strip index or -1 for the whole card.
        static Mesh CreateCard(Shape shape)
        {
            const int quads = StripBuilder.StripCount + 1;
            var vertices = new Vector3[quads * 4];
            var triangles = new int[quads * 6];
            for (int i = 0; i < quads; i++)
            {
                float strip = i < StripBuilder.StripCount ? i : -1f;
                int v = i * 4, t = i * 6;
                vertices[v] = new Vector3(0, 0, strip);
                vertices[v + 1] = new Vector3(0, 1, strip);
                vertices[v + 2] = new Vector3(1, 1, strip);
                vertices[v + 3] = new Vector3(1, 0, strip);
                (triangles[t], triangles[t + 1], triangles[t + 2]) = (v, v + 1, v + 2);
                (triangles[t + 3], triangles[t + 4], triangles[t + 5]) = (v, v + 2, v + 3);
            }

            var mesh = new Mesh { name = "Card", vertices = vertices, triangles = triangles, lodCount = 2 };
            mesh.SetLods(new[]
            {
                new MeshLodRange { indexStart = 0, indexCount = StripBuilder.StripCount * 6 },
                new MeshLodRange { indexStart = StripBuilder.StripCount * 6, indexCount = 6 },
            }, 0);
            mesh.lodSelectionCurve = new Mesh.LodSelectionCurve(1f, 1f + Mathf.Log(WholeCardSize, 2f));
            mesh.bounds = new Bounds(shape.center,
                new Vector3(shape.cylinderRadius, shape.cylinderHalfHeight, shape.cylinderRadius) * 2f);
            mesh.UploadMeshData(true);
            return mesh;
        }

        static Material CreateMaterial(ImpostorAsset asset, Shape shape, Vector2 average, int mipCount)
        {
            var material = new Material(Shader.Find(ShaderName)) { name = "Impostor", enableInstancing = true };
            material.SetTexture("_AlbedoAtlas", asset.albedoAtlas);
            material.SetTexture("_SurfaceAtlas", asset.surfaceAtlas);
            material.SetTexture("_StripTexture", asset.stripTexture);
            material.SetVector("_Center", shape.center);
            material.SetVector("_Extent", new Vector4(shape.halfTile.x, shape.halfTile.y, shape.radius, 0f));
            material.SetVector("_Cylinder", new Vector4(shape.cylinderRadius, shape.cylinderHalfHeight, 0f, 0f));
            material.SetVector("_Grid", new Vector4(asset.grid, asset.tileSize, mipCount - 1, asset.fullSphere ? 1f : 0f));
            material.SetFloat("_Metallic", average.x);

            // Smooth surfaces need the bias against shadow acne. Foliage, whose normals vary inside a
            // texel, needs the shadows its leaves cast on each other.
            float solidity = Mathf.InverseLerp(FoliageNormalLength, SolidNormalLength, average.y);
            material.SetFloat("_CardShadowBias", MaxShadowBias * solidity);
            material.SetFloat("_Cutoff", Cutoff);
            return material;
        }
    }
}
