using UnityEditor;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    /// <summary>
    /// 把 DayNightController 挂到场景里的方向光上，并把云噪声贴上。
    ///
    /// 做成菜单而不是自动添加，是因为「挂不挂昼夜系统」应该由场景决定：以后可能还有
    /// 需要固定光照的展示场景，不能靠脚本偷偷改。
    /// </summary>
    public static class DayNightSetup
    {
        const string CloudNoisePath = "Assets/Textures/Noise/CloudNoise.png";

        [MenuItem("Tools/IsoPixel/挂载昼夜", false, 14)]
        static void Attach()
        {
            Light sun = RenderSettings.sun;
            if (sun == null)
            {
                // 场景里没设 RenderSettings.sun 时，退而求其次找第一盏方向光。
                foreach (var light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                {
                    if (light.type == LightType.Directional) { sun = light; break; }
                }
            }

            if (sun == null)
            {
                Debug.LogError("[IsoPixel] 场景里没有方向光，先建一盏再挂昼夜控制器。");
                return;
            }

            var controller = sun.GetComponent<DayNightController>();
            if (controller == null)
            {
                controller = Undo.AddComponent<DayNightController>(sun.gameObject);
            }

            Undo.RecordObject(controller, "Setup Day Night");
            controller.sun = sun;

            var noise = AssetDatabase.LoadAssetAtPath<Texture>(CloudNoisePath);
            if (noise != null) controller.cloudNoise = noise;
            else Debug.LogWarning("[IsoPixel] 没找到 " + CloudNoisePath + "，云影会保持关闭。");

            // 把太阳登记成 RenderSettings.sun：URP 用它算主光，不设的话改方向可能不生效。
            RenderSettings.sun = sun;

            EditorUtility.SetDirty(controller);
            Selection.activeGameObject = sun.gameObject;
            Debug.Log("[IsoPixel] 昼夜控制器已挂到 " + sun.name + "，拖 timeOfDay 滑块即可预览。");
        }
    }
}
