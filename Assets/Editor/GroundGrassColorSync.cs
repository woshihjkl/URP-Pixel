using UnityEditor;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    /// <summary>
    /// 地面材质改了颜色之后，自动把三个补丁色同步到草材质。
    ///
    /// 草 shader 不读地面材质，补丁颜色和噪声参数在 M_Grass_Sprite.mat 里另存一份；
    /// 这里做单向联动：地面是来源，草是跟随方。编辑器里每 0.25 秒检查一次，
    /// 这样 Inspector 里拖颜色（不一定已经落盘）和保存材质导入两种情况下都会同步。
    /// 同步内容：_BaseColor / _Color2 / _Color3、两张补丁噪声图及其 Scale/Threshold。
    /// 花的颜色、风参数、光照档位和其他材质参数不碰。
    /// </summary>
    public static class GroundGrassColorSync
    {
        private const string GroundMaterialPath = "Assets/Materials/Toon/M_Toon_Ground.mat";
        private const string GrassMaterialPath = "Assets/Materials/Grass/M_Grass_Sprite.mat";

        private static readonly string[] ColorProperties = { "_BaseColor", "_Color2", "_Color3" };
        private static readonly string[] FloatProperties = { "_Noise2Scale", "_Noise2Threshold", "_Noise3Scale", "_Noise3Threshold" };
        private static readonly string[] TextureProperties = { "_Noise2", "_Noise3" };
        private const double PollIntervalSeconds = 0.25;

        private static double s_NextPollTime;

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void OnEditorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_NextPollTime) return;
            s_NextPollTime = now + PollIntervalSeconds;

            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            SyncNow();
        }

        private static void SyncNow()
        {
            Material ground = AssetDatabase.LoadAssetAtPath<Material>(GroundMaterialPath);
            Material grass = AssetDatabase.LoadAssetAtPath<Material>(GrassMaterialPath);
            if (ground == null || grass == null) return;

            bool changed = false;
            for (int i = 0; i < ColorProperties.Length; i++)
            {
                string property = ColorProperties[i];
                if (!ground.HasProperty(property) || !grass.HasProperty(property)) continue;

                Color groundColor = ground.GetColor(property);
                if (ColorsClose(grass.GetColor(property), groundColor)) continue;

                grass.SetColor(property, groundColor);
                changed = true;
            }

            for (int i = 0; i < FloatProperties.Length; i++)
            {
                string property = FloatProperties[i];
                if (!ground.HasProperty(property) || !grass.HasProperty(property)) continue;

                float groundValue = ground.GetFloat(property);
                if (Mathf.Approximately(grass.GetFloat(property), groundValue)) continue;

                grass.SetFloat(property, groundValue);
                changed = true;
            }

            for (int i = 0; i < TextureProperties.Length; i++)
            {
                string property = TextureProperties[i];
                if (!ground.HasProperty(property) || !grass.HasProperty(property)) continue;

                Texture groundTexture = ground.GetTexture(property);
                if (grass.GetTexture(property) == groundTexture) continue;

                grass.SetTexture(property, groundTexture);
                changed = true;
            }

            if (!changed) return;

            // 保存草材质会让资源重新导入；下一轮轮询时颜色已相等，不会重复写入。
            EditorUtility.SetDirty(grass);
            // Play 模式下不急着落盘，退出 Play 后轮询还会再检查一次并保存。
            if (!EditorApplication.isPlaying) AssetDatabase.SaveAssetIfDirty(grass);
        }

        private static bool ColorsClose(Color a, Color b)
        {
            const float epsilon = 0.0001f;
            return Mathf.Abs(a.r - b.r) <= epsilon &&
                   Mathf.Abs(a.g - b.g) <= epsilon &&
                   Mathf.Abs(a.b - b.b) <= epsilon &&
                   Mathf.Abs(a.a - b.a) <= epsilon;
        }
    }
}
