#ifndef ISOPIXEL_TOONLIT_INPUT_INCLUDED
#define ISOPIXEL_TOONLIT_INPUT_INCLUDED

// -----------------------------------------------------------------------------
// ToonLit 的材质常量缓冲。
//
// 为什么单独拆一个文件、四个 pass 都只 #include 它：
//   SRP Batcher 要求同一个 shader 的所有 pass 里 UnityPerMaterial 的字段
//   顺序、类型完全一致，否则 Unity 会静默地放弃批处理（画面完全正常，
//   只是 SetPass 调用翻倍，帧率莫名其妙地掉）。如果把这段重复写进每个 pass，
//   改一个参数很容易漏掉某个 pass —— 那种问题不报错，只能靠回头比对。
//   这里只写一份，从源头上避免。
// -----------------------------------------------------------------------------
CBUFFER_START(UnityPerMaterial)
    half4 _BaseColor;             // 物体本色（Palette 模式下会被当乘数用）
    half4 _HighlightColor;        // 调色板：受光面乘数
    half4 _MidtoneColor;          // 调色板：中间调乘数
    half4 _ShadowColor;           // 调色板：暗面乘数
    half4 _AmbientColor;          // 非调色板模式下的环境项（直接加到光照上）

    float _UsePalette;            // 0 = 本色×光照，1 = 三色调色板
    float _Cuts;                  // 明暗档数（1~8），越大台阶越细
    float _Steepness;             // 光照斜率，放大明暗对比
    float _Wrap;                  // 半兰伯特偏移，>0 让背光面也有一点亮
    float _ThresholdGradientSize; // 档位边界柔化宽度（0 = 纯硬边）
    float _UseDither;             // 0 = 关，1 = 用 4×4 Bayer 抖档位边界
    float _DitherStrength;        // 抖动强度（0~1）

    // ---- 地面补丁 ----
    // 用两张可平铺噪声在世界 XZ 上采样，超过阈值就把 albedo 换成补丁色。
    // 只给地面这一类大块面片开，方块/球保持 _UsePatch = 0。
    float _UsePatch;              // 0 = 关，1 = 开补丁
    half4 _Color2;                // 补丁色 2
    half4 _Color3;                // 补丁色 3（覆盖在 2 之上）
    float _Noise2Scale;           // 噪声 2 的世界尺度（越小色块越大）
    float _Noise2Threshold;       // 噪声 2 的覆盖率阈值
    float _Noise3Scale;           // 噪声 3 的世界尺度
    float _Noise3Threshold;       // 噪声 3 的覆盖率阈值
CBUFFER_END

// 纹理和采样器不进 CBUFFER（SRP Batcher 要求纹理单独声明）。
// 两张噪声都要设成可平铺（Wrap = Repeat），否则世界坐标一大就会出现接缝。
TEXTURE2D(_Noise2); SAMPLER(sampler_Noise2);
TEXTURE2D(_Noise3); SAMPLER(sampler_Noise3);

#endif // ISOPIXEL_TOONLIT_INPUT_INCLUDED
