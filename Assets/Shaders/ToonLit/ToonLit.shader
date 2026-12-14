// -----------------------------------------------------------------------------
// IsoPixel/ToonLit
//
// 用途：把连续光照压成 N 档色块，配合低分辨率管线出像素画质感。
//
// 为什么需要它：
//   URP/Lit 的漫反射是连续渐变。在 640×360 的内部画面里，一个受光面可能只有
//   几十像素宽，连续渐变经过量化 + 锐化升采样后会变成一条很脏的过渡带；
//   而且相机一转，同一面落到不同像素格上，颜色会连续地"呼吸"。
//   量化成 2~4 档之后，值不到阈值就不再变化，画面是"跳"的，不是"呼吸"的。
//
// 设计要点：
//   · 量化放在阴影之前：先得到阶梯值，再乘阴影衰减，这样明暗边和阴影边是
//     两条独立的硬边。如果反过来先乘阴影再量化，阴影会跟着明暗档一起跳。
//   · 四个 pass 缺一不可。其中 DepthNormals 是描边的命脉：折痕判据读的
//     就是 _CameraNormalsTexture，而这张图由每个材质的 DepthNormals pass 填充。
//     漏掉它不会有任何报错，只是 toon 物体身上的折痕线会凭空消失。
//   · UnityPerMaterial 全部字段放在 ToonLitInput.hlsl 里，四个 pass 只 include
//     一次，保证 SRP Batcher 的 CBUFFER 布局完全一致。
//
// 不支持（当前需求用不到）：附加光源、光照探针 SH、法线贴图、光照贴图、
// 附加光照的阴影、GPU Instancing。
// -----------------------------------------------------------------------------
Shader "IsoPixel/ToonLit"
{
    Properties
    {
        // ---- 基础色 ----
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)

        // ---- 输出模式 ----
        // 关：color = albedo * (阶梯光照 + 环境色)
        // 开：color = albedo * 三色渐变（暗/中/亮各给一个乘数）
        [Toggle] _UsePalette ("Use Palette", Float) = 0
        _HighlightColor ("Palette / Highlight", Color) = (1, 1, 1, 1)
        _MidtoneColor ("Palette / Midtone", Color) = (0.7, 0.7, 0.7, 1)
        _ShadowColor ("Palette / Shadow", Color) = (0.3, 0.3, 0.4, 1)

        // ---- 阶梯化参数 ----
        _Cuts ("Cuts", Range(1, 8)) = 3
        _Steepness ("Steepness", Range(0.25, 4)) = 1
        _Wrap ("Wrap", Range(-1, 1)) = 0
        // 0 = 纯硬边。>0 时每档交界处加一段 smoothstep 过渡，宽度 = 档宽 × 该值。
        // 地面的取值是 1（过渡区覆盖整个档，接近连续渐变），小物件保持 0 走硬边。
        _ThresholdGradientSize ("Threshold Gradient Size", Range(0, 1)) = 0.2

        // ---- 抖动（单独开关，默认关）----
        // 4×4 Bayer 网纹，用来在两档之间做像素级混合。开启后画面会出现棋盘
        // 噪点，这是像素画常用的技法，但和锐化升采样叠加会显得脏，所以默认关。
        [Toggle] _UseDither ("Use Dither", Float) = 0
        _DitherStrength ("Dither Strength", Range(0, 1)) = 0.1

        // ---- 环境光 ----
        // 全局环境色没有接昼夜系统那套（_GlobalAmbientColor），用材质参数代替。
        // 给 0 的话阴面会全黑，调试时先设成场景环境光同色。
        _AmbientColor ("Ambient Color", Color) = (0.32, 0.36, 0.45, 1)

        // ---- 地面补丁 ----
        // 两张可平铺噪声按世界 XZ 采样，超过阈值就换色，得到大块的深浅草地。
        // 默认关：方块、球这类小物体不需要，打开反而会让它们染色斑。
        [MaterialToggle] _UsePatch ("Use Patch", Float) = 0
        _Color2 ("Patch / Color 2", Color) = (0.553, 0.710, 0.353, 1)
        _Noise2 ("Patch / Noise 2", 2D) = "white" {}
        _Noise2Scale ("Patch / Noise 2 Scale", Range(0, 1)) = 0.05
        _Noise2Threshold ("Patch / Noise 2 Threshold", Range(0, 1)) = 0.3
        _Color3 ("Patch / Color 3", Color) = (0.290, 0.431, 0.165, 1)
        _Noise3 ("Patch / Noise 3", 2D) = "white" {}
        _Noise3Scale ("Patch / Noise 3 Scale", Range(0, 0.1)) = 0.03
        _Noise3Threshold ("Patch / Noise 3 Threshold", Range(0, 1)) = 0.4
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "Queue" = "Geometry"
        }

        // =====================================================================
        // 主体：前向光照
        // =====================================================================
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ToonVert
            #pragma fragment ToonFrag

            // 阴影采样必须声明这些关键字，否则 GetMainLight(shadowCoord) 会拿到
            // 恒为 1 的 shadowAttenuation —— 不报错，只是阴影不生效。
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile _ _FORWARD_PLUS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            // TransformWorldToShadowCoord 定义在 Shadows.hlsl；Lighting.hlsl 通常已经
            // 间接包含它，但显式写一遍不花成本（头文件有 include guard），也免得
            // 将来 URP 调整 include 链时这里悄悄断掉。
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #include "ToonLitInput.hlsl"

            // ---- 云影 ----
            // 参数声明和采样函数都在公共头里，草地也用同一份，
            // 保证两边的云影形状、速度、阈值完全一致。
            #include "../Common/CloudShadow.hlsl"

            // 昼夜系统的全局环境色。alpha = 1 表示"有人设置过"，用于回退判断。
            float4 _GlobalAmbientColor;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;   // 同名，片元里就是像素坐标
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
            };

            Varyings ToonVert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                // 立方体每个面的顶点法线相同，插值后逐像素恒定 → 平面上的档位
                // 完全静止。球和胶囊的法线是连续的，档位环会随视角微小移动，
                // 这是量化本身的特性，不是 bug。
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            // GLSL 风格的 mod：x - y*floor(x/y)，结果的正负跟着除数走。
            // 这里的输入都是正数，和 fmod 结果一样；写成这个形状是想让语义明确——
            // 要的是"循环取模"，不是向零截断。
            float GLSLMod(float x, float y)
            {
                return x - y * floor(x / y);
            }

            // 4x4 Bayer 抖动矩阵。返回 [0,1) 的阈值，片元里把它加到光照度上，
            // 让"档位交界"落在固定的棋盘格上而不是做成平滑渐变——这是像素画
            // 里表现半调（halftone）的标准做法。
            // 注意：表必须用 static const，否则 DX 编译器会把它当动态数组分配而报错。
            float BayerDither(float2 screenPos)
            {
                int x = int(fmod(screenPos.x, 4.0));
                int y = int(fmod(screenPos.y, 4.0));

                static const float bayer[16] = {
                     0.0,  8.0,  2.0, 10.0,
                    12.0,  4.0, 14.0,  6.0,
                     3.0, 11.0,  1.0,  9.0,
                    15.0,  7.0, 13.0,  5.0
                };
                return bayer[y * 4 + x] / 16.0;
            }

            // 云影采样在 Common/CloudShadow.hlsl 里，这里只负责在最后乘上去。

            half4 ToonFrag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);

                // ---- 主光 ----
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);

                // 半兰伯特：mainLight.direction 是"从表面指向光源"的单位向量。
                // _Wrap 把背光面也抬一点，避免暗面死黑；_Steepness 放大对比。
                float diffuseAmount = dot(normalWS, mainLight.direction) + _Wrap;
                diffuseAmount *= _Steepness;

                // ---- 云影 ----
                // 不在这里压 diffuseAmount：那是量化输入，会让整块面直接掉一档，
                // 看起来像"换了材质"。云影在片元最后乘到颜色上（见文件末尾）。

                // ---- 可选：抖动 ----
                if (_UseDither > 0.5)
                {
                    float2 pixelPos = input.positionCS.xy;
                    float bayerVal = BayerDither(pixelPos);
                    // 系数 0.25 是试出来的：抖动只负责在两档交界处打散像素，
                    // 强度再大整块面就成噪点了。
                    diffuseAmount = clamp(diffuseAmount + (bayerVal - 0.5) * _DitherStrength * 0.25, 0.0, 1.0);
                }

                // ---- 阶梯化 ----
                // 两条路径算的是同一个结果，留一份对照用：
                //   1) originalStepped = ceil(x * Cuts) / Cuts —— 向上取整
                //   2) diffuseStepped  = saturate(x + mod(1 - x, 1/Cuts)) —— 走到下一档起点，省掉除法
                // 用 ceil 不用 floor：floor 会把 0 档以下全压成纯黑，
                // ceil 保证只要有一点光，至少落在第一档。
                float cutsInv = 1.0 / float(_Cuts);
                float cut = cutsInv;

                float originalIndex = ceil(diffuseAmount * float(_Cuts));
                float originalStepped = saturate(originalIndex * cut);
                float diffuseStepped = saturate(diffuseAmount + GLSLMod(1.0 - diffuseAmount, cutsInv));

                if (_ThresholdGradientSize > 0.0)
                {
                    // 柔化模式：找到离当前值最近的档位线，在 ±halfWidth 内做
                    // smoothstep 过渡。这个参数给 1 时 halfWidth 正好是半个档宽，
                    // 过渡区铺满整个档；给 0 就是纯硬边。
                    float nearestK = floor(diffuseAmount / cut + 0.5);
                    float threshold = nearestK * cut;

                    if (nearestK >= 0.0 && nearestK <= float(_Cuts))
                    {
                        float halfWidth = 0.5 * cut * _ThresholdGradientSize;
                        float low = max(0.0, threshold - halfWidth);
                        float high = min(1.0, threshold + halfWidth);

                        float blend = 0.0;
                        if (high > low)
                            blend = smoothstep(low, high, diffuseAmount);
                        else
                            blend = step(threshold, diffuseAmount);

                        float leftValue = threshold;
                        float rightValue = min(threshold + cut, 1.0);
                        diffuseStepped = saturate(lerp(leftValue, rightValue, blend));
                    }
                    else
                    {
                        diffuseStepped = originalStepped;
                    }
                }

                // ---- 阴影 ----
                // 先量化再乘阴影：明暗边（阶梯）和阴影边（衰减）是两条独立的
                // 硬边，互不干扰。distanceAttenuation 对平行光恒为 1，保留是为
                // 了将来换成点光/聚光时不用改代码。
                float shadow = mainLight.distanceAttenuation * mainLight.shadowAttenuation;
                float lit = diffuseStepped * shadow;

                // ---- 地面补丁 ----
                // 世界空间采样：同一张噪声覆盖整片地面，方块落上去时色块不会
                // 在物体边界处错开。硬阈值（不是 lerp）保证色块是硬边，符合
                // 像素风；后写的色 3 覆盖色 2，所以叠放顺序是 底 → 2 → 3。
                half3 albedo = _BaseColor.rgb;

                if (_UsePatch > 0.5)
                {
                    float n2 = SAMPLE_TEXTURE2D(_Noise2, sampler_Noise2,
                                                input.positionWS.xz * _Noise2Scale).r;
                    float n3 = SAMPLE_TEXTURE2D(_Noise3, sampler_Noise3,
                                                input.positionWS.xz * _Noise3Scale).r;

                    if (n2 > _Noise2Threshold) albedo = _Color2.rgb;
                    if (n3 > _Noise3Threshold) albedo = _Color3.rgb;
                }

                half3 color;

                if (_UsePalette > 0.5)
                {
                    // 调色板模式：albedo 乘一条 暗色→亮色 的渐变。lit 已经量化，
                    // 所以渐变结果仍然是离散色块，不会退化成连续过渡。
                    color = albedo * lerp(_ShadowColor.rgb, _HighlightColor.rgb, lit);
                }
                else
                {
                    // 常规模式：本色 × (阶梯光照 × 光色 × 阴影 + 环境色)。
                    // URP 的 mainLight.color 已经乘过 intensity，可能是 HDR 值，
                    // 超出 1 的部分交给 tonemapping 处理。
                    //
                    // 环境色优先读昼夜系统的全局 _GlobalAmbientColor（alpha 是"已设置"标记，
                    // DayNightController 每帧写 1）；没有昼夜控制器时退回材质参数 _AmbientColor，
                    // 这样一个场景不挂控制器也不会变成全黑。
                    half3 lighting = diffuseStepped * mainLight.color * shadow;
                    half3 ambient = _GlobalAmbientColor.a > 0.5 ? _GlobalAmbientColor.rgb : _AmbientColor.rgb;
                    color = albedo * (lighting + ambient);
                }

                // ---- 云影：乘在最终颜色上 ----
                // 保留阶梯、色块、贴图细节，只是整体压暗，看起来才是"影子"而不是"换了材质"。
                color = ApplyCloudShadow(color, input.positionWS);

                return half4(color, 1.0);
            }
            ENDHLSL
        }

        // =====================================================================
        // 投影
        // =====================================================================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #include "ToonLitInput.hlsl"

            // 由 URP 在渲染阴影时设置。
            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings output;
                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                // ApplyShadowBias：沿法线方向推开一点，避免自阴影条纹（shadow acne）。
                output.positionCS = TransformWorldToHClip(
                    ApplyShadowBias(positionWS, normalWS, _LightDirection));
                return output;
            }

            half4 ShadowFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // =====================================================================
        // 深度：深度图 / 深度预通道
        // =====================================================================
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ToonLitInput.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 DepthFrag(Varyings input) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }

        // =====================================================================
        // 法线：折痕线的数据来源
        // =====================================================================
        // URP 的 _CameraNormalsTexture 存的是「世界空间法线 × 0.5 + 0.5」，
        // 由当前渲染的每个材质的 DepthNormals pass 填充。
        // 这个 pass 一旦漏写，折痕判据在所有 toon 物体上都会读到垃圾值：
        // 表现是折痕线完全不出现，或出现得毫无规律 —— 而且不会有任何报错。
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex NormalsVert
            #pragma fragment NormalsFrag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "ToonLitInput.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
            };

            Varyings NormalsVert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 NormalsFrag(Varyings input) : SV_Target
            {
                float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
                return half4(normalWS * 0.5 + 0.5, 0.0);
            }
            ENDHLSL
        }
    }
}
