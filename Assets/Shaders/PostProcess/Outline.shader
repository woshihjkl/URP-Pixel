// =============================================================================
// Outline.shader —— 像素空间描边：判断这一像素"是不是一条边"
//
// 降采样加锐化之后画面已经是硬边像素块了，但物体和地面交界处只是两个色块相碰，没有线。
// 像素画里线是最便宜的边界符号，一个像素就够；没有它，形状相近的两个色块在低分辨率
// 下会糊成一片。
//
// 这一趟画在低分辨率 RT 上，所以每个 fragment 就是一个低分辨率像素，
// _BlitTexture_TexelSize 是 1/640、1/360 这种量级，8 邻域的步长是一个 texel，
// 折成屏幕就是 3×3 的范围，线宽天然等于一个像素块。要是改到全分辨率去画 1 物理像素
// 的线，锐化升采样会把它采成 0 或 3 像素，相机一动就闪。
//
// 输入是低分辨率颜色（第一趟降采样的产物）、全分辨率深度、全分辨率法线。
// 深度和法线都不能降采样，降采样会把跳变平均成渐变，而跳变正是这里要找的东西。
//
// 两种线的判据不一样。剪影线看深度不连续：邻居比中心更近就算边，线画在背景那一侧，
// 物体边缘不会被描边吃掉一圈。折痕线看对向邻居的法线差是否对称：光滑曲面上法线是
// 均匀变化的，对向差接近 0，天然不画线，只有硬边才会出现不对称。
//
// 凸边高光在这两套判据之外再加一条：折痕只说明这里折了一下，不区分外凸还是
// 内凹。外凸的棱朝着光就该比周围亮，内凹的保持暗。实现上不额外采样，复用已经算好的
// vp/vn，用切平面符号判凸凹、用两面的平均法线判受光。
//
// 走过的弯路留个档，免得以后重试。局地梯度归一化阈值（用左右/上下的深度差预测
// 平面本该有多大的台阶）能清掉远处地面的误判，但薄面片的台阶会被当成异常，整条边消失；
// 要求 8 邻域里至少 N 个邻居命中能压住单像素虚线，代价是草叶尖这种细长物体的边没了；
// 用邻居法线补一条"物体压在地面上的缝"，在低分辨率下和剪影线重叠，只能靠调参取舍；
// 给侧对相机的面加一道朝向门能消掉薄面片的深色条纹，但正常的侧视轮廓会被一起掐掉，
// 转相机时有时无。这几种都回退了，现在用的是 facing 自适应阈值加任意邻居命中。
// =============================================================================

Shader "Hidden/IsoPixel/Outline"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "Outline"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

            // ---- 线色 ----
            // 剪影线 = 最近邻颜色 × _LineDarken（压暗，不是纯黑：纯黑线会让物体像贴纸）
            float _LineDarken;
            // 折痕线 = 中心颜色 × (1 + _CreaseBrighten)（提亮，和剪影线在视觉上区分开）
            float _CreaseBrighten;

            // ---- 剪影 ----
            // 8 邻域的采样步长（以低分辨率 texel 为单位）
            float _KernelRadius;
            // 深度不连续的基准阈值（视空间单位 = 世界米）
            float _ZDeltaCutoff;
            // 面越"侧对"相机，阈值越宽，避免斜着看地板时满屏线
            float _AngleZCutoff;
            float _AngleZScale;
            // 剪影线的最终不透明度 / 开关
            float _LineAlpha;
            float _SilhouetteOn;

            // ---- 折痕 ----
            // 对向法线差的软阈值上下界
            float _NormalSmoothLow;
            float _NormalSmoothHigh;
            float _CreaseAlpha;
            float _CreaseOn;

            // ---- 凸边高光 ----
            // 折痕里"向外凸"且"朝向光源"的那一半，提亮成受光棱。
            // 注意它不是新的一趟 pass：全部复用上面已经采好的 vp / vn，只多几个点乘。
            float _ConvexOn;
            // 提亮系数：和 _CreaseBrighten 相加，所以这是"额外的"亮度
            float _ConvexBrighten;
            // 高光的权重（可以和折痕线不同的透明度）
            float _ConvexAlpha;
            // 凸凹判定的软化区间：把 -s（切平面符号）映射到 0..1，避免硬切产生锯齿
            float _ConvexSoftness;
            // 受光阈值：flat normal 和光方向点乘超过它才算"朝光"
            float _ConvexThreshold;
            // 光方向（视空间 = 屏幕空间，x 右 y 上 z 朝相机）
            float3 _ConvexLightDir;

            // ------------------------------------------------------------------
            // 把 (uv, 原始深度) 还原成视空间坐标。
            //
            // 为什么不能直接比原始深度：深度缓冲在透视下是非线性的（近处精度高），
            // 同样 0.01 的差值在近处是 1 厘米、远处可能是 10 米，阈值没法定。
            // 视空间 z 是线性的，差多少就是多少米。
            //
            // 注意 UNITY_UV_STARTS_AT_TOP：D3D 系平台 uv 原点在左上，
            // 而裁剪空间 y 轴朝上，这里要翻一下，否则位置算出来是上下颠倒的。
            // （我们的相机是正交，w=1，但同一套代码对透视也对，不需要分开写。）
            // ------------------------------------------------------------------
            float3 ReconstructViewPos(float2 uv, float rawDepth)
            {
                float4 clipPos = float4(uv * 2.0 - 1.0, rawDepth, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                    clipPos.y = -clipPos.y;
                #endif

                float4 viewPos = mul(UNITY_MATRIX_I_P, clipPos);
                return viewPos.xyz / viewPos.w;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;

                // 一步 = 一个低分辨率 texel（再乘半径）。这就是"线宽对齐像素格子"的来源。
                float2 stepUV = _BlitTexture_TexelSize.xy * max(_KernelRadius, 0.001);

                // 3×3 采样：vp = 视空间位置，vn = 视空间法线，sampleUVs 留着给取色用。
                float3 vp[9];
                float3 vn[9];
                float2 sampleUVs[9];

                [unroll]
                for (int k = 0; k < 9; k++)
                {
                    // k / 3 是整数除法：(0,1,2) → 行 0，(3,4,5) → 行 1，(6,7,8) → 行 2
                    float2 off = float2((k % 3) - 1, (k / 3) - 1);
                    float2 suv = uv + off * stepUV;
                    sampleUVs[k] = suv;

                    float rawDepth = SampleSceneDepth(suv);
                    vp[k] = ReconstructViewPos(suv, rawDepth);

                    // SampleSceneNormals 给的是世界空间法线；facing 判据要视空间，
                    // 而正交相机下世界→视空间只是一个固定旋转，乘一遍即可。
                    float3 normalWS = SampleSceneNormals(suv);
                    vn[k] = mul((float3x3)UNITY_MATRIX_V, normalWS);
                }

                // ------------------------------------------------------------------
                // 自适应深度阈值
                // ------------------------------------------------------------------
                // vn[4].z = 中心法线在视线方向的分量。正对相机 → 1，侧对相机 → 0。
                // facing 因此是"这个面有多斜"：0 = 正对，1 = 完全侧对。
                float facing = 1.0 - vn[4].z;
                // 只有斜到一定程度才开始放宽（angleZCutoff 之前完全不放宽）。
                float t01 = saturate((facing - _AngleZCutoff) / (1.0 - _AngleZCutoff));
                // 正对：阈值 = zDeltaCutoff；侧对：阈值 = zDeltaCutoff * (1 + angleZScale)。
                // 地板就属于后者，所以不会满屏线。
                float zThresh = _ZDeltaCutoff * (t01 * _AngleZScale + 1.0);

                // ------------------------------------------------------------------
                // 剪影：8 邻域里只要有"更近"的邻居，中心就是背景侧的一点
                // ------------------------------------------------------------------
                // 用 8 邻域而不是 4 邻域：4 邻域在 45° 的斜边上会漏检，
                // 线会断成一段一段。
                // 注意不要写 const：const 数组在部分编译器上要求下标必须是字面量，
                // 而这里的下标来自循环变量（靠 [unroll] 展开），去掉 const 更保险。
                int neighbors[8] = { 0, 1, 2, 3, 5, 6, 7, 8 };
                // 上下左右：折痕判据和深度抑制只用这 4 个
                int cardinals[4] = { 1, 3, 5, 7 };

                bool hasLine = false;
                int closestIdx = 4;
                // 视空间里相机朝 -Z 看，所以 z 越大 = 越近。
                float maxZ = vp[4].z;

                [unroll]
                for (int s = 0; s < 8; s++)
                {
                    int idx = neighbors[s];

                    // 邻居比中心近出超过阈值 → 这里是一条深度不连续边。
                    // 方向是刻意的：线画在"中心这一侧"（也就是背景侧），
                    // 物体本身不会被吃掉一圈。
                    if ((vp[idx].z - vp[4].z) > zThresh)
                    {
                        hasLine = true;
                    }

                    // 顺便记下最近的邻居，线的颜色用它（= 前景物体的本体色）。
                    if (vp[idx].z > maxZ)
                    {
                        maxZ = vp[idx].z;
                        closestIdx = idx;
                    }
                }

                // ------------------------------------------------------------------
                // 折痕：对向邻居的"法线差之差"
                // ------------------------------------------------------------------
                // d = 1 - dot(中心, 邻居)：0 = 同向，1 = 垂直。
                // 光滑曲面上法线均匀变化 → 上下的 d 差不多 → 差值 ≈ 0。
                // 折边上一边几乎不变、另一边突然转 → 差值很大。
                float dTop    = 1.0 - dot(vn[4], vn[cardinals[0]]);
                float dLeft   = 1.0 - dot(vn[4], vn[cardinals[1]]);
                float dRight  = 1.0 - dot(vn[4], vn[cardinals[2]]);
                float dBottom = 1.0 - dot(vn[4], vn[cardinals[3]]);

                float contrast = max(abs(dTop - dBottom), abs(dLeft - dRight));

                // 软阈值：0.2 以下完全不算，0.8 以上满强度，中间线性过渡。
                // 用硬阈值的话，线宽会在临界角度上忽粗忽细。
                // 上界强制比下界大一点：两个参数被调成相等时 smoothstep 是除以零，
                // 属于未定义行为（和下面那个 sstep bug 同一类问题）。
                float normalDifference = smoothstep(_NormalSmoothLow, max(_NormalSmoothHigh, _NormalSmoothLow + 1e-3), contrast);

                // 轮廓处深度跳变的同时法线也跳变，折痕会在这里重复报一条线，
                // 和剪影叠成 2 像素宽。所以先量"这里是不是深度边"，再把它从折痕里减掉。
                //
                // 注意：saturate 在减完之后再做。顺序反了减不掉。
                float invDepthDifference = 0.0;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    int idx = cardinals[i];
                    // 中心比邻居近出多少（各自 clamp 到 0..1，累加后再 clamp）
                    invDepthDifference += clamp(vp[4].z - vp[idx].z, 0.0, 1.0);
                }
                invDepthDifference = clamp(invDepthDifference, 0.0, 1.0);

                // 这里如果写成 smoothstep(0.9, 0.9, x)：两个边界相等 = 除以零，
                // 标准里是未定义行为（多数编译器折叠成 step，但 x 恰好等于 0.9 时可能出 NaN）。
                // 改成 step 语义等价、没有 UB。乘 10 再 clamp 是为了把 0/1 放大成 0/1 的硬开关。
                invDepthDifference = clamp(step(0.9, invDepthDifference) * 10.0, 0.0, 1.0);

                float creaseWeight = saturate(normalDifference - invDepthDifference);

                // ------------------------------------------------------------------
                // 凸边高光：折痕里再分"外凸 / 内凹"
                // ------------------------------------------------------------------
                // 思路：真正处在棱上的那一像素，它的"邻居侧"是另一个面。
                // 取法线差最大的那个方向作为"棱对面的面"，拿到它的法线 n_n。
                //
                // 凸凹的符号用「切平面」判断：
                //   把 (邻居位置 - 中心位置) 归一化成方向，去点乘中心法线。
                //   外凸的棱是"往下折"的，邻居落在切平面下方 → 点乘为负；
                //   内凹的棱是"往上折"的，邻居落在切平面上方 → 点乘为正。
                // 为什么先归一化：相邻两像素的距离只有 1 个 texel，长度会随缩放/
                //   距离变化，直接点乘阈值没法固定；归一化后只留方向，判据就对尺度免疫。
                int edgeNb = 4;
                float bestNormalDiff = 0.0;
                if (dTop > bestNormalDiff)    { bestNormalDiff = dTop;    edgeNb = 1; }
                if (dLeft > bestNormalDiff)   { bestNormalDiff = dLeft;   edgeNb = 3; }
                if (dRight > bestNormalDiff)  { bestNormalDiff = dRight;  edgeNb = 5; }
                if (dBottom > bestNormalDiff) { bestNormalDiff = dBottom; edgeNb = 7; }

                float3 edgeDir = vp[edgeNb] - vp[4];
                float convexSign = 0.0;
                // 两处退化保护：采样点几乎重合时方向无意义；法线为零向量（法线图缺失）时
                // normalize 会出 NaN，一旦 NaN 流进 rgb，屏幕上就是一团雪花。
                float centerNormalLen2 = dot(vn[4], vn[4]);
                if (dot(edgeDir, edgeDir) > 1e-12 && centerNormalLen2 > 1e-6)
                {
                    float3 centerNormal = vn[4] * rsqrt(centerNormalLen2);
                    convexSign = dot(centerNormal, normalize(edgeDir));
                }

                // convexSign < 0 → 外凸。除以 softness 把符号变成 0..1 的软权重。
                float convexWeight = saturate(-convexSign / max(_ConvexSoftness, 1e-4));

                // flat normal = 两个面法线的平均，也就是"这条棱整体的朝向"。
                // 用它判断受光，而不是用叉积求棱方向：
                //   叉积在两面接近平行时长度趋近 0，归一化会炸；平均法线只在
                //   两面完全相反时退化，而那种情况已经是剪影，走不到这个分支。
                float3 midSum = vn[4] + vn[edgeNb];
                float midLen2 = dot(midSum, midSum);
                float litWeight = 0.0;
                // 两重退化保护：法线相反时 midSum 趋近 0；光方向被调成 (0,0,0) 时 normalize 出 NaN。
                if (midLen2 > 1e-6 && dot(_ConvexLightDir, _ConvexLightDir) > 1e-6)
                {
                    float3 flatNormal = midSum * rsqrt(midLen2);
                    float lit = saturate(dot(flatNormal, normalize(_ConvexLightDir)));
                    // 阈值附近用一小段过渡，避免棱整条忽亮忽灭。
                    litWeight = smoothstep(_ConvexThreshold, _ConvexThreshold + 0.15, lit);
                }

                // 外凸 × 受光 = 高光权重
                float convexHighlight = _ConvexOn > 0.5 ? convexWeight * litWeight : 0.0;

                // ------------------------------------------------------------------
                // 输出：rgb = 线颜色，a = 线的权重（0 = 没线）
                // ------------------------------------------------------------------
                float3 rgb = float3(0.0, 0.0, 0.0);
                float alpha = 0.0;

                if (_SilhouetteOn > 0.5 && hasLine)
                {
                    // 取最近邻的颜色：线带上前景物体的色调，而不是一刀切的黑色。
                    float3 closestColor = SAMPLE_TEXTURE2D_LOD(_BlitTexture, sampler_LinearClamp, sampleUVs[closestIdx], 0).rgb;
                    rgb = closestColor * _LineDarken;
                    alpha = _LineAlpha;
                }
                else if (_CreaseOn > 0.5 && creaseWeight > 0.0)
                {
                    // 折痕取中心色提亮。
                    float3 centerColor = SAMPLE_TEXTURE2D_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rgb;
                    // 基础折痕：+_CreaseBrighten；凸边高光再叠一层 +_ConvexBrighten。
                    rgb = centerColor * (1.0 + _CreaseBrighten + _ConvexBrighten * convexHighlight);
                    // 高光比普通折痕更实（默认 0.5 → 0.6），让它能读成"一条亮线"。
                    alpha = creaseWeight * lerp(_CreaseAlpha, _ConvexAlpha, convexHighlight);
                }

                return half4(rgb, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
