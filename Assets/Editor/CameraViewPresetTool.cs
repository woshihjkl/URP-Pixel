using System.Globalization;
using IsoPixel;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    /// <summary>
    /// 把「当前玩出来的视角」存成摄像机初始视角。
    ///
    /// 用法：进 Play，右键拖 / 滚轮 / WASD 摆到想要的位置，点「记录当前视角」；
    /// 退出 Play 后会自动把这份数值写回相机云台的序列化字段，Ctrl+S 存场景即可。
    /// 记录下来的东西放在 EditorPrefs 里，所以跨 Play 切换不会丢。
    ///
    /// 为什么不在 Play 里直接写组件字段：退出 Play 时 Unity 会把场景恢复成
    /// 进入 Play 前的快照，Play 里改的序列化字段全都会被扔回来。
    /// </summary>
    public static class CameraViewPresetTool
    {
        private const string PrefsKey = "IsoPixel.CameraViewPreset";
        private const string PendingKey = "IsoPixel.CameraViewPreset.Pending";

        [InitializeOnLoadMethod]
        private static void Hook()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            // 刚退出 Play、场景已经被还原成编辑态快照：这时写入才能留在场景里。
            if (state != PlayModeStateChange.EnteredEditMode) return;
            if (EditorPrefs.GetBool(PendingKey, false))
            {
                ApplyPreset();
            }
        }

        [MenuItem("Tools/IsoPixel/记录当前视角", true)]
        private static bool ValidateRecord()
        {
            return Application.isPlaying;
        }

        [MenuItem("Tools/IsoPixel/记录当前视角", priority = 16)]
        private static void RecordCurrentView()
        {
            IsometricCameraRig rig = Object.FindFirstObjectByType<IsometricCameraRig>();
            if (rig == null)
            {
                EditorUtility.DisplayDialog("记录当前视角", "场景里找不到 IsometricCameraRig。", "好");
                return;
            }

            // 用「当前生效值」而不是目标值，因为阻尼还没跟上的时候两者不一样；
            // 你眼睛看到的画面对应的是当前值。
            Vector3 focus = rig.CurrentFocus;
            float yaw = rig.CurrentYaw;
            float pitch = rig.CurrentPitch;
            float size = rig.CurrentOrthoSize;

            string encoded = string.Join(";", new[]
            {
                focus.x.ToString("R", CultureInfo.InvariantCulture),
                focus.y.ToString("R", CultureInfo.InvariantCulture),
                focus.z.ToString("R", CultureInfo.InvariantCulture),
                yaw.ToString("R", CultureInfo.InvariantCulture),
                pitch.ToString("R", CultureInfo.InvariantCulture),
                size.ToString("R", CultureInfo.InvariantCulture),
            });

            EditorPrefs.SetString(PrefsKey, encoded);
            EditorPrefs.SetBool(PendingKey, true);

            Debug.Log($"[IsoPixel] 已记录当前视角：Focus={focus}，Yaw={yaw}，Pitch={pitch}，OrthoSize={size}。退出 Play 后会自动写回相机。");
        }

        [MenuItem("Tools/IsoPixel/应用已记录的视角", true)]
        private static bool ValidateApply()
        {
            return !Application.isPlaying && EditorPrefs.HasKey(PrefsKey);
        }

        [MenuItem("Tools/IsoPixel/应用已记录的视角", priority = 17)]
        private static void ApplyPreset()
        {
            if (!EditorPrefs.HasKey(PrefsKey))
            {
                EditorUtility.DisplayDialog("应用视角", "还没有记录过视角，先在 Play 里点「记录当前视角」。", "好");
                return;
            }

            string[] parts = EditorPrefs.GetString(PrefsKey).Split(';');
            if (parts.Length != 6)
            {
                Debug.LogWarning("[IsoPixel] 记录的视角数据损坏，忽略。");
                return;
            }

            Vector3 focus = new Vector3(
                float.Parse(parts[0], CultureInfo.InvariantCulture),
                float.Parse(parts[1], CultureInfo.InvariantCulture),
                float.Parse(parts[2], CultureInfo.InvariantCulture));
            float yaw = float.Parse(parts[3], CultureInfo.InvariantCulture);
            float pitch = float.Parse(parts[4], CultureInfo.InvariantCulture);
            float size = float.Parse(parts[5], CultureInfo.InvariantCulture);

            IsometricCameraRig rig = Object.FindFirstObjectByType<IsometricCameraRig>();
            if (rig == null)
            {
                Debug.LogWarning("[IsoPixel] 场景里找不到 IsometricCameraRig，先把相机云台放回场景。");
                return;
            }

            SerializedObject so = new SerializedObject(rig);
            so.FindProperty("focusPoint").vector3Value = focus;
            so.FindProperty("yaw").floatValue = yaw;
            so.FindProperty("pitch").floatValue = pitch;
            so.FindProperty("orthoSize").floatValue = size;
            so.ApplyModifiedProperties();

            // 编辑模式下直接把 Transform 也同步过去，Scene 视图能立刻看到新视角。
            rig.ApplyImmediate();
            EditorSceneManager.MarkSceneDirty(rig.gameObject.scene);

            EditorPrefs.SetBool(PendingKey, false);
            Selection.activeGameObject = rig.gameObject;
            Debug.Log($"[IsoPixel] 初始视角已写入相机，按 Ctrl+S 保存场景。Focus={focus}，Yaw={yaw}，Pitch={pitch}，OrthoSize={size}。");
        }
    }
}
