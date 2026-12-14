// =============================================================================
// IsometricCameraRig.cs —— 等距（正交）相机的云台
//
// Pivot 只管看向哪儿（位置、yaw、pitch），Camera 是它的子物体，只管沿视线退后一段。
// 拆成两级是因为像素吸附要直接改 Pivot 的世界位置，Pivot 摆在场景里看得见，
// 调吸附偏移时才有参照物。正交相机下画面大小只由 orthographicSize 决定，distance
// 只影响近远裁剪和阴影精度，改它不会让画面变大——这点和透视相机正好相反，最容易搞混。
//
// 像素吸附把相机位置量化到内部分辨率的格子，画面里的东西就只在整像素上位移。
// 不吸附的话，一个世界点映到低分辨率网格里的落点每帧都在变，物体边缘会在相邻像素
// 之间来回跳（pixel crawling）。吸附步长要跟 PixelRendererFeature 的内部分辨率一致。
//
// 输入直接读 Input System 的静态设备，工程只启用了 Input System 包，不需要再建
// Action Asset。
//
// 阻尼用 1 - exp(-k*dt) 而不是 Lerp(a, b, speed*dt)：后者的第三个参数会随帧率变化，
// 30 帧和 144 帧手感完全不同；前者在任意帧率下衰减曲线都一致。
// =============================================================================

using IsoPixel.Rendering;
using UnityEngine;
using UnityEngine.InputSystem;

namespace IsoPixel
{
    [DisallowMultipleComponent]
    [AddComponentMenu("IsoPixel/Isometric Camera Rig")]
    public class IsometricCameraRig : MonoBehaviour
    {
        [Header("构图")]
        [Tooltip("相机注视的世界坐标，Pivot 就摆在这个点上。P3 的像素吸附会直接改这个值。")]
        [SerializeField] private Vector3 focusPoint = new Vector3(0f, 1f, 0f);

        [Tooltip("水平朝向，绕世界 Y 轴的角度。45° 是等距视角的经典取值。")]
        [SerializeField] private float yaw = 45f;

        [Tooltip("俯仰角。90° 为正上方俯视，接近 0° 接近平视。")]
        [SerializeField] private float pitch = 30f;

        [Tooltip("相机沿自身 forward 后退的距离。正交相机下它只影响裁剪，不影响构图大小。")]
        [SerializeField] private float distance = 25f;

        [Header("正交缩放")]
        [Tooltip("正交尺寸：屏幕纵向可见的世界高度 = 2 * orthographicSize。")]
        [SerializeField] private float orthoSize = 5f;
        [SerializeField] private float minOrthoSize = 3f;
        [SerializeField] private float maxOrthoSize = 12f;

        [Tooltip("滚轮每一格改变的比例。用乘法缩放，手感在任何尺寸下一致。")]
        [SerializeField] private float zoomStep = 0.12f;

        [Tooltip("缩放的跟手程度，越大越快追上目标值。")]
        [SerializeField] private float zoomSharpness = 12f;

        [Header("轨道")]
        [Tooltip("鼠标每移动 1 像素转多少度。")]
        [SerializeField] private float orbitSpeed = 0.2f;
        [SerializeField] private float minPitch = 15f;
        [SerializeField] private float maxPitch = 75f;
        [Tooltip("旋转的跟手程度。")]
        [SerializeField] private float orbitSharpness = 14f;

        [Header("平移")]
        [Tooltip("WASD 平移速度，单位：世界单位/秒。")]
        [SerializeField] private float panSpeed = 6f;

        [Header("像素吸附")]
        [Tooltip("开：相机位置量化到内部分辨率的像素网格上，画面按整像素跳动，消除边缘抖动。\n关：相机连续移动，画面会一直有碎点闪烁（这是 P2 的状态），用来做 A/B 对比。")]
        [SerializeField] private bool pixelSnap = true;

        [Tooltip("亚像素补偿（P3.5）。\n" +
                 "吸附会把相机挪动最多半个像素，画面因此整体偏了一点；这个开关把挪动的那点零头\n" +
                 "通过 _PixelPanOffset 交给升采样 shader 抵消掉，画面看起来又能连续移动。\n" +
                 "关：整幅画面以 1 像素为单位跳变（P3 的状态）。\n" +
                 "开：跳动消失，但极慢速平移时边缘会有轻微的亚像素毛边。")]
        [SerializeField] private bool snapCompensation = true;

        [Header("引用")]
        [Tooltip("留空时会在 Awake 里自动找子物体上的 Camera。")]
        [SerializeField] private Camera targetCamera;

        [Header("调试")]
        [SerializeField] private bool drawFocusGizmo = true;

        // ---- 运行时状态 -----------------------------------------------------
        // 目标值由输入直接改写；当前值每帧用指数阻尼追向目标值。
        // 两者分开，是为了让「输入很硬、表现很软」。
        private Vector3 _curFocus, _targetFocus;
        private float _curYaw, _targetYaw;
        private float _curPitch, _targetPitch;
        private float _curSize, _targetSize;

        // 像素吸附拿不到内部分辨率时只警告一次，避免每帧刷屏。
        private bool _warnedNoPixelResolution;

        // 全局 shader 变量 _PixelPanOffset 的 ID（每帧写一次，避免字符串哈希的重复开销）。
        private static readonly int PixelPanOffsetId = Shader.PropertyToID("_PixelPanOffset");

        /// <summary>当前实际生效的正交尺寸（算 texel 大小要用）。</summary>
        public float CurrentOrthoSize => _curSize;

        /// <summary>当前实际生效的注视点（吸附基准）。</summary>
        public Vector3 CurrentFocus => _curFocus;

        /// <summary>当前实际生效的水平朝向（视角记录工具读它）。</summary>
        public float CurrentYaw => _curYaw;

        /// <summary>当前实际生效的俯仰角（视角记录工具读它）。</summary>
        public float CurrentPitch => _curPitch;

        private void Awake()
        {
            if (targetCamera == null)
            {
                targetCamera = GetComponentInChildren<Camera>();
            }

            // 首帧不做插值，直接从目标值开始，避免相机从原点飞过来。
            _curFocus = _targetFocus = focusPoint;
            _curYaw = _targetYaw = yaw;
            _curPitch = _targetPitch = pitch;
            _curSize = _targetSize = orthoSize;

            // 每次进 Play 都给「没收到内部分辨率」这条提示一次重新说话的机会。
            // 工程关着域重载，静态/实例字段会跨会话残留，不清的话提示只会出现一次，之后就再也看不见了。
            _warnedNoPixelResolution = false;

            Apply();
        }

        private void OnValidate()
        {
            // Inspector 里拖参数时也保证范围合法，避免出现 pitch = 120 这种看着莫名其妙的画面。
            pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            orthoSize = Mathf.Clamp(orthoSize, minOrthoSize, maxOrthoSize);
            if (maxOrthoSize < minOrthoSize) maxOrthoSize = minOrthoSize;
        }

        private void LateUpdate()
        {
            // 相机必须在所有物体移动完之后再更新，否则会看到一帧的滞后。
            // 用 unscaledDeltaTime：暂停游戏（timeScale = 0）时相机仍然能动。
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) return;

            ReadInput(dt);

            // 三条独立的阻尼：旋转、缩放、平移。分开调，手感才好分别修。
            _curYaw = Mathf.Lerp(_curYaw, _targetYaw, Damp(orbitSharpness, dt));
            _curPitch = Mathf.Lerp(_curPitch, _targetPitch, Damp(orbitSharpness, dt));
            _curSize = Mathf.Lerp(_curSize, _targetSize, Damp(zoomSharpness, dt));
            _curFocus = Vector3.Lerp(_curFocus, _targetFocus, Damp(orbitSharpness, dt));

            Apply();
        }

        /// <summary>帧率无关的阻尼系数：1 - e^(-k*dt)。</summary>
        private static float Damp(float sharpness, float dt)
        {
            return 1f - Mathf.Exp(-sharpness * dt);
        }

        private void ReadInput(float dt)
        {
            var mouse = Mouse.current;
            var kb = Keyboard.current;

            // --- 右键拖拽：旋转 ---------------------------------------------
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue();
                _targetYaw += delta.x * orbitSpeed;

                // 屏幕 y 向下为正，pitch 减小 = 相机压低 = 更接近平视，所以这里取负号。
                _targetPitch -= delta.y * orbitSpeed;
                _targetPitch = Mathf.Clamp(_targetPitch, minPitch, maxPitch);
            }

            // --- 滚轮：缩放 --------------------------------------------------
            if (mouse != null)
            {
                float scroll = mouse.scroll.ReadValue().y;

                // 不同平台/后端的 scroll 量级差别很大，这里只取符号，保证一格一格地缩。
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    _targetSize *= 1f - Mathf.Sign(scroll) * zoomStep;
                    _targetSize = Mathf.Clamp(_targetSize, minOrthoSize, maxOrthoSize);
                }
            }

            // --- WASD：平移注视点 --------------------------------------------
            if (kb != null)
            {
                float h = 0f, v = 0f;
                if (kb.aKey.isPressed) h -= 1f;
                if (kb.dKey.isPressed) h += 1f;
                if (kb.sKey.isPressed) v -= 1f;
                if (kb.wKey.isPressed) v += 1f;

                if (h != 0f || v != 0f)
                {
                    // 只绕 Y 轴取朝向：平视时按 W 也该是「往屏幕上方走」，
                    // 而不是往天空里钻。
                    Quaternion flat = Quaternion.Euler(0f, _curYaw, 0f);
                    Vector3 forward = flat * Vector3.forward;
                    Vector3 right = flat * Vector3.right;

                    Vector3 dir = (forward * v + right * h).normalized;
                    _targetFocus += dir * (panSpeed * dt);
                }
            }
        }

        /// <summary>把当前状态写到 Transform 和 Camera 上。</summary>
        private void Apply()
        {
            // 先算旋转：吸附要用相机自己的 right / up 两根轴，旋转定下来这两根轴才定下来。
            Quaternion rotation = Quaternion.Euler(_curPitch, _curYaw, 0f);

            // raw 是「阻尼算出来的、还没吸附的位置」；snapped 是真正写回 Transform 的位置。
            // 两者之差就是 snapError，下一行要拿它做亚像素补偿。
            Vector3 rawPosition = _curFocus;
            Vector3 snappedPosition = rawPosition;

            // ★ 吸附必须在所有平滑之后：这里是整条链路的最后一步。
            if (pixelSnap)
            {
                snappedPosition = SnapToPixelGrid(rawPosition, rotation);
            }

            transform.SetPositionAndRotation(snappedPosition, rotation);

            if (targetCamera == null) return;

            targetCamera.orthographic = true;
            targetCamera.orthographicSize = _curSize;

            // 相机永远挂在 Pivot 正后方，朝向与 Pivot 一致。
            targetCamera.transform.localPosition = new Vector3(0f, 0f, -distance);
            targetCamera.transform.localRotation = Quaternion.identity;
            targetCamera.transform.localScale = Vector3.one;

            // 亚像素补偿：把吸附丢掉的零头还给画面。
            // 注意这里必须放在「orthographicSize 已经写好」之后读 _curSize，
            // 否则换算用的可见高度和真正渲染用的一致不了。
            UpdatePixelPanOffset(rawPosition, snappedPosition, rotation);
        }

        /// <summary>
        /// 亚像素补偿：吸附把相机挪到了格子上，画面内容跟着偏了 -snapError，
        /// 这里把零头换算成 UV 写进 `_PixelPanOffset`，让 SharpUpscale 采样时偏回来。
        /// 相机站在格子上，每个低分辨率 texel 仍精确铺满整数个屏幕像素；内容位置连续，
        /// 眼睛看到的就是平滑移动而不是整像素跳。
        ///
        /// UV 的 0..1 覆盖整个可见范围（宽 = orthoSize*2*aspect，高 = orthoSize*2），
        /// 世界位移除以可见尺寸就是 UV 位移，换算到 texel 单位两边是自洽的。
        ///
        /// 副作用是 `_PixelPanOffset` 属于全局变量，Scene 视图也会吃这个值；
        /// applyInSceneView 打开时 Scene 视图会跟着偏最多半个 texel，调场景觉得视图
        /// 有轻微跳动的话关掉就行。
        /// </summary>
        private void UpdatePixelPanOffset(Vector3 rawPosition, Vector3 snappedPosition, Quaternion rotation)
        {
            // 任意一环不成立就清零。必须每帧显式写：全局变量会跨帧、跨场景保留，
            // 漏写一次就会把上一帧的偏移一直留在 shader 里。
            if (!pixelSnap || !snapCompensation || targetCamera == null || _curSize <= 0f)
            {
                Shader.SetGlobalVector(PixelPanOffsetId, Vector4.zero);
                return;
            }

            float aspect = targetCamera.aspect;
            float visibleHeight = _curSize * 2f;
            float visibleWidth = visibleHeight * aspect;

            // aspect 理论上不会是 0，但万一 targetCamera 还没初始化好，
            // 除零会得到 Infinity 并让整屏错位，这里宁可跳过补偿。
            if (visibleWidth <= 0f || visibleHeight <= 0f)
            {
                Shader.SetGlobalVector(PixelPanOffsetId, Vector4.zero);
                return;
            }

            // 余量是「吸附前 - 吸附后」，方向跟相机被挪动的方向相反，
            // 正好是 shader 需要加回去的量，所以不用再取负号。
            Vector3 error = rawPosition - snappedPosition;

            Vector3 axisRight = rotation * Vector3.right;
            Vector3 axisUp = rotation * Vector3.up;

            float uvX = Vector3.Dot(error, axisRight) / visibleWidth;
            float uvY = Vector3.Dot(error, axisUp) / visibleHeight;

            Shader.SetGlobalVector(PixelPanOffsetId, new Vector4(uvX, uvY, 0f, 0f));
        }

        /// <summary>
        /// 把注视点量化到内部分辨率的像素网格上。
        ///
        /// 不能直接对世界坐标取整：相机是斜着看的，世界 X 轴和屏幕横向根本不是同一个
        /// 方向。要先把位置投影到相机自己的 right / up 轴上，在这两根轴上取整，再沿同样
        /// 的轴把余量减回去，这样相机转到任何角度都对。
        ///
        /// 步长 = orthographicSize*2 / internalHeight，也就是一个低分辨率像素在屏幕上
        /// 覆盖多少世界单位。
        /// </summary>
        private Vector3 SnapToPixelGrid(Vector3 position, Quaternion rotation)
        {
            if (!PixelRuntime.TryGetActiveHeight(out int internalHeight))
            {
                if (!_warnedNoPixelResolution && Time.frameCount > 30)
                {
                    _warnedNoPixelResolution = true;
                    Debug.LogWarning(
                        "[IsoPixel] 像素吸附已开启，但 Pixel Renderer Feature 一次都没有上报过内部分辨率。\n" +
                        "检查两处：① PC_Renderer.asset 的 Renderer Features 列表里有 Pixel Renderer Feature？" +
                        "② 它的 Enable Pixelation 勾着？\n" +
                        "（场景里必须有相机在渲染；如果 Game 视图和 Scene 视图都被遮挡，这条也会出现。）" +
                        "吸附暂时按原样不生效。");
                }
                return position;
            }

            float texelSize = _curSize * 2f / internalHeight;
            if (texelSize <= 0f)
            {
                return position;
            }

            Vector3 axisRight = rotation * Vector3.right;
            Vector3 axisUp = rotation * Vector3.up;

            // 把世界坐标换算成「相机屏幕平面坐标」：沿两根轴做投影。
            float x = Vector3.Dot(position, axisRight);
            float y = Vector3.Dot(position, axisUp);

            float snappedX = Quantize(x, texelSize);
            float snappedY = Quantize(y, texelSize);

            // 沿轴把差值补回去。只动屏幕平面内的两个方向，视线方向（深度）不参与，
            // 否则相机会前后窜，正交下画面不变但近远裁剪/阴影会抖。
            return position
                   + axisRight * (snappedX - x)
                   + axisUp * (snappedY - y);
        }

        /// <summary>
        /// 量化到 step 的整数倍。
        ///
        /// 不用 Mathf.Round：它是「银行家舍入」（0.5→0、1.5→2、2.5→2），
        /// 正好落在半格上时方向不一致，相机会在半格附近来回跳。
        /// floor(x + 0.5) 保证「.5 一律向上」，行为确定。
        /// </summary>
        private static float Quantize(float value, float step)
        {
            return Mathf.Floor(value / step + 0.5f) * step;
        }

        // ---- 供外部（场景构建脚本 / 后续的像素吸附）调用 --------------------

        /// <summary>绑定相机并立即应用一次参数。场景构建脚本用它，免得靠 Reset 的时机。</summary>
        public void BindCamera(Camera cam)
        {
            targetCamera = cam;
            ApplyImmediate();
        }

        /// <summary>把当前值与目标值直接对齐并应用（编辑模式下也能立刻看到结果）。</summary>
        public void ApplyImmediate()
        {
            _curFocus = _targetFocus = focusPoint;
            _curYaw = _targetYaw = yaw;
            _curPitch = _targetPitch = pitch;
            _curSize = _targetSize = orthoSize;
            Apply();
        }

        private void OnDrawGizmosSelected()
        {
            if (!drawFocusGizmo) return;

            // 画一个小十字，标出相机真正盯着的那个点。
            Gizmos.color = Color.yellow;
            Vector3 p = Application.isPlaying ? _curFocus : focusPoint;
            Gizmos.DrawWireSphere(p, 0.15f);
            Gizmos.DrawLine(p + Vector3.left * 0.6f, p + Vector3.right * 0.6f);
            Gizmos.DrawLine(p + Vector3.forward * 0.6f, p + Vector3.back * 0.6f);
        }
    }
}
