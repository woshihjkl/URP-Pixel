using UnityEngine;
using UnityEngine.Rendering;

namespace IsoPixel
{
    /// <summary>
    /// 昼夜循环：把 timeOfDay 换算成太阳方向、光色、光强和环境色，
    /// 并把 ToonLit / 草地需要的全局量（环境色、云影参数）写进 shader。
    ///
    /// 设计要点：
    /// 1. 颜色按「太阳高度」索引渐变，而不是按时间线性插值。
    ///    这样太阳接近地平线时颜色会自然变暖，过地平线时也不会跳变。
    /// 2. 环境色走 Shader.SetGlobalVector，材质不再各自维护一份 ——
    ///    改一次时间，地面、方块、草一起变。
    /// 3. 全局量的 alpha 通道当「已设置」标记：没有这个组件时 shader 会退回默认值，
    ///    所以场景里不挂它也不会变成全黑。
    /// 4. 云影只是给 shader 传参数，真正的采样在 ToonLit 的 GetCloudNoise 里，
    ///    不额外开 pass、不额外采样。
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("IsoPixel/Day Night Controller")]
    public sealed class DayNightController : MonoBehaviour
    {
        [Header("时间")]
        [Tooltip("0 = 午夜，0.25 = 日出，0.5 = 正午，0.75 = 日落。")]
        [Range(0f, 1f)]
        public float timeOfDay = 0.60f;

        [Tooltip("跑完一整天需要的秒数。")]
        [Min(1f)]
        public float dayDuration = 120f;

        [Tooltip("是否让时间自己走。关掉之后可以用 Inspector 里的滑块手动调。")]
        public bool isTimePassing = true;

        [Header("太阳 / 月亮")]
        [Tooltip("留空时会自动找 RenderSettings.sun 或场景里的方向光。")]
        public Light sun;

        [Min(0f)]
        public float maxSunIntensity = 1.4f;

        [Min(0f)]
        public float maxMoonIntensity = 0.15f;

        [Tooltip("太阳绕哪个方位角转。45° 让阴影朝等距视角的左下，和场景里的方块对齐。")]
        [Range(-180f, 180f)]
        public float orbitYaw = 45f;

        [Tooltip("太阳颜色，横轴 0 = 地平线，1 = 天顶。")]
        public Gradient sunColor;

        [Tooltip("月亮颜色。")]
        public Gradient moonColor;

        [Tooltip("环境色，横轴同上。夜里必须留一点亮度，否则暗部会死黑。")]
        public Gradient ambientColor;

        [Header("云影")]
        public bool enableCloudShadow = true;

        [Tooltip("无缝的云噪声（Repeat + Bilinear）。空着就不产生云影。")]
        public Texture cloudNoise;

        [Tooltip("云图在世界空间的实际尺寸（米）。越大，云斑越大。")]
        [Min(0.1f)]
        public float cloudScale = 50f;

        [Tooltip("云层高度。只影响投影的位移量，不影响云的形状。")]
        public float cloudWorldY = 20f;

        [Tooltip("云影的固定投射方向。方向跟太阳无关，所以夜里也有云影。")]
        public Vector3 cloudShadowDirection = new Vector3(0.2f, -1f, 0.2f);

        [Tooltip("云影的漂移速度，单位是「一个昼夜周期漂多少个 UV」。实际速度 = 这个值 / dayDuration。")]
        [Min(0f)]
        public float cloudSpeed = 0.02f;

        [Tooltip("云边的过渡速度。越大，云影边缘越硬。")]
        [Range(0.1f, 6f)]
        public float cloudContrast = 4f;

        [Tooltip("云噪声里高于这个值的部分才算云。噪声亮 = 云厚，暗 = 晴。")]
        [Range(0f, 1f)]
        public float cloudThreshold = 0.2f;

        [Tooltip("云飘动的方向（只取 XZ）。")]
        public Vector2 cloudDirection = new Vector2(1f, 0f);

        [Tooltip("云最浓时保留多少光照。0.55 = 遮掉 45%。太低压成一片死黑，草也会跟着看不见。")]
        [Range(0f, 1f)]
        public float cloudShadowMin = 0.55f;

        [Tooltip("两层云的漂移方向差角，越大越碎。")]
        [Range(0f, 45f)]
        public float cloudDivergeAngle = 10f;

        [Range(0.1f, 4f)]
        public float cloudPower = 1f;

        // ---- 全局量的 ID（缓存，避免每帧做字符串查找）----
        static readonly int GlobalAmbientId = Shader.PropertyToID("_GlobalAmbientColor");
        static readonly int CloudNoiseId = Shader.PropertyToID("_CloudNoise");
        static readonly int CloudLightDirectionId = Shader.PropertyToID("_CloudLightDirection");
        static readonly int CloudStrengthId = Shader.PropertyToID("_CloudStrength");
        static readonly int CloudDirectionId = Shader.PropertyToID("_CloudDirection");
        static readonly int CloudScaleId = Shader.PropertyToID("_CloudScale");
        static readonly int CloudWorldYId = Shader.PropertyToID("_CloudWorldY");
        static readonly int CloudSpeedId = Shader.PropertyToID("_CloudSpeed");
        static readonly int CloudContrastId = Shader.PropertyToID("_CloudContrast");
        static readonly int CloudThresholdId = Shader.PropertyToID("_CloudThreshold");
        static readonly int CloudShadowMinId = Shader.PropertyToID("_CloudShadowMin");
        static readonly int CloudDivergeAngleId = Shader.PropertyToID("_CloudDivergeAngle");
        static readonly int CloudPowerId = Shader.PropertyToID("_CloudPower");

        void OnEnable()
        {
            EnsureDefaults();
            Apply();
        }

        void OnDisable()
        {
            // 组件被关掉/删掉时把全局量恢复成「未设置」，让 shader 回退到材质默认值。
            // 否则场景会停留在最后一次 Apply 的颜色上，看起来像"删了组件也没反应"。
            Shader.SetGlobalVector(GlobalAmbientId, Vector4.zero);
            Shader.SetGlobalVector(CloudLightDirectionId, Vector4.zero);
            Shader.SetGlobalFloat(CloudStrengthId, 0f);
        }

        void OnValidate()
        {
            EnsureDefaults();
            Apply();
        }

        void Update()
        {
            // 只有运行时才推进时间；编辑器里拖滑块是主用法。
            if (isTimePassing && Application.isPlaying && dayDuration > 0f)
            {
                timeOfDay = Mathf.Repeat(timeOfDay + Time.deltaTime / dayDuration, 1f);
            }

            Apply();
        }

        /// <summary>
        /// 根据当前 timeOfDay 刷新光照和全局量。滑块变化、运行、首次启用都会走这里。
        /// </summary>
        public void Apply()
        {
            if (sun == null) return;

            // 时间 → 太阳高度角。angle 从 -90°（午夜）转到 270°，sin 即高度。
            float angle = (timeOfDay - 0.25f) * Mathf.PI * 2f;
            float height = Mathf.Sin(angle);   // -1（正下方）..1（天顶）
            float yawRad = orbitYaw * Mathf.Deg2Rad;

            // 太阳绕 orbitYaw 指定的方位角在垂直面上转。
            Vector3 horizonDir = new Vector3(Mathf.Cos(yawRad), 0f, Mathf.Sin(yawRad));
            // 指向太阳的单位向量（从场景指向光源）。
            Vector3 toSun = (Vector3.up * height + horizonDir * Mathf.Cos(angle)).normalized;

            bool isDay = height > 0f;
            float day01 = Mathf.Clamp01(height);

            // 月亮在太阳的正对面。如果直接沿用太阳的方向，日落后光线会从地下打上来，
            // 顶面瞬间全黑、侧面反而亮 —— 这就是日落那一帧"闪一下"的来源。
            // 夜里把方向取反，月亮依旧从上方照下来。
            Vector3 travelDir = isDay ? -toSun : toSun;

            // 接近地平线时淡出，避免"啪"一下从有光变没光。
            float intensity01 = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(day01 * 3f));
            // 月亮同理：太阳落下去之后它才慢慢亮起来，而不是瞬间跳到满强度。
            float night01 = Mathf.Clamp01(-height * 3f);

            sun.transform.rotation = Quaternion.LookRotation(travelDir, Vector3.up);
            sun.intensity = isDay ? maxSunIntensity * intensity01 : maxMoonIntensity * night01;
            sun.color = isDay ? sunColor.Evaluate(day01) : moonColor.Evaluate(0.5f);

            // 环境色同样按高度取样。夜里 day01 = 0，取渐变最左端。
            Color ambient = ambientColor.Evaluate(day01);
            Shader.SetGlobalVector(GlobalAmbientId, new Vector4(ambient.r, ambient.g, ambient.b, 1f));

            ApplyCloud();
        }

        /// <summary>
        /// 云影。方向固定写在 cloudShadowDirection 上，跟太阳转到哪没关系，
        /// 所以白天黑夜都有云影，太阳落下去那一刻也不会突然消失。
        /// 速度的单位是"一个昼夜周期漂多少个 UV"，再除以 dayDuration 换成每秒，
        /// 这样改昼夜长度的时候云不会莫名变快变慢。
        /// </summary>
        void ApplyCloud()
        {
            bool active = enableCloudShadow && cloudNoise != null;
            Shader.SetGlobalFloat(CloudStrengthId, active ? 1f : 0f);
            if (!active)
            {
                Shader.SetGlobalVector(CloudLightDirectionId, Vector4.zero);
                return;
            }

            Shader.SetGlobalVector(CloudLightDirectionId, cloudShadowDirection.normalized);
            Shader.SetGlobalTexture(CloudNoiseId, cloudNoise);
            Shader.SetGlobalVector(CloudDirectionId, new Vector4(cloudDirection.x, cloudDirection.y, 0f, 0f));
            Shader.SetGlobalFloat(CloudScaleId, cloudScale);
            Shader.SetGlobalFloat(CloudWorldYId, cloudWorldY);
            Shader.SetGlobalFloat(CloudContrastId, cloudContrast);
            Shader.SetGlobalFloat(CloudThresholdId, cloudThreshold);
            Shader.SetGlobalFloat(CloudShadowMinId, cloudShadowMin);
            Shader.SetGlobalFloat(CloudDivergeAngleId, cloudDivergeAngle);
            Shader.SetGlobalFloat(CloudPowerId, cloudPower);

            // 时间暂停时云也停：速度归零，而不是让云自己继续飘。
            float speed = (isTimePassing && dayDuration > 0f) ? cloudSpeed / dayDuration : 0f;
            Shader.SetGlobalFloat(CloudSpeedId, speed);
        }

        /// <summary>
        /// 补默认值。Gradient 不能写成字段初始化器（序列化会覆盖），所以在这里兜底。
        /// </summary>
        void EnsureDefaults()
        {
            if (sun == null)
            {
                sun = RenderSettings.sun;
                if (sun == null)
                {
                    var lights = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
                    foreach (var l in lights)
                    {
                        if (l.type == LightType.Directional) { sun = l; break; }
                    }
                }
            }

            if (sunColor == null) sunColor = BuildGradient(
                (0.00f, new Color(1.00f, 0.42f, 0.18f)),
                (0.30f, new Color(1.00f, 0.72f, 0.45f)),
                (0.70f, new Color(1.00f, 0.95f, 0.85f)),
                (1.00f, new Color(1.00f, 1.00f, 0.97f)));

            if (moonColor == null) moonColor = BuildGradient(
                (0.00f, new Color(0.42f, 0.52f, 0.85f)),
                (1.00f, new Color(0.62f, 0.70f, 0.95f)));

            if (ambientColor == null) ambientColor = BuildGradient(
                (0.00f, new Color(0.10f, 0.13f, 0.22f)),
                (0.30f, new Color(0.20f, 0.24f, 0.34f)),
                (0.70f, new Color(0.31f, 0.35f, 0.43f)),
                (1.00f, new Color(0.36f, 0.40f, 0.48f)));
        }

        static Gradient BuildGradient(params (float t, Color c)[] keys)
        {
            var g = new Gradient();
            var colorKeys = new GradientColorKey[keys.Length];
            var alphaKeys = new GradientAlphaKey[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                colorKeys[i] = new GradientColorKey(keys[i].c, keys[i].t);
                alphaKeys[i] = new GradientAlphaKey(1f, keys[i].t);
            }
            g.SetKeys(colorKeys, alphaKeys);
            return g;
        }
    }
}
