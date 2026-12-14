// =============================================================================
// SharpUpscale.shader —— 锐化升采样（640×360 → 屏幕）
//
// 双线性放大等于取四个 texel 做加权平均，会在每个像素块内部造出一圈几像素宽的
// 渐变带，画面看起来是糊的。这里把每个 texel 还原成一块硬方块，只在块与块的接缝
// 处保留一个屏幕像素宽的过渡。
//
// 不直接用最近邻是因为块边界虽然刀切，但窗口不是内部分辨率的整数倍时，每个 texel
// 覆盖的屏幕像素数不一样（有的两个有的三个），相机一动边界就在两种宽度之间跳，
// 整块闪烁。留一个像素的过渡就是把这个跳抹平成一滑动，观感还是硬块但不会闪。
//
// 算法是：px 是一个 texel 在 UV 空间的大小，fw 是一个屏幕像素跨过多少个 texel
// （fwidth(uv)/px），grid 是以 texel 为单位的坐标，blend 在 texel 内部最后 fw 的
// 区间里从 0 爬到 1，最终采样点取 (floor(grid) + 0.5 + blend) * px。中间那个 +0.5
// 是把采样点从 texel 左边缘挪到中心，不加会跨两个 texel 被平均又糊掉；用 fwidth
// 而不是写死倍率，是为了换窗口尺寸时过渡带始终只有一个屏幕像素宽。
//
// 三个坑。采样器必须是 LinearClamp，过渡带要插值，point 会退化成台阶；fw 必须
// clamp 到 1 以内，窗口比内部分辨率还小时 1-fw 会大于 1，smoothstep 上下界反转，
// 那是未定义行为，会出黑边亮边；全屏 UV 从 0 开始，grid 可能落到负数，HLSL 的 frac
// 对负数给 0.x，最外圈会出现一条异常像素，靠 sampler 的 clamp 兜住，代价是画面最外
// 一像素取的是边缘 texel，看不出来。
// =============================================================================

Shader "Hidden/IsoPixel/SharpUpscale"
{
    SubShader
    {
        // 全屏 blit，不参与任何光照/阴影/剔除逻辑。
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off      // 全屏三角形从正反两面都画
        ZWrite Off    // 不写深度
        ZTest Always  // 不管前面有什么，直接盖上去

        Pass
        {
            Name "SharpUpscale"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            // Core.hlsl 提供 SAMPLE_TEXTURE2D_LOD / half4 等基础类型与宏。
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // Blit.hlsl 提供：
            //   Varyings 结构（Vert 的输出，主要是 texcoord）
            //   Vert()（全屏三角形顶点着色器）
            //   _BlitTexture（Blitter.BlitTexture 自动绑定的源纹理）
            //   _BlitTexture_TexelSize（源纹理的 1/宽高，Unity 自动填充，不用自己传参）
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            // 亚像素偏移（相机吸附产生的取整余量换算成 UV）。
            // 相机不做亚像素补偿时这里恒为 0，等于没加；
            // 留着参数是为了后面做「吸附 + 反向补偿」时不用再改 shader。
            float4 _PixelPanOffset;

            half4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;

                uv += _PixelPanOffset.xy;

                // 一个 texel 对应多少 UV。
                float2 px = _BlitTexture_TexelSize.xy;

                // 一个屏幕像素跨过多少个 texel。
                // 1080p 3 倍放大时 = 1/3；窗口变宽时自动变大；clamp 上界防住上面第 2 坑。
                float2 fw = clamp(fwidth(uv) / px, 1e-5, 1.0);

                // 转成 texel 坐标，并整体左移半个「屏幕像素」，
                // 让下面的过渡带正好骑在 texel 边界上。
                float2 grid = uv / px - 0.5 * fw;

                // 只在 texel 内部最后 fw 的区间里插值，其余区域恒为 0（取 texel 中心 = 硬块）。
                float2 blend = smoothstep(1.0 - fw, float2(1.0, 1.0), frac(grid));

                // floor(grid) = texel 索引；+0.5 = 索引对应的中心；+blend 滑向下一格中心。
                float2 finalUV = (floor(grid) + 0.5 + blend) * px;

                // LOD 0：不用 mip，低分辨率图本来就没有 mip。
                return SAMPLE_TEXTURE2D_LOD(_BlitTexture, sampler_LinearClamp, finalUV, 0);
            }
            ENDHLSL
        }
    }

    // 编辑器里没有 GPU 时的兜底，避免整个材质变粉色。
    Fallback Off
}
