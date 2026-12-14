// ============================================================================
//  PixelRendererFeature —— 低分辨率渲染管线（降采样 / 描边 / 合成 / 升采样）
// ----------------------------------------------------------------------------
//  每帧把相机颜色降到内部分辨率，在内部分辨率上算描边并合成，再锐化放大回屏幕。
//  相机那边（IsometricCameraRig）会把位置量化到像素网格上，两者配合才不抖。
//
//  内部分辨率固定为 640×360（常量，不暴露到 Inspector），而相机算吸附步长也要用它，
//  所以尺寸不直接互相引用，走静态桥 PixelRuntime：Feature 每帧把固定尺寸写进去，相机去读。
//  如果让相机直接拖一个 Feature 引用，场景里一旦忘了绑（serialized fileID 为 0），
//  吸附会静默失效，很难查。
// ============================================================================

using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace IsoPixel.Rendering
{
    /// <summary>
    /// 像素化渲染特性（Renderer Feature）。
    ///
    /// 使用方式：选中 Assets/Settings/PC_Renderer.asset → Add Renderer Feature →
    /// Pixel Renderer Feature，然后调 Inspector 上的参数。
    /// 关掉 Enable Pixelation 就回到原生分辨率，方便 A/B 对比。
    /// </summary>
    public class PixelRendererFeature : ScriptableRendererFeature
    {
        /// <summary>锐化升采样 shader 的路径。改名时这里和 .shader 里的 Shader "..." 要同时改。</summary>
        public const string SharpUpscaleShaderName = "Hidden/IsoPixel/SharpUpscale";

        /// <summary>描边（检测边）shader。</summary>
        public const string OutlineShaderName = "Hidden/IsoPixel/Outline";

        /// <summary>描边合成（把掩码 lerp 回颜色）shader。</summary>
        public const string OutlineCompositeShaderName = "Hidden/IsoPixel/OutlineComposite";

        /// <summary>内部分辨率宽度。固定值，不提供 Inspector 修改入口。</summary>
        public const int InternalWidth = 640;

        /// <summary>内部分辨率高度。固定值，不提供 Inspector 修改入口。</summary>
        public const int InternalHeight = 360;

        /// <summary>
        /// 升采样方式。切 Bilinear 立刻回到双线性的糊，切 Sharp 变硬块。
        /// </summary>
        public enum UpscaleMode
        {
            /// <summary>锐化双线性：硬块 + 1 屏幕像素过渡。</summary>
            Sharp = 0,

            /// <summary>普通双线性：整块渐变，用来对比。</summary>
            Bilinear = 1,
        }

        /// <summary>
        /// Inspector 上可调的参数。改成 [Serializable] 的普通类而不是 ScriptableObject，
        /// 这样参数直接存在 RendererData 资产里，不用额外维护一个 .asset 文件。
        /// </summary>
        [System.Serializable]
        public class Settings
        {
            [Tooltip("总开关。关掉后一帧都不会多跑，画面回到原生分辨率。")]
            public bool enablePixelation = true;

            [Header("升采样")]
            [Tooltip("Sharp：锐化升采样，像素块是硬的（P3）。\nBilinear：P2 的双线性，整块渐变发糊。\n切来切去是最直观的 A/B 对比。")]
            public UpscaleMode upscaleMode = UpscaleMode.Sharp;

            [Header("作用范围")]
            [Tooltip("是否也作用于 Scene 视图。\n摆场景、调几何体的时候建议关掉，否则视图里全是糊的，选物体很难受。")]
            public bool applyInSceneView = true;

            // =================================================================
            //  描边
            // =================================================================
            //  描边在低分辨率空间（640×360）里算，所以它的线宽天然是 1 个像素块。
            //  深度/法线用全分辨率——那不是"为了更清楚"，是判据本身只能在全分辨率上成立：
            //  降采样会把边界的"跳变"平均成"渐变"，而要检测的正是跳变。

            [Header("描边")]
            [Tooltip("描边总开关。关掉后不跑 Outline/Composite 两趟，也不请求 DepthNormals prepass。\n"
                   + "注意：它依赖像素化。像素化关掉时描边也会一起跳过。")]
            public bool enableOutline = true;

            [Tooltip("剪影线：物体外轮廓（深度不连续）。\n"
                   + "单独关掉它就是验收用的对照组：关掉后立方体的外圈暗线应该整条消失。")]
            public bool silhouette = true;

            [Tooltip("折痕线：物体内部的硬边（法线突变）。\n"
                   + "单独关掉它，立方体的棱线消失，但外圈还在。")]
            public bool crease = true;

            [Tooltip("采样半径，单位是低分辨率 texel。\n"
                   + "1 = 线宽一个像素块（默认）；2 = 两像素块粗，近看更像手绘描边。")]
            [Range(0.5f, 1.7f)]
            public float kernelRadius = 1f;

            [Tooltip("深度不连续阈值，单位是视空间距离（近似世界米）。\n"
                   + "调大 = 只有很明显的台阶才算边；调小 = 轻微的起伏也会出线。")]
            [Range(0.01f, 2f)]
            public float zDeltaCutoff = 0.25f;

            [Tooltip("面斜到什么程度开始放宽深度阈值。\n"
                   + "0.5 = 倾斜超过约 60° 才开始放宽；调低会让斜面的门槛更早变宽。")]
            [Range(0.1f, 0.95f)]
            public float angleZCutoff = 0.5f;

            [Tooltip("阈值最多放宽到原来的几倍。2 = 最多 (1 + 2) = 3 倍。\n"
                   + "调大能压住斜着看地板时的满屏线，但太大会漏掉真台阶。")]
            [Range(0f, 4f)]
            public float angleZScale = 2f;

            [Tooltip("剪影线的不透明度。1 = 实线。")]
            [Range(0f, 1f)]
            public float lineAlpha = 1f;

            [Tooltip("剪影线颜色 = 最近邻颜色 × 这个系数。\n"
                   + "0.4 = 压暗的本体色。不要设 0：纯黑线会让小物体看起来像贴纸。")]
            [Range(0f, 1f)]
            public float lineDarken = 0.4f;

            [Tooltip("折痕线的不透明度。折痕还会乘上法线突变的权重，所以整体是半透明过渡。")]
            [Range(0f, 1f)]
            public float creaseAlpha = 0.5f;

            [Tooltip("折痕线颜色 = 中心颜色 × (1 + 这个系数)。\n"
                   + "0.3 = 提亮，和压暗的剪影线在视觉上区分开。")]
            [Range(0f, 2f)]
            public float creaseBrighten = 0.3f;

            [Tooltip("法线差软阈值的下界：低于它完全不算折痕（挡住圆角、噪声、极缓曲面）。")]
            [Range(0f, 1f)]
            public float normalSmoothLow = 0.2f;

            [Tooltip("法线差软阈值的上界：高于它算满强度，中间线性过渡。\n"
                   + "和 low 拉开距离，线宽在临界角度上才不会忽粗忽细。")]
            [Range(0f, 1f)]
            public float normalSmoothHigh = 0.8f;

            // ------------------------------------------------------------------
            // 凸边高光
            // ------------------------------------------------------------------
            // 折痕只判断"这里折了"，凸边高光再判断"是向外凸的还是向内凹的、
            // 并且是不是朝着光"。朝光的外凸棱提亮，内向的凹棱保持暗。
            // 全部复用描边那一趟已经采好的深度和法线，不新增 pass、不新增采样。

            [Tooltip("凸边高光总开关。\n"
                   + "关掉它，折痕线回到 P4 的样子（纯提亮，不区分凸凹和朝向）。")]
            public bool convexHighlight = true;

            [Tooltip("受光凸棱的额外提亮量，叠加在 Crease Brighten 之上。\n"
                   + "0.8 + 0.3 = 棱比本体亮约 110%。")]
            [Range(0f, 2f)]
            public float convexBrighten = 0.8f;

            [Tooltip("高光线的不透明度，和折痕线的 Crease Alpha 分开调。\n"
                   + "比折痕实一点（0.6 vs 0.5）才能读成一条亮线而不是一层雾。")]
            [Range(0f, 1f)]
            public float convexAlpha = 0.6f;

            [Tooltip("凸凹判定的软化区间。\n"
                   + "切平面点乘的符号被除以它再 saturate，所以越小越硬、越大越柔。\n"
                   + "1 像素宽的棱上信号本来就小，调太大高光会糊掉。")]
            [Range(0.02f, 1f)]
            public float convexSoftness = 0.35f;

            [Tooltip("受光阈值：棱的平均法线和光方向点乘超过它才算朝光。\n"
                   + "0.25 = 大约 75° 以内都算受光。")]
            [Range(0f, 1f)]
            public float convexThreshold = 0.25f;

            [Tooltip("光方向，视空间（x 右、y 上、z 朝相机），所以它等价于屏幕空间的光。\n"
                   + "默认左上打光，符合等距像素画的习惯；改场景里的太阳不会影响它。")]
            public Vector3 convexLightDir = new Vector3(-0.6f, 0.6f, 0.3f);

            /// <summary>把描边参数写进材质。每帧调用一次，改 Inspector 立刻生效。</summary>
            public void ApplyOutlineTo(Material material)
            {
                if (material == null)
                    return;

                material.SetFloat(LineDarkenId, lineDarken);
                material.SetFloat(CreaseBrightenId, creaseBrighten);
                material.SetFloat(KernelRadiusId, kernelRadius);
                material.SetFloat(ZDeltaCutoffId, zDeltaCutoff);
                material.SetFloat(AngleZCutoffId, angleZCutoff);
                material.SetFloat(AngleZScaleId, angleZScale);
                material.SetFloat(LineAlphaId, lineAlpha);
                material.SetFloat(CreaseAlphaId, creaseAlpha);
                material.SetFloat(NormalSmoothLowId, normalSmoothLow);
                material.SetFloat(NormalSmoothHighId, normalSmoothHigh);
                material.SetFloat(SilhouetteOnId, silhouette ? 1f : 0f);
                material.SetFloat(CreaseOnId, crease ? 1f : 0f);

                material.SetFloat(ConvexOnId, convexHighlight ? 1f : 0f);
                material.SetFloat(ConvexBrightenId, convexBrighten);
                material.SetFloat(ConvexAlphaId, convexAlpha);
                material.SetFloat(ConvexSoftnessId, convexSoftness);
                material.SetFloat(ConvexThresholdId, convexThreshold);
                material.SetVector(ConvexLightDirId, convexLightDir);
            }

            // 参数名只在启动时哈希一次（SetFloat(string) 每次都算哈希，每帧十几个参数不值得）。
            private static readonly int LineDarkenId = Shader.PropertyToID("_LineDarken");
            private static readonly int CreaseBrightenId = Shader.PropertyToID("_CreaseBrighten");
            private static readonly int KernelRadiusId = Shader.PropertyToID("_KernelRadius");
            private static readonly int ZDeltaCutoffId = Shader.PropertyToID("_ZDeltaCutoff");
            private static readonly int AngleZCutoffId = Shader.PropertyToID("_AngleZCutoff");
            private static readonly int AngleZScaleId = Shader.PropertyToID("_AngleZScale");
            private static readonly int LineAlphaId = Shader.PropertyToID("_LineAlpha");
            private static readonly int CreaseAlphaId = Shader.PropertyToID("_CreaseAlpha");
            private static readonly int NormalSmoothLowId = Shader.PropertyToID("_NormalSmoothLow");
            private static readonly int NormalSmoothHighId = Shader.PropertyToID("_NormalSmoothHigh");
            private static readonly int SilhouetteOnId = Shader.PropertyToID("_SilhouetteOn");
            private static readonly int CreaseOnId = Shader.PropertyToID("_CreaseOn");
            private static readonly int ConvexOnId = Shader.PropertyToID("_ConvexOn");
            private static readonly int ConvexBrightenId = Shader.PropertyToID("_ConvexBrighten");
            private static readonly int ConvexAlphaId = Shader.PropertyToID("_ConvexAlpha");
            private static readonly int ConvexSoftnessId = Shader.PropertyToID("_ConvexSoftness");
            private static readonly int ConvexThresholdId = Shader.PropertyToID("_ConvexThreshold");
            private static readonly int ConvexLightDirId = Shader.PropertyToID("_ConvexLightDir");

            /// <summary>
            /// 算出这一帧要用的内部分辨率。尺寸固定为 640×360，只能在这里返回，
            /// 建 RT 和通知相机都用它，避免两处对不上。
            /// </summary>
            public void ResolveSize(out int width, out int height)
            {
                width = PixelRendererFeature.InternalWidth;
                height = PixelRendererFeature.InternalHeight;
            }
        }

        /// <summary>Inspector 上暴露的参数实例。</summary>
        public Settings settings = new Settings();

        // pass 实例复用，不要每帧 new（Render Graph 的 pass 对象是每次 Record 复用的）。
        private PixelationPass _pass;

        // 锐化材质：自己创建、自己销毁。用 HideAndDontSave 避免它被当成资产保存。
        private Material _upscaleMaterial;
        private Material _outlineMaterial;
        private Material _outlineCompositeMaterial;

        // 已经警告过的 shader 名。避免"每帧都找不到"时刷屏，同时允许重新导入后再报一次。
        private readonly System.Collections.Generic.HashSet<string> _warnedShaders = new System.Collections.Generic.HashSet<string>();

        public override void Create()
        {
            // 资产刚从序列化里恢复时 settings 可能为空（老版本数据），兜一下。
            settings ??= new Settings();

            _pass = new PixelationPass(settings)
            {
                // 插槽：所有后处理跑完之后。此时 cameraColor 就是最终画面。
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!settings.enablePixelation)
            {
                // 总开关关掉 → 主动通知相机「别再吸附了」。
                // 只在设成 true 时 Report、关掉时什么也不做的话，相机会一直拿着
                // 上一次的尺寸去吸附，于是「关掉像素化后画面不糊了，但移动还是一格一格跳」。
                PixelRuntime.Clear();
                return;
            }

            CameraType cameraType = renderingData.cameraData.cameraType;

            // 只处理 Game 视图和（可选地）Scene 视图。
            // Preview 相机（材质预览球、Prefab 预览）如果被降采样，看到的是假效果，直接跳过。
            if (cameraType != CameraType.Game && cameraType != CameraType.SceneView)
                return;

            if (cameraType == CameraType.SceneView && !settings.applyInSceneView)
                return;

            settings.ResolveSize(out int width, out int height);

            // 把「当前真实生效的尺寸」告诉相机，供它算像素吸附步长。
            //
            // 这里两种相机都上报，不做区分。原因（踩过的坑）：
            //   编辑器里 Game 视图并不是每一帧都渲染 —— 视图切到后台、或者你正盯着
            //   Scene 视图看的时候，Game 视图这一帧可能根本没画。如果只信 Game 相机的
            //   上报，相机就会以为「Feature 没在跑」，吸附时灵时不灵。
            // 两种相机用的是同一份 settings，上报的值必然一样，谁先渲谁报就行。
            PixelRuntime.Report(width, height);

            // 材质懒创建：Create() 可能在 shader 资产还没导入时就跑了（比如刚写完文件、
            // 编辑器正在刷新），那时候 Shader.Find 会返回 null。这里每帧兜一次，
            // 等 shader 导入完就自动恢复，不需要重启编辑器。
            _pass.upscaleMaterial = EnsureUpscaleMaterial();

            // 描边：总开关开着、且两个 shader 都在，才排这两趟。
            // 材质为 null 时 Pass 内部整体跳过描边，升采样直接从低分辨率颜色走（画面不变黑）。
            bool outlineActive = settings.enableOutline;
            _pass.outlineMaterial = outlineActive ? EnsureOutlineMaterial() : null;
            _pass.outlineCompositeMaterial = outlineActive ? EnsureOutlineCompositeMaterial() : null;

            // ★ 输入依赖必须每帧重新声明，不能写死在构造函数里。
            //   ConfigureInput 的语义是"这一趟要读什么"，URP 据此决定这一帧要不要生成
            //   _CameraDepthTexture / _CameraNormalsTexture（也就是要不要插 DepthNormals prepass）。
            //   写死的话，运行时关掉描边仍然会白跑一遍 prepass。
            ScriptableRenderPassInput input = ScriptableRenderPassInput.Color;
            if (_pass.outlineMaterial != null && _pass.outlineCompositeMaterial != null)
            {
                input |= ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal;
            }
            _pass.ConfigureInput(input);

            // 参数每帧写一次材质：Inspector 改完立刻生效，不用重启。
            settings.ApplyOutlineTo(_pass.outlineMaterial);

            renderer.EnqueuePass(_pass);
        }

        /// <summary>拿到锐化材质；shader 不可用时返回 null（pass 会自动退回双线性）。</summary>
        private Material EnsureUpscaleMaterial()
        {
            return EnsureMaterial(SharpUpscaleShaderName, ref _upscaleMaterial, "锐化升采样");
        }

        /// <summary>拿到描边材质；不可用时返回 null（pass 会跳过描边）。</summary>
        private Material EnsureOutlineMaterial()
        {
            return EnsureMaterial(OutlineShaderName, ref _outlineMaterial, "描边");
        }

        /// <summary>拿到描边合成材质；不可用时返回 null（pass 会跳过描边）。</summary>
        private Material EnsureOutlineCompositeMaterial()
        {
            return EnsureMaterial(OutlineCompositeShaderName, ref _outlineCompositeMaterial, "描边合成");
        }

        /// <summary>
        /// 三个 shader 共用的懒创建逻辑。
        /// 只在"这次找不到"的第一帧打一条警告（按 shader 名去重），避免每帧刷屏；
        /// 下次找到了就把记录清掉，这样重新导入 shader 后能再报一次错。
        /// </summary>
        private Material EnsureMaterial(string shaderName, ref Material cache, string label)
        {
            if (cache != null)
                return cache;

            Shader shader = Shader.Find(shaderName);
            if (shader == null || !shader.isSupported)
            {
                if (_warnedShaders.Add(shaderName))
                {
                    Debug.LogWarning(
                        $"[IsoPixel] 找不到可用的 shader 「{shaderName}」（{label}），该功能暂时跳过。" +
                        "检查 Assets/Shaders/PostProcess/ 下对应的 .shader 是否导入成功。");
                }
                return null;
            }

            _warnedShaders.Remove(shaderName);
            cache = CoreUtils.CreateEngineMaterial(shader);
            return cache;
        }

        protected override void Dispose(bool disposing)
        {
            // 材质是运行时 new 出来的，必须自己销毁，否则每次域重载泄漏一个。
            if (_upscaleMaterial != null)
            {
                CoreUtils.Destroy(_upscaleMaterial);
                _upscaleMaterial = null;
            }
            if (_outlineMaterial != null)
            {
                CoreUtils.Destroy(_outlineMaterial);
                _outlineMaterial = null;
            }
            if (_outlineCompositeMaterial != null)
            {
                CoreUtils.Destroy(_outlineCompositeMaterial);
                _outlineCompositeMaterial = null;
            }

            // pass 里还持有同一批引用，一并清空，避免域重载后残留一个已销毁的材质。
            if (_pass != null)
            {
                _pass.upscaleMaterial = null;
                _pass.outlineMaterial = null;
                _pass.outlineCompositeMaterial = null;
            }

            _pass = null;
        }
    }

    /// <summary>
    /// 「Pixel Renderer Feature 当前生效的内部分辨率」的静态桥。
    ///
    /// 不用 Inspector 引用的原因很简单：场景里一旦忘了绑定（serialized fileID 为 0），
    /// 吸附就会静默失效而且很难查，静态桥没有可漏掉的连线。
    ///
    /// 这里也故意不做「帧新鲜度」判断。最初记过上报的帧号，相机端要求上报距今不超过
    /// 一帧才算有效，结果实机上报出一条误报：编辑器里的 Game 视图并不保证每帧都渲染
    /// （切到后台，或者你正盯着 Scene 视图），帧号差轻松超过一帧，明明 Feature 在跑
    /// 却被判成没跑。现在只问有没有上报过：报过就用固定上报的 640×360，关掉总开关时
    /// Feature 主动 Clear，从来没报过就返回 false，相机不吸附并提示一次。
    /// </summary>
    public static class PixelRuntime
    {
        public static int InternalWidth { get; private set; }
        public static int InternalHeight { get; private set; }

        /// <summary>Feature 在 AddRenderPasses 里调用：记录当前生效的尺寸（固定 640×360）。</summary>
        public static void Report(int width, int height)
        {
            InternalWidth = width;
            InternalHeight = height;
        }

        /// <summary>Feature 发现总开关被关掉时调用：让相机别再用旧尺寸吸附。</summary>
        public static void Clear()
        {
            InternalWidth = 0;
            InternalHeight = 0;
        }

        /// <summary>
        /// 相机在 LateUpdate 里调用，问「该按多少像素吸附」。
        /// 只要 Feature 上报过就返回 true；从没上报过（没挂载 / 关着）返回 false。
        /// </summary>
        public static bool TryGetActiveHeight(out int height)
        {
            height = InternalHeight;
            return InternalHeight > 0;
        }

        /// <summary>
        /// 每次进入 Play 模式清一次。
        ///
        /// 工程开了「Enter Play Mode Options → 不重载域」，静态字段会跨 Play 会话留着，
        /// 上一次会话的尺寸会被当成这一次的结果，误报和「关不掉吸附」都会出现。
        /// SubsystemRegistration 在场景加载前执行，正是清状态的位置。
        /// （打包后的真机同样会跑，行为一致。）
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetForPlayMode()
        {
            InternalWidth = 0;
            InternalHeight = 0;
        }
    }

    /// <summary>
    /// 真正干活的全屏 pass：降采样 →（可选）描边 → 描边合成 → 升采样。
    ///
    /// 描边为什么必须擠进这个 pass 里、而不是单独做一个 Renderer Feature：
    ///   描边要读「降采样之后的低分辨率颜色」，那张 RT 是本 pass 的私有产物。
    ///   独立的 Feature 拿不到别的 Feature 的中间纹理，除非把它做成全局资源，
    ///   那样反而更难维护。放在同一趟里，四段之间的依赖关系一目了然。
    /// </summary>
    internal class PixelationPass : ScriptableRenderPass
    {
        private readonly PixelRendererFeature.Settings _settings;

        /// <summary>锐化材质。为 null 时自动退回双线性 blit（不会黑屏）。</summary>
        public Material upscaleMaterial;

        /// <summary>描边检测材质。为 null 时整段描边跳过（升采样直接从低分辨率颜色走）。</summary>
        public Material outlineMaterial;

        /// <summary>描边合成材质。为 null 时整段描边跳过。</summary>
        public Material outlineCompositeMaterial;

        /// <summary>描边掩码的全局纹理名。合成 shader 里按这个名字采样。</summary>
        private static readonly int OutlineTextureId = Shader.PropertyToID("_OutlineTexture");

        public PixelationPass(PixelRendererFeature.Settings settings)
        {
            _settings = settings;

            // ★ 关键的一句。
            // backbuffer（窗口那张图）是「只能写、不能采样」的，而我们要读它做降采样。
            // 设为 true 后，URP 会先把画面渲染到一张离屏中间纹理上，我们才有东西可读。
            // 忘了这句的典型症状：画面全黑，或者采样出来是垃圾数据。
            requiresIntermediateTexture = true;

            // 这里只声明颜色。深度/法线是「按需」的 —— Feature 会在 AddRenderPasses 里
            // 按 enableOutline 重新调用 ConfigureInput。写死在这里的话，关掉描边也会
            // 白跑一遍 DepthNormals prepass。
            ConfigureInput(ScriptableRenderPassInput.Color);
        }

        /// <summary>
        /// 传给渲染函数的上下文。Render Graph 要求你用「纯数据」描述这一趟要读什么、写什么，
        /// 而不是在 Record 阶段就执行绘制命令 —— 这样才能做依赖推导和资源重排。
        /// </summary>
        private class PassData
        {
            public TextureHandle source;
            public TextureHandle destination;

            // 描边合成用：描边检测写出的掩码。
            public TextureHandle mask;

            // 描边检测用：全分辨率深度 / 法线。
            public TextureHandle depth;
            public TextureHandle normals;

            public bool bilinear;
            public Material material;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            // Render Graph 的资源句柄都放在 frameData 里，按类型取。
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
            TextureHandle cameraTarget = resourceData.activeColorTexture;

            // 某些情况下（比如相机没启用）句柄可能是空的，直接跳过。
            if (!cameraTarget.IsValid())
                return;

            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();

            _settings.ResolveSize(out int width, out int height);

            bool useSharp = _settings.upscaleMode == PixelRendererFeature.UpscaleMode.Sharp
                            && upscaleMaterial != null;

            // ---- 建低分辨率 RT ----
            // 格式不要手写（比如写死 R8G8B8A8_UNorm），而是从相机描述符里抄。
            // 原因：工程是线性色彩空间，颜色目标带哪套 sRGB 编码必须跟相机完全一致，
            //      差一个标记就会整体偏亮或偏灰，而且很容易误判成「后处理写错了」。
            //
            // filterMode 这里其实不决定最终观感：锐化 shader 用的是自己声明的
            // sampler_LinearClamp（画质由 shader 里的数学决定），双线性路径用的是
            // Blitter 自己的采样器。保留 Bilinear 只是让 RT 在 Frame Debugger 里看着正常。
            TextureDesc lowResDesc = new TextureDesc(width, height)
            {
                colorFormat = cameraData.cameraTargetDescriptor.graphicsFormat,
                depthBufferBits = DepthBits.None,   // 只要颜色，不要深度
                useMipMap = false,
                filterMode = FilterMode.Bilinear,
                name = "_IsoPixelLowRes"
            };
            TextureHandle lowResColor = renderGraph.CreateTexture(lowResDesc);

            // ---------------------------------------------------------------
            // 第一趟：全分辨率 → 低分辨率（双线性平均）
            // ---------------------------------------------------------------
            // 降采样保持双线性是刻意的：3 倍缩小下它会做一次温和的平均，
            // 相当于免费的 2×2 超采样，能压掉远处细几何体的高频噪点。
            // 换成 Point 会更脆，但细线会整条消失。
            using (var builder = renderGraph.AddRasterRenderPass<PassData>("IsoPixel_Downsample", out var passData))
            {
                passData.source = cameraTarget;
                passData.destination = lowResColor;
                passData.bilinear = true;
                passData.material = null;

                // 声明依赖：读 cameraTarget，写 lowResColor。
                // Render Graph 靠这两行自己推导屏障和资源生命周期，不需要你手动 Transition。
                builder.UseTexture(passData.source, AccessFlags.Read);
                builder.SetRenderAttachment(passData.destination, 0, AccessFlags.Write);

                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                {
                    // 全屏三角形 + 采样源纹理，实现「缩放拷贝」。
                    // scaleBias (1,1,0,0) 表示 UV 原样铺满。
                    Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), 0f, data.bilinear);
                });
            }

            // ---------------------------------------------------------------
            // 第二、三趟：描边（可选）
            // ---------------------------------------------------------------
            // 数据流：
            //   lowResColor ──┬─→ Outline（+全分辨率深度/法线）─→ outlineMask(640×360)
            //                 └─→ Composite（lerp）─────────────→ composed(640×360)
            //
            // 为什么描边检测只跑一趟而升采样读 composed：
            //   掩码和合成都在低分辨率空间完成，升采样那趟完全不用改，
            //   线宽因此自动跟着像素块走。
            TextureHandle finalLowRes = lowResColor;

            TextureHandle depthTexture = resourceData.cameraDepthTexture;
            TextureHandle normalsTexture = resourceData.cameraNormalsTexture;

            bool canOutline = outlineMaterial != null
                              && outlineCompositeMaterial != null
                              && depthTexture.IsValid()
                              && normalsTexture.IsValid();

            if (canOutline)
            {
                // 掩码和合成结果用与颜色完全相同的描述（尺寸、过滤），但**掩码的格式必须带 alpha**。
                //
                // 坑：相机颜色目标在 HDR 下常常是 B10G11R11（11+11+10 位，没有 alpha 通道）。
                //     直接抄它的格式去建掩码，写出去的 alpha 会被静默丢弃，读回来恒等于 1，
                //     合成时 lerp(color, 线色, 1) 就把**整屏**替换成掩码的 rgb ——
                //     表现是「整屏变黑，只剩描边线」（线外面 rgb=0 所以是黑的）。
                // R8G8B8A8_UNorm：有 alpha、8 位精度，
                // 折痕那种半透明权重也不会被量化成 0/1。
                TextureDesc maskDesc = lowResDesc;
                maskDesc.name = "_IsoPixelOutlineMask";
                maskDesc.colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
                TextureHandle outlineMask = renderGraph.CreateTexture(maskDesc);

                TextureDesc composedDesc = lowResDesc;
                composedDesc.name = "_IsoPixelLowResOutlined";
                TextureHandle composed = renderGraph.CreateTexture(composedDesc);

                // ---- 趟 2：检测边，写掩码 ----
                using (var builder = renderGraph.AddRasterRenderPass<PassData>("IsoPixel_Outline", out var passData))
                {
                    passData.source = lowResColor;
                    passData.destination = outlineMask;
                    passData.depth = depthTexture;
                    passData.normals = normalsTexture;
                    passData.material = outlineMaterial;
                    passData.bilinear = false;

                    // depth/normals 用 UseTexture 声明读依赖。
                    // 它们本身是 URP 的全局纹理（_CameraDepthTexture / _CameraNormalsTexture），
                    // 这里这两行主要是告诉 Render Graph「别把它们提前释放」。
                    builder.UseTexture(passData.source, AccessFlags.Read);
                    builder.UseTexture(passData.depth, AccessFlags.Read);
                    builder.UseTexture(passData.normals, AccessFlags.Read);
                    builder.SetRenderAttachment(passData.destination, 0, AccessFlags.Write);

                    // 掩码写完之后把它挂成全局纹理 _OutlineTexture，供下一趟按名字采样。
                    // 用这个 API 而不是在 RenderFunc 里 SetGlobalTexture：后者属于
                    // 「修改全局状态」，Render Graph 需要额外声明才允许，而且依赖关系也说不清。
                    builder.SetGlobalTextureAfterPass(passData.destination, OutlineTextureId);

                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    {
                        // 全屏三角形画进 640×360 的掩码 RT：于是 shader 里
                        // _BlitTexture_TexelSize = 1/640、1/360，8 邻域步长天然是 1 个像素块。
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), data.material, 0);
                    });
                }

                // ---- 趟 3：把掩码合成回颜色 ----
                using (var builder = renderGraph.AddRasterRenderPass<PassData>("IsoPixel_OutlineComposite", out var passData))
                {
                    passData.source = lowResColor;
                    passData.mask = outlineMask;
                    passData.destination = composed;
                    passData.material = outlineCompositeMaterial;
                    passData.bilinear = false;

                    builder.UseTexture(passData.source, AccessFlags.Read);
                    // 这一行同时干两件事：保证掩码活到这一趟、以及排在这一趟之前（屏障推导）。
                    builder.UseTexture(passData.mask, AccessFlags.Read);
                    builder.SetRenderAttachment(passData.destination, 0, AccessFlags.Write);

                    builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                    {
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), data.material, 0);
                    });
                }

                finalLowRes = composed;
            }

            // ---------------------------------------------------------------
            // 第四趟：低分辨率 → 全分辨率，写回相机颜色目标
            // ---------------------------------------------------------------
            // 注意这里 source 和 destination 的关系：
            //   第一趟「读 cameraTarget、写 lowResColor」
            //   最后这趟「读 finalLowRes、写 cameraTarget」
            // 读写不在同一个 pass 里，所以合法；Render Graph 会自动插入
            // 「前一趟写完才能读」的同步，不需要你操心顺序。
            //   finalLowRes 在有描边时是 composed，没有描边时就是 lowResColor 本身 ——
            //   两种情况下这趟的代码完全一样。
            using (var builder = renderGraph.AddRasterRenderPass<PassData>("IsoPixel_Upsample", out var passData))
            {
                passData.source = finalLowRes;
                passData.destination = cameraTarget;
                passData.bilinear = true;
                passData.material = useSharp ? upscaleMaterial : null;

                builder.UseTexture(passData.source, AccessFlags.Read);
                builder.SetRenderAttachment(passData.destination, 0, AccessFlags.Write);

                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                {
                    if (data.material != null)
                    {
                        // 走锐化：Blitter 会把 source 绑到 shader 的 _BlitTexture 上，
                        // 于是 shader 里 _BlitTexture_TexelSize 也就自动是低分辨率图的尺寸。
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), data.material, 0);
                    }
                    else
                    {
                        // 兜底：没有材质（shader 没导入/不支持）时退回双线性，
                        // 保证画面至少是能看的，而不是黑屏。
                        Blitter.BlitTexture(context.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), 0f, data.bilinear);
                    }
                });
            }
        }
    }
}
