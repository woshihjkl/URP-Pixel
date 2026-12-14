using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    /// <summary>
    /// 精灵版草地生成工具。
    ///
    /// 每株草是一个 1x1 四边形，叶形靠贴图 alpha 裁剪，草丛和花都是 24~32 像素的精灵。
    /// 整片草合并成一张 Mesh（GrassPatchSprite.asset），材质是 M_Grass_Sprite.mat。
    /// 旧的几何叶形版本（GrassScatterTool）已删除。
    ///
    /// 菜单：
    ///   Tools/IsoPixel/生成草地  —— 生成/重建
    ///   Tools/IsoPixel/清除草地  —— 删除
    /// </summary>
    public static class GrassSpriteScatterTool
    {
        private const string PatchName = "Grass Patch (Sprite)";
        private const string MeshDir = "Assets/Meshes";
        private const string MeshPath = "Assets/Meshes/GrassPatchSprite.asset";
        private const string MaterialDir = "Assets/Materials/Grass";
        private const string MaterialPath = "Assets/Materials/Grass/M_Grass_Sprite.mat";
        private const string ShaderName = "IsoPixel/GrassBladeSprite";

        private const string TextureDir = "Assets/Textures/Grass";
        private const string GrassTexPath = TextureDir + "/grassleaf.png";
        private const string Accent1TexPath = TextureDir + "/accentleaf.png";
        private const string Accent2TexPath = TextureDir + "/foliage_sprite.png";

        // 补丁噪声：和地面 ToonLit 材质用的是同一对贴图，草才能取到脚下的地板色。
        private const string NoiseDir = "Assets/Textures/Noise";
        private const string Noise2TexPath = NoiseDir + "/Noise_Patch_2.png";
        private const string Noise3TexPath = NoiseDir + "/Noise_Patch_3.png";
        private const string WindNoiseTexPath = NoiseDir + "/WindNoise.png";

        // 草的密度瓶颈在"株数 / 面积"。地面是 100×100 米（Plane scale 10），
        // 40000 株摊下来大约 4 株/㎡、株距 0.5 米，配上 0.16×0.28 的单株才连得起来。
        // 每株 4 顶点，40000 株 = 16 万顶点一个 Mesh，PC 上没压力。
        private const int BladeCount = 40000;

        // 单株尺寸不做成材质属性，由工具在生成 Mesh 时按株烘焙进顶点。数值对应 0.16 × 0.28 米。
        private const float BaseWidth = 0.16f;
        private const float BaseHeight = 0.28f;
        private const float SizeVariation = 0.4f;

        // 1x1 四边形：x ∈ [-0.5, 0.5] 宽度，y ∈ [0, 1] 根→尖。
        // uv 由它线性映射，所以贴图正好铺满整片叶子。
        private static readonly Vector2[] BladeShape =
        {
            new Vector2(-0.5f, 0.0f),
            new Vector2( 0.5f, 0.0f),
            new Vector2(-0.5f, 1.0f),
            new Vector2( 0.5f, 1.0f),
        };

        private static readonly int[] BladeTriangles = { 0, 1, 3, 0, 3, 2 };

        [MenuItem("Tools/IsoPixel/生成草地", priority = 22)]
        public static void Scatter()
        {
            if (!TryGetGroundBounds(out Bounds ground))
            {
                return;
            }

            float inset = 0.6f;
            float halfX = Mathf.Max(0.5f, ground.extents.x - inset);
            float halfZ = Mathf.Max(0.5f, ground.extents.z - inset);
            float rootY = ground.max.y;

            var existing = GameObject.Find(PatchName);
            if (existing != null)
            {
                Object.DestroyImmediate(existing);
            }

            Mesh mesh = BuildPatchMesh(ground.center, halfX, halfZ, rootY);
            if (mesh == null)
            {
                return;
            }

            Material material = GetOrCreateMaterial(rootY);
            if (material == null)
            {
                return;
            }

            var go = new GameObject(PatchName);
            go.transform.position = Vector3.zero;
            var filter = go.AddComponent<MeshFilter>();
            var renderer = go.AddComponent<MeshRenderer>();
            filter.sharedMesh = mesh;
            renderer.sharedMaterial = material;
            // 草只接收阴影，自己不投射。几万株草投出来的影子会糊满地面，
            // 而且草本来就贴着地面，影子也看不出什么形状。
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = true;

            Undo.RegisterCreatedObjectUndo(go, "Scatter Grass (Sprite)");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);

            Debug.Log("[IsoPixel] 精灵版草地已生成：" + BladeCount + " 株，范围 " +
                      (halfX * 2f).ToString("F1") + " x " + (halfZ * 2f).ToString("F1") +
                      " 米，根高度 y=" + rootY.ToString("F2") +
                      "。旧版草地不受影响，两个可以同时留着对比。");
        }

        [MenuItem("Tools/IsoPixel/清除草地", priority = 23)]
        public static void Clear()
        {
            var existing = GameObject.Find(PatchName);
            if (existing == null)
            {
                Debug.Log("[IsoPixel] 场景里没有 Grass Patch (Sprite)。");
                return;
            }

            Undo.DestroyObjectImmediate(existing);
            Debug.Log("[IsoPixel] 已删除 Grass Patch (Sprite)。");
        }

        private static bool TryGetGroundBounds(out Bounds bounds)
        {
            bounds = default;

            var ground = GameObject.Find("Ground");
            if (ground == null)
            {
                Debug.LogError("[IsoPixel] 场景里找不到名为 Ground 的物体，草要贴着地面撒，先在场景里建一块地面。");
                return false;
            }

            var renderer = ground.GetComponent<Renderer>();
            if (renderer == null)
            {
                Debug.LogError("[IsoPixel] Ground 上没有 Renderer，无法确定范围。");
                return false;
            }

            bounds = renderer.bounds;
            return true;
        }

        /// <summary>
        /// 生成整片草的 Mesh。
        ///
        /// 每株 4 个顶点：posOS 是 1x1 四边形，uv 是 0~1，
        /// uv1 = (根的世界 X, 根的世界 Z, 该株宽度米, 该株高度米)。
        /// 宽高按株随机后烘焙进顶点，所以 shader 里不再需要尺寸属性。
        /// 顶点全在原点附近，必须手动设置 bounds，否则会被视锥剔除。
        /// </summary>
        private static Mesh BuildPatchMesh(Vector3 center, float halfX, float halfZ, float rootY)
        {
            int count = BladeCount;

            var vertices = new Vector3[count * BladeShape.Length];
            var uvs = new Vector2[count * BladeShape.Length];
            var bladeData = new List<Vector4>(count * BladeShape.Length);
            var normals = new Vector3[count * BladeShape.Length];
            var triangles = new int[count * BladeTriangles.Length];

            // 和旧版用同一个种子：两版草的分布完全一致，方便逐株对比。
            var random = new System.Random(20261213);

            for (int i = 0; i < count; i++)
            {
                float rootX = center.x + (float)(random.NextDouble() * 2.0 - 1.0) * halfX;
                float rootZ = center.z + (float)(random.NextDouble() * 2.0 - 1.0) * halfZ;

                // 宽高各自 ±SizeVariation 的随机，让草地有高低起伏。
                float w = BaseWidth * (1f + ((float)random.NextDouble() - 0.5f) * SizeVariation);
                float h = BaseHeight * (1f + ((float)random.NextDouble() - 0.5f) * SizeVariation);

                var blade = new Vector4(rootX, rootZ, w, h);

                int vBase = i * BladeShape.Length;
                int tBase = i * BladeTriangles.Length;

                for (int v = 0; v < BladeShape.Length; v++)
                {
                    Vector2 s = BladeShape[v];
                    vertices[vBase + v] = new Vector3(s.x, s.y, 0f);
                    uvs[vBase + v] = new Vector2(s.x + 0.5f, s.y);
                    normals[vBase + v] = Vector3.up;
                    bladeData.Add(blade);
                }

                for (int t = 0; t < BladeTriangles.Length; t++)
                {
                    triangles[tBase + t] = vBase + BladeTriangles[t];
                }
            }

            var mesh = new Mesh { name = "GrassPatchSprite" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.normals = normals;
            mesh.triangles = triangles;
            mesh.SetUVs(1, bladeData);

            var bounds = new Bounds(
                new Vector3(center.x, rootY + 0.3f, center.z),
                new Vector3(halfX * 2f + 2f, 2f, halfZ * 2f + 2f));
            mesh.bounds = bounds;

            EnsureFolder(MeshDir);
            AssetDatabase.DeleteAsset(MeshPath);
            AssetDatabase.CreateAsset(mesh, MeshPath);
            AssetDatabase.SaveAssets();
            return AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
        }

        /// <summary>
        /// 首次生成时创建材质并绑好三张精灵；之后只更新根高度，不动已经调过的参数
        /// （和旧版工具同一个原则：重新散布不该覆盖你手调的颜色）。
        /// </summary>
        private static Material GetOrCreateMaterial(float rootY)
        {
            EnsureFolder(MaterialDir);

            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                var shader = Shader.Find(ShaderName);
                if (shader == null)
                {
                    Debug.LogError("[IsoPixel] 找不到 shader " + ShaderName +
                                   "，检查 Assets/Shaders/Grass/GrassBladeSprite.shader 是否编译通过。");
                    return null;
                }

                material = new Material(shader) { name = "M_Grass_Sprite" };

                // 只设这几个必要的值，其余留给 shader 默认值。
                ApplyMaterialDefaults(material);

                AssignTexture(material, "_GrassTexture", GrassTexPath);
                AssignTexture(material, "_AccentTexture1", Accent1TexPath);
                AssignTexture(material, "_AccentTexture2", Accent2TexPath);

                // 补丁噪声用的是和地面同一对贴图：草才会取到脚下的地板色。
                AssignTexture(material, "_Noise2", Noise2TexPath);
                AssignTexture(material, "_Noise3", Noise3TexPath);
                AssignTexture(material, "_WindNoise", WindNoiseTexPath);

                AssetDatabase.CreateAsset(material, MaterialPath);
            }

            material.SetFloat("_GrassRootY", rootY);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            return material;
        }

        /// <summary>
        /// 把材质参数设成调好的这套取值。shader 的默认值只是"能跑"，
        /// 这几个不填的话效果差很远：
        ///   - _FakePerspectiveScale 0.05：默认 0.3 太夸张，叶尖会缩成锥形
        ///   - _AccentFrequency2 0.01：默认 0.1 会让 10% 的草变成花，满屏黄点
        ///   - _ThresholdGradientSize 1：档位边界全软过渡（和 ToonLit 保持一致）
        ///   - _UseDither 1 / _DitherStrength 0.01：和地面同一档抖动
        /// </summary>
        private static void ApplyMaterialDefaults(Material material)
        {
            material.SetColor("_BaseColor", new Color(0.47843137f, 0.61960787f, 0.3529412f, 1f));
            material.SetColor("_Color2", new Color(0.5529412f, 0.70980394f, 0.3529412f, 1f));
            material.SetColor("_Color3", new Color(0.2901961f, 0.43137255f, 0.16470587f, 1f));

            material.SetFloat("_Cutoff", 0.5f);
            material.SetFloat("_Cuts", 3f);
            material.SetFloat("_Steepness", 1f);
            material.SetFloat("_Wrap", 0f);
            material.SetFloat("_ThresholdGradientSize", 1f);
            material.SetFloat("_UseDither", 1f);
            material.SetFloat("_DitherStrength", 0.01f);

            material.SetFloat("_AccentFrequency1", 0.001f);
            material.SetFloat("_AccentFrequency2", 0.01f);
            material.SetFloat("_AccentHeight1", 0.5f);
            material.SetFloat("_AccentHeight2", 0.5f);
            material.SetFloat("_AccentScale1", 1f);
            material.SetFloat("_AccentScale2", 1f);

            material.SetFloat("_FakePerspectiveScale", 0.05f);

            // 补丁噪波的采样比例和阈值必须和地面材质完全一致（M_Toon_Ground）：
            // 草色是"取脚下地面在噪声图上的同一个点"，比例差一点，草取到的就是
            // 另一块补丁，和地板对不上，看起来就是两张皮。
            material.SetFloat("_Noise2Scale", 0.05f);
            material.SetFloat("_Noise2Threshold", 0.3f);
            material.SetFloat("_Noise3Scale", 0.03f);
            material.SetFloat("_Noise3Threshold", 0.4f);

            material.SetFloat("_NoiseDivergeAngle", 10f);
            material.SetFloat("_WindSwayAngle", 60f);
            material.SetFloat("_WindNoiseScale", 0.071f);
            material.SetFloat("_WindNoiseSpeed", 0.2f);
            material.SetFloat("_WindNoiseThreshold", 0.365f);
            material.SetVector("_WindDirection", new Vector4(0f, 1f, 0f, 0f));
        }

        private static void AssignTexture(Material material, string property, string path)
        {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (texture == null)
            {
                Debug.LogWarning("[IsoPixel] 找不到贴图 " + path + "，属性 " + property + " 留空。");
                return;
            }

            material.SetTexture(property, texture);
        }

        private static void EnsureFolder(string path)
        {
            if (!AssetDatabase.IsValidFolder(path))
            {
                Directory.CreateDirectory(path);
                AssetDatabase.Refresh();
            }
        }
    }
}
