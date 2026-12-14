// =============================================================================
// OutlineComposite.shader —— 把描边掩码合成回低分辨率颜色
//
// 单独跑一趟是因为 Outline 那趟要读本体色才能给线取色，就不能同时往同一张图里写，
// Render Graph 里读写同一张纹理必须拆成两个 pass，所以这里读两张、写第三张。
// _BlitTexture 是低分辨率颜色，_OutlineTexture 是上一趟写出的掩码（rgb 是线颜色，
// a 是线权重，由 Renderer Feature 用 SetGlobalTextureAfterPass 绑上来）。
//
// 用 lerp 而不是直接覆盖，因为折痕线的 alpha 是权重不是 0/1，lerp 能让它在 0~1 之间
// 平滑过渡，剪影线则是 alpha=1 的硬覆盖，一条公式同时满足两种线。
// =============================================================================

Shader "Hidden/IsoPixel/OutlineComposite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "OutlineComposite"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            // 描边掩码。不用自己声明 sampler：直接用 Blit.hlsl 里已经有的
            // sampler_LinearClamp（掩码和颜色是同一分辨率、同一 UV，不需要独立采样器）。
            TEXTURE2D(_OutlineTexture);

            half4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;

                half4 color   = SAMPLE_TEXTURE2D_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
                half4 outline = SAMPLE_TEXTURE2D_LOD(_OutlineTexture, sampler_LinearClamp, uv, 0);

                // alpha = 0 的像素原样保留；alpha = 1 的像素完全被线色替换。
                float3 result = lerp(color.rgb, outline.rgb, outline.a);

                return half4(result, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
