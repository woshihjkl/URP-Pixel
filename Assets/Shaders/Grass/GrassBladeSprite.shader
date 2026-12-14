// 草地。整片草是一张 Mesh，每株就是一个四边形，草叶的形状靠贴图 alpha 裁出来。
// 每株的位置不走 Instancing，而是烘进 uv1 一起带过来，少一条通道。
Shader "IsoPixel/GrassBladeSprite"
{
    Properties
    {
        _GrassTexture ("Grass Sprite", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (0.35, 0.55, 0.2, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        // 草的颜色不是从根渐变到尖，而是直接取脚下那块地面的补丁色，所以草和地板看着是一家的。
        // 两张噪声都按根的世界 XZ 采样，跟地面 ToonLit 用的是同一对图。
        _Color2 ("Color 2 (Patch)", Color) = (0.3, 0.5, 0.2, 1)
        _Noise2 ("Noise 2", 2D) = "white" {}
        _Noise2Scale ("Noise 2 Scale", Range(0.0, 1.0)) = 0.005
        _Noise2Threshold ("Noise 2 Threshold", Range(0.0, 1.0)) = 0.604

        _Color3 ("Color 3 (Patch)", Color) = (0.25, 0.45, 0.15, 1)
        _Noise3 ("Noise 3", 2D) = "white" {}
        _Noise3Scale ("Noise 3 Scale", Range(0.0, 0.1)) = 0.003
        _Noise3Threshold ("Noise 3 Threshold", Range(0.0, 1.0)) = 0.661

        // 花和小杂草。每株哈希抽一次，抽中了就换成另一张精灵和另一个颜色。
        _AccentTexture1 ("Accent 1 Sprite", 2D) = "white" {}
        _AccentColor1 ("Accent 1 Color", Color) = (0.4, 0.6, 0.1, 1)
        _AccentFrequency1 ("Accent 1 Frequency", Range(0.0, 0.05)) = 0.001
        _AccentHeight1 ("Accent 1 Height Offset", Range(0.0, 1.0)) = 0.5
        _AccentScale1 ("Accent 1 Scale", Range(0.0, 2.0)) = 1.0

        _AccentTexture2 ("Accent 2 Sprite", 2D) = "white" {}
        _AccentColor2 ("Accent 2 Color", Color) = (0.5, 0.7, 0.15, 1)
        _AccentFrequency2 ("Accent 2 Frequency", Range(0.0, 0.05)) = 0.1
        _AccentHeight2 ("Accent 2 Height Offset", Range(0.0, 1.0)) = 0.5
        _AccentScale2 ("Accent 2 Scale", Range(0.0, 2.0)) = 1.0

        _Cuts ("Cuts", Range(1, 8)) = 3
        _Steepness ("Steepness", Range(1, 8)) = 1.0
        _Wrap ("Wrap", Range(-2.0, 2.0)) = 0.0
        _ThresholdGradientSize ("Threshold Gradient Size", Range(0.0, 1.0)) = 0.2

        // 风是两张不同速度的噪声滚过去相乘，给每株算出一个角度，整株在画面里转。
        // 转的是二维的屏幕坐标，所以相机转到哪个角度都能看见摆；之前按世界风向做投影，侧面看就几乎不动了。
        _WindNoise ("Wind Noise", 2D) = "gray" {}
        _WindNoiseScale ("Wind Noise Scale", Range(0.0, 0.2)) = 0.071
        _WindNoiseSpeed ("Wind Noise Speed", Range(0.0, 0.2)) = 0.025
        _WindNoiseThreshold ("Wind Noise Threshold", Range(-1.0, 1.0)) = 0.365
        _WindDirection ("Wind Direction", Vector) = (0.0, 1.0, 0, 0)
        _WindSwayAngle ("Wind Sway Angle (degrees)", Range(0.0, 180.0)) = 60.0
        _NoiseDivergeAngle ("Noise Diverge Angle (degrees)", Range(0.0, 45.0)) = 10.0

        _FakePerspectiveScale ("Fake Perspective Scale", Range(-0.15, 0.6)) = 0.3

        [Toggle] _UseDither ("Use Dither", Float) = 0
        _DitherStrength ("Dither Strength", Range(0.0, 1.0)) = 0.1

        // 草根所在的世界高度，由生成工具写进来，面板上不显示。
        // 没走 Instancing，拿不到实例矩阵的 Y，只能单独存一个值。
        [HideInInspector] _GrassRootY ("Root Y", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "AlphaTest"
            "DisableBatching" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

        // 环境色由昼夜系统写成全局量，方块、地面、草都读这一个，保证同时变暗变亮。
        float4 _GlobalAmbientColor;

        // 云影跟 ToonLit 共用一份实现，不然云飘到边界上，草和地会差出一层。
        #include "../Common/CloudShadow.hlsl"

        TEXTURE2D(_GrassTexture);
        SAMPLER(sampler_GrassTexture);
        TEXTURE2D(_Noise2);
        SAMPLER(sampler_Noise2);
        TEXTURE2D(_Noise3);
        SAMPLER(sampler_Noise3);
        TEXTURE2D(_AccentTexture1);
        SAMPLER(sampler_AccentTexture1);
        TEXTURE2D(_AccentTexture2);
        SAMPLER(sampler_AccentTexture2);
        TEXTURE2D(_WindNoise);
        SAMPLER(sampler_WindNoise);

        CBUFFER_START(UnityPerMaterial)
            float4 _Noise2_ST;
            float4 _Noise3_ST;
            half4 _BaseColor;
            float _Cutoff;
            half4 _Color2;
            float _Noise2Scale;
            float _Noise2Threshold;
            half4 _Color3;
            float _Noise3Scale;
            float _Noise3Threshold;
            half4 _AccentColor1;
            float _AccentFrequency1;
            float _AccentHeight1;
            float _AccentScale1;
            half4 _AccentColor2;
            float _AccentFrequency2;
            float _AccentHeight2;
            float _AccentScale2;
            int _Cuts;
            float _Steepness;
            float _Wrap;
            float _ThresholdGradientSize;
            float _WindNoiseScale;
            float _WindNoiseSpeed;
            float _WindNoiseThreshold;
            float4 _WindDirection;
            float _WindSwayAngle;
            float _NoiseDivergeAngle;
            float _FakePerspectiveScale;
            float _UseDither;
            float _DitherStrength;
            float _GrassRootY;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            // xy 是根在世界里的 XZ，zw 是这一株的宽和高（米），GrassSpriteScatterTool 生成时写进去的。
            float4 bladeData : TEXCOORD1;
        };

        struct Varyings
        {
            float4 positionHCS : SV_POSITION;
            float3 instancePosWS : TEXCOORD0;
            float2 uv : TEXCOORD1;
            float2 seeds : TEXCOORD2;
            float3 positionWS : TEXCOORD3;
            float windNoiseSample : TEXCOORD4;
        };

        // 拿位置当种子，同一株草每次算出来都一样，就不用额外存随机数了。
        float HashPos(float2 pos)
        {
            return frac(sin(dot(pos, float2(12.9898, 78.233))) * 43758.5453);
        }

        float2 RotateVec2(float2 v, float angleDeg)
        {
            float rad = radians(angleDeg);
            float c = cos(rad);
            float s = sin(rad);
            return float2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        // GLSL 的 mod，结果的正负跟着除数走。用它是为了把数值推到档位下边界，HLSL 自带的 fmod 是截断，不对。
        float GLSLMod(float x, float y)
        {
            return x - y * floor(x / y);
        }

        // 4x4 Bayer 矩阵，做像素抖动用，能把色带打散成点子。
        float BayerDither(float2 screenPos)
        {
            int x = int(fmod(screenPos.x, 4.0));
            int y = int(fmod(screenPos.y, 4.0));
            const float bayer[16] =
            {
                 0.0,  8.0,  2.0, 10.0,
                12.0,  4.0, 14.0,  6.0,
                 3.0, 11.0,  1.0,  9.0,
                15.0,  7.0, 13.0,  5.0
            };
            return bayer[y * 4 + x] / 16.0;
        }

        // 这株是普通草（0）还是两种花之一（1、2）。
        int GrassAccentKind(float2 seeds)
        {
            if (seeds.x < _AccentFrequency1) return 1;
            if (seeds.y < _AccentFrequency2) return 2;
            return 0;
        }

        // 假透视。叶尖比叶根窄一点，看着像叶片有弧度；参数给负值就反过来变宽。
        // 横向以 0.5 为中心缩放，缩放量随 uv.y 从根到尖线性变大。
        float2 GrassSkewUV(float2 uv, float windSample, float3 camForward)
        {
            uv.x -= 0.5;
            float fpSample = windSample * _FakePerspectiveScale;
            fpSample *= dot(camForward.xz, normalize(_WindDirection.xy));
            uv.x *= uv.y * fpSample + 1.0;
            uv.x += 0.5;
            uv.x = saturate(uv.x);
            return uv;
        }

        // 顶点就干这几件事：把四边形挪到这一株的位置，按花的大小缩一下，在画面里转风的角度，最后 billboard。
        Varyings GrassVert(Attributes input)
        {
            Varyings output;

            float3 instancePosWS = float3(input.bladeData.x, _GrassRootY, input.bladeData.y);
            float2 size = input.bladeData.zw;

            float seed1 = HashPos(instancePosWS.xz);
            float seed2 = HashPos(instancePosWS.xz + float2(3.14159, 3.14159));
            output.seeds = float2(seed1, seed2);

            // 花的偏移和缩放先在单位空间里做，之后才乘宽高。
            // 顺序反过来的话，非均匀缩放下会被拉成斜的，看着像剪切。
            float3 posOS = input.positionOS.xyz;
            int kind = GrassAccentKind(output.seeds);
            if (kind == 1)
            {
                posOS.y += _AccentHeight1;
                posOS *= _AccentScale1;
            }
            else if (kind == 2)
            {
                posOS.y += _AccentHeight2;
                posOS *= _AccentScale2;
            }

            // 两张噪声朝稍微岔开的方向滚，速度也不同，相乘以后才不是一整片同步摆。
            float2 windDir1 = RotateVec2(_WindDirection.xy, _NoiseDivergeAngle);
            float2 windDir2 = RotateVec2(_WindDirection.xy, -_NoiseDivergeAngle);
            float time = _Time.y;
            float2 windTimeDir1 = time * _WindNoiseSpeed * normalize(windDir1);
            float2 windTimeDir2 = time * _WindNoiseSpeed * normalize(windDir2);

            float2 uv1 = instancePosWS.xz * _WindNoiseScale + windTimeDir1;
            float2 uv2 = instancePosWS.xz * (_WindNoiseScale * 0.8) + (windTimeDir2 * 0.89 + float2(1.047, 1.047));
            float windSample1 = SAMPLE_TEXTURE2D_LOD(_WindNoise, sampler_WindNoise, uv1, 0).r;
            float windSample2 = SAMPLE_TEXTURE2D_LOD(_WindNoise, sampler_WindNoise, uv2, 0).r;

            float windSample = windSample1 * windSample2;
            windSample = saturate(windSample + _WindNoiseThreshold);
            windSample = (windSample - 0.5) * 2.0;

            // 绕垂直轴转，只有 x/y 参与，所以怎么转都是画面里的左右摆。
            float windAngle = windSample * radians(_WindSwayAngle) * 0.5;
            float sinW = sin(windAngle);
            float cosW = cos(windAngle);
            float2 rotated = float2(
                posOS.x * cosW - posOS.y * sinW,
                posOS.x * sinW + posOS.y * cosW);

            // 单位空间乘上宽高就变成米了，再拿相机的右、上方向铺开，就是 billboard。
            float3 offsetWS = float3(rotated.x * size.x, rotated.y * size.y, 0);
            float3 cameraUp = UNITY_MATRIX_V[1].xyz;
            float3 cameraRight = UNITY_MATRIX_V[0].xyz;
            float3 positionWS = instancePosWS + cameraRight * offsetWS.x + cameraUp * offsetWS.y;

            output.positionHCS = TransformWorldToHClip(positionWS);
            output.instancePosWS = instancePosWS;
            output.uv = input.uv;
            output.positionWS = positionWS;
            output.windNoiseSample = windSample;
            return output;
        }

        // 取精灵、裁 alpha，顺手把颜色算出来。两个 pass 都要这一步，抽出来省得改两遍。
        half3 GrassAlbedoAndClip(Varyings input, float3 camForward)
        {
            float2 uv = GrassSkewUV(input.uv, input.windNoiseSample, camForward);
            int kind = GrassAccentKind(input.seeds);

            half4 spriteColor;
            half3 albedo;
            if (kind == 1)
            {
                spriteColor = SAMPLE_TEXTURE2D(_AccentTexture1, sampler_AccentTexture1, uv);
                clip(spriteColor.a - _Cutoff);
                albedo = _AccentColor1.rgb;
            }
            else if (kind == 2)
            {
                spriteColor = SAMPLE_TEXTURE2D(_AccentTexture2, sampler_AccentTexture2, uv);
                clip(spriteColor.a - _Cutoff);
                albedo = _AccentColor2.rgb;
            }
            else
            {
                spriteColor = SAMPLE_TEXTURE2D(_GrassTexture, sampler_GrassTexture, uv);
                clip(spriteColor.a - _Cutoff);

                // 这里是草和地同色的来源：同一个噪声、同一个阈值，只是采样点换成草根。
                float noise2Val = SAMPLE_TEXTURE2D(_Noise2, sampler_Noise2, input.instancePosWS.xz * _Noise2Scale).r;
                float noise3Val = SAMPLE_TEXTURE2D(_Noise3, sampler_Noise3, input.instancePosWS.xz * _Noise3Scale).r;

                albedo = _BaseColor.rgb;
                if (noise2Val > _Noise2Threshold) albedo = _Color2.rgb;
                if (noise3Val > _Noise3Threshold) albedo = _Color3.rgb;
            }

            return albedo;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _SHADOWS_SOFT

            Varyings vert(Attributes input)
            {
                return GrassVert(input);
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 camForward = -UNITY_MATRIX_V[2].xyz;
                half3 albedo = GrassAlbedoAndClip(input, camForward);

                // 法线固定朝上，没有逐叶法线；
                // 好处是草和地面之间不会冒出折痕线，明暗也能对得上。
                float3 normalWS = float3(0, 1, 0);

                // 取阴影用根部位置往上抬一点点，叶尖就不会在阴影边缘一闪一闪。
                float3 billboardWS = input.instancePosWS + float3(0, 0.15, 0);
                billboardWS.xz += (input.seeds - 0.03) * 0.03;
                Light mainLight = GetMainLight(TransformWorldToShadowCoord(billboardWS));

                float diffuseAmount = dot(normalWS, mainLight.direction) + _Wrap;
                diffuseAmount *= _Steepness;

                if (_UseDither > 0.5)
                {
                    float2 screenPos = input.positionHCS.xy;
                    float bayerVal = BayerDither(screenPos);
                    diffuseAmount = saturate(diffuseAmount + (bayerVal - 0.5) * _DitherStrength * 0.25);
                }

                // 量化成几档。默认是硬切，打开 Threshold Gradient 才在档位边界做软过渡。
                float cutsInv = 1.0 / float(_Cuts);
                float cut = cutsInv;
                float originalIndex = ceil(diffuseAmount * float(_Cuts));
                float originalStepped = saturate(originalIndex * cut);
                float diffuseStepped = saturate(diffuseAmount + GLSLMod(1.0 - diffuseAmount, cutsInv));

                if (_ThresholdGradientSize > 0.0)
                {
                    float nearestK = floor(diffuseAmount / cut + 0.5);
                    float threshold = nearestK * cut;

                    if (nearestK >= 0.0 && nearestK <= float(_Cuts))
                    {
                        float halfWidth = 0.5 * cut * _ThresholdGradientSize;
                        float low = max(0.0, threshold - halfWidth);
                        float high = min(1.0, threshold + halfWidth);

                        float blend = high > low ? smoothstep(low, high, diffuseAmount) : step(threshold, diffuseAmount);
                        float leftValue = threshold;
                        float rightValue = min(threshold + cut, 1.0);
                        diffuseStepped = saturate(lerp(leftValue, rightValue, blend));
                    }
                    else
                    {
                        diffuseStepped = originalStepped;
                    }
                }

                float3 finalLighting = diffuseStepped * mainLight.color * mainLight.shadowAttenuation;
                // 环境色优先读昼夜系统的全局量（alpha=1 说明已经设过）。
                // 没挂那套系统就退回地面的默认环境色，不然草会比地面暗一截。
                float3 ambient = _GlobalAmbientColor.a > 0.5
                    ? _GlobalAmbientColor.rgb
                    : float3(0.32, 0.36, 0.45);
                half3 finalColor = albedo * (finalLighting + ambient);

                // 云影跟地面是同一个函数、同一套参数，云过来的时候草和地一起暗下去。
                finalColor = ApplyCloudShadow(finalColor, input.positionWS);

                return half4(finalColor, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct ShadowVaryings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 seeds : TEXCOORD1;
                float windNoiseSample : TEXCOORD2;
                float3 instancePosWS : TEXCOORD3;
            };

            // 投影这一趟直接复用 GrassVert，形变才跟本体一致，风一吹影子也跟着动，不会留在原地。
            ShadowVaryings vert(Attributes input)
            {
                Varyings v = GrassVert(input);
                ShadowVaryings o;
                o.uv = v.uv;
                o.seeds = v.seeds;
                o.windNoiseSample = v.windNoiseSample;
                o.instancePosWS = v.instancePosWS;

                float3 positionWS = v.positionWS;
                float3 normalWS = float3(0, 1, 0);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                o.positionHCS = positionCS;
                return o;
            }

            half4 frag(ShadowVaryings input) : SV_Target
            {
                float3 camForward = -UNITY_MATRIX_V[2].xyz;
                float2 uv = GrassSkewUV(input.uv, input.windNoiseSample, camForward);
                int kind = GrassAccentKind(input.seeds);
                half4 c;
                if (kind == 1) c = SAMPLE_TEXTURE2D(_AccentTexture1, sampler_AccentTexture1, uv);
                else if (kind == 2) c = SAMPLE_TEXTURE2D(_AccentTexture2, sampler_AccentTexture2, uv);
                else c = SAMPLE_TEXTURE2D(_GrassTexture, sampler_GrassTexture, uv);
                clip(c.a - _Cutoff);
                return 0;
            }
            ENDHLSL
        }

    }
}
