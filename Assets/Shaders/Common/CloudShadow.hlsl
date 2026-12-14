#ifndef ISOPIXEL_CLOUD_SHADOW_INCLUDED
#define ISOPIXEL_CLOUD_SHADOW_INCLUDED

// ============================================================================
// 云影（ToonLit 与草地共用）
//
// 思路：把地表的世界坐标沿主光方向投到一张"云层平面"上，在那里采噪声，
// 得到这块地表被云挡住多少。不额外开 pass，不额外建 RT。
//
// 为什么是"投到平面上"而不是"在地面正上方采"：
//   云在 20 米高的地方，太阳斜射时云影会落到离物体很远的地面上。
//   按光线方向求交，阴影才会跟着太阳角度一起偏移。
//
// 全局量由 DayNightController 每帧写入。没有昼夜系统时
// _CloudLightDirection = 0，GetCloudNoise 直接返回 1.0（完全没被挡），
// 所以不挂组件也不会变黑。
// ============================================================================

sampler2D _CloudNoise;
float _CloudScale;
float _CloudWorldY;
float _CloudSpeed;
float _CloudContrast;
float _CloudThreshold;
float4 _CloudDirection;
float _CloudShadowMin;
float _CloudDivergeAngle;
float4 _CloudLightDirection;
float _CloudPower;

// 0..1 的云影总强度。由昼夜系统按太阳高度写：
// 太阳贴近地平线时淡出，避免云影在日落瞬间"啪"地消失。
float _CloudStrength;

float2 CloudRotateVec2(float2 v, float angleDeg)
{
    float rad = radians(angleDeg);
    float c = cos(rad);
    float s = sin(rad);
    return float2(v.x * c - v.y * s, v.x * s + v.y * c);
}

/// 返回 0..1：这块地表还能收到多少比例的直射光。1 = 没云。
float GetCloudNoise(float3 worldPos)
{
    // 太阳贴近地平线时投影距离会爆掉（除零），直接当作没有云影。
    if (abs(_CloudLightDirection.y) < 0.05) return 1.0;

    // 投射方向是固定的（由 DayNightController 的 cloudShadowDirection 决定），
    // 和太阳高度无关，所以夜里也一直有云影，日落时也不会抖。
    float3 lightDir = _CloudLightDirection.xyz;
    lightDir = normalize(lightDir);

    // 沿光线走到云层高度，拿到云平面上的采样点。
    float t = (_CloudWorldY - worldPos.y) / lightDir.y;
    float3 hitPos = worldPos + t * lightDir;
    float invScale = 1.0 / _CloudScale;

    // 两片云以 ±_CloudDivergeAngle 错开漂移再相乘：乘积比单张更容易出现云缝，
    // 云影的形状也就不会呆板地整体平移。
    float2 cloudDir1 = CloudRotateVec2(_CloudDirection.xy, _CloudDivergeAngle);
    float2 cloudDir2 = CloudRotateVec2(_CloudDirection.xy, -_CloudDivergeAngle);
    float2 cloudTimeDir1 = _Time.y * _CloudSpeed * normalize(cloudDir1);
    float2 cloudTimeDir2 = _Time.y * _CloudSpeed * normalize(cloudDir2);

    float sample1 = tex2D(_CloudNoise, hitPos.xz * invScale + cloudTimeDir1).r;
    float sample2 = tex2D(_CloudNoise, hitPos.xz * (invScale * 0.8) + (cloudTimeDir2 * 0.89 * 1.047)).r;

    float cloudSample = sample1 * sample2;

    // 噪声的定义：亮 = 云厚，暗 = 晴。
    // 两张相乘让云更容易连成块，也更容易在中间出现"缝"。
    //
    // 上一版把 cloudSample 直接当成"还能收到多少光"，等于把噪声当成了光照值，
    // 结果云最厚的地方最亮、晴天最暗，和直觉完全反了。
    // 现在的映射：cloudSample 高 → 云厚 → 光少。
    float density = saturate((cloudSample - _CloudThreshold) * _CloudContrast);
    density = pow(density, max(_CloudPower, 0.01));
    density *= saturate(_CloudStrength);

    return lerp(1.0, _CloudShadowMin, density);
}

/// 把云影乘到最终颜色上。
///
/// 为什么不乘在 diffuseAmount 上（上一版的做法）：
/// 我们的光照是量化成档的，改量化输入会让整块面直接掉一档，
/// 看起来像"换了一种材质"而不是"被云挡住了"。
/// 乘在最终颜色上，阶梯结构、色块补丁、贴图细节都保留，只是整体变暗，
/// 这才像影子。
float3 ApplyCloudShadow(float3 color, float3 worldPos)
{
    float cloudLight = GetCloudNoise(worldPos);
    return color * lerp(_CloudShadowMin, 1.0, cloudLight);
}

#endif // ISOPIXEL_CLOUD_SHADOW_INCLUDED
