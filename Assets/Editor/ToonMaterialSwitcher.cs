// =============================================================================
// ToonMaterialSwitcher.cs —— 一键把测试体在 URP Lit 和 ToonLit 之间切换
//
// 用菜单脚本而不是手动一个个拖材质，是因为验收明暗模型要频繁来回切，手动换五个物体
// 很容易漏掉一个或者把引用挂乱。脚本切换是确定性的，也能一次换回来做对比：同一构图、
// 同一光照，只换明暗模型。
//
// 菜单在 Tools/IsoPixel 下面，「应用 Toon 材质」换成 ToonLit 并保留原来的 Lit 材质
// 不动，「还原 URP 材质」换回原来的。
//
// 换完场景是脏的，要自己 Ctrl+S。脚本不替你保存，因为保存会覆盖你手调过的其他东西。
// =============================================================================

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    public static class ToonMaterialSwitcher
    {
        private const string ShaderName = "IsoPixel/ToonLit";
        private const string ToonDir = "Assets/Materials/Toon";
        private const string LitDir = "Assets/Materials";

        // 场景里各物体原本用的材质，还原时按这张表对回去。
        private static readonly Dictionary<string, string> OriginalMaterialByObject =
            new Dictionary<string, string>
            {
                { "Ground",  "M_Ground" },
                { "Cube_A",  "M_Block_A" },
                { "Sphere",  "M_Block_A" },
                { "Cube_B",  "M_Block_B" },
                { "Capsule", "M_Block_B" },
            };

        [MenuItem("Tools/IsoPixel/应用 Toon 材质", priority = 12)]
        public static void ApplyToonMaterials()
        {
            Shader shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError($"[P5] 找不到 shader「{ShaderName}」。确认 " +
                               "Assets/Shaders/ToonLit/ToonLit.shader 编译通过（Console 里没有红色报错）。");
                return;
            }

            EnsureFolder(ToonDir);
            AssetDatabase.SaveAssets();

            int changed = 0;
            foreach (MeshRenderer renderer in FindDemoRenderers())
            {
                string objectName = renderer.gameObject.name;

                // 从物体当前的材质里取本色，保证换 shader 后颜色不变。
                // URP Lit 和 ToonLit 的属性名都是 _BaseColor，所以能直接读。
                Color baseColor = new Color(0.75f, 0.75f, 0.75f);
                Material current = renderer.sharedMaterial;
                if (current != null && current.HasProperty("_BaseColor"))
                {
                    baseColor = current.GetColor("_BaseColor");
                }

                Material toon = GetOrCreateToonMaterial(objectName, baseColor, shader);
                if (toon == null) continue;

                Undo.RecordObject(renderer, "P5 应用 ToonLit 材质");
                renderer.sharedMaterial = toon;
                EditorUtility.SetDirty(renderer);
                changed++;
            }

            EditorSceneManager.MarkSceneDirty(ActiveScene());
            Debug.Log($"[P5] 已把 {changed} 个物体换成 ToonLit。材质在 {ToonDir}/，" +
                      "参数在材质 Inspector 里调（Cuts / Steepness / Use Palette / Use Dither）。");
        }

        [MenuItem("Tools/IsoPixel/还原 URP 材质", priority = 13)]
        public static void RestoreLitMaterials()
        {
            int changed = 0;
            foreach (MeshRenderer renderer in FindDemoRenderers())
            {
                string objectName = renderer.gameObject.name;
                if (!OriginalMaterialByObject.TryGetValue(objectName, out string materialName)) continue;

                var lit = AssetDatabase.LoadAssetAtPath<Material>($"{LitDir}/{materialName}.mat");
                if (lit == null)
                {
                    Debug.LogWarning($"[P5] 找不到 {LitDir}/{materialName}.mat，" +
                                     $"跳过 {objectName}（把对应的 URP Lit 材质补齐就行）。");
                    continue;
                }

                Undo.RecordObject(renderer, "P5 还原 URP Lit 材质");
                renderer.sharedMaterial = lit;
                EditorUtility.SetDirty(renderer);
                changed++;
            }

            EditorSceneManager.MarkSceneDirty(ActiveScene());
            Debug.Log($"[P5] 已把 {changed} 个物体还原成 URP Lit。");
        }

        // ---------------------------------------------------------------------
        // 工具
        // ---------------------------------------------------------------------

        /// <summary>
        /// 找到场景里需要换材质的测试体。按名字过滤，而不是按图层或 tag ——
        /// 场景里就那几个固定名字的方块和球，按名字最直接。
        /// </summary>
        private static IEnumerable<MeshRenderer> FindDemoRenderers()
        {
            var all = Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None);
            foreach (MeshRenderer r in all)
            {
                if (OriginalMaterialByObject.ContainsKey(r.gameObject.name))
                {
                    yield return r;
                }
            }
        }

        /// <summary>
        /// 取或建一个 toon 材质。已存在就复用并刷新颜色 —— 这样重复执行不会
        /// 产生 M_Toon_Cube_A 1、M_Toon_Cube_A 2，你手调过的 Cuts 等参数也不会丢。
        /// </summary>
        private static Material GetOrCreateToonMaterial(string objectName, Color baseColor, Shader shader)
        {
            string path = $"{ToonDir}/M_Toon_{objectName}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);

            if (mat == null)
            {
                mat = new Material(shader) { name = $"M_Toon_{objectName}" };
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                // 材质在，但 shader 不是 ToonLit（比如 shader 名字改过）→ 重新挂。
                mat.shader = shader;
            }

            mat.SetColor("_BaseColor", baseColor);

            // 以下只在首次创建时设置，避免覆盖手调值。
            if (!mat.HasProperty("_Cuts") || mat.GetFloat("_Cuts") < 0.5f)
            {
                mat.SetFloat("_Cuts", 3f);
            }

            // 环境色默认跟场景的 Flat 环境光一致，否则 toon 的阴面会和
            // URP Lit 的阴面差一大截，对比时容易误判。
            if (RenderSettings.ambientMode == UnityEngine.Rendering.AmbientMode.Flat)
            {
                mat.SetColor("_AmbientColor", RenderSettings.ambientLight);
            }

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;

            int slash = path.LastIndexOf('/');
            string parent = path.Substring(0, slash);
            string leaf = path.Substring(slash + 1);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, leaf);
        }

        private static UnityEngine.SceneManagement.Scene ActiveScene()
        {
            return UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        }
    }
}
