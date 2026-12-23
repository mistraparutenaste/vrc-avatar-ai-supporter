// SNAP Avatar Photo Studio:鏡面・水面リフレクション床(Planar Reflection)。
// 反転カメラで描いた鏡像(_ReflTex)を、ラフネスぼけ・さざ波・濡れ路面ムラ・大理石模様・距離フェード付きで床へ合成する。
// 単色・画像・Skybox・透過・グラデ・スタジオ壁のどの背景とも組み合わせられる。
Shader "Hidden/SNAPPhotoStudio/ReflectionFloor"
{
    Properties
    {
        _FloorColor ("Floor Color", Color) = (0.06, 0.08, 0.12, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-1" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off ZTest LEqual Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _ReflTex;
            float4 _ReflTex_TexelSize;
            float4 _FloorColor;
            float4 _ReflParams;      // x = 映り込み強さ(0..1), y = ぼけ/ラフネス(0..1), z = フェード距離(m), w = 種類(0:鏡面, 1:濡れ路面, 2:水鏡, 3:大理石)
            float4 _RippleParams;    // x = 波紋強さ(0..1), y = 波紋細かさ, z = 動画ループ位相(0..2π), w = 透過モード(0:通常, 1:透過で残す)
            float4 _FloorCenter;     // xyz = 被写体の足元中央, w = 床の基準色不透明度

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                float4 screen : TEXCOORD1;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.5);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), f.x),
                            lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), f.x), f.y);
            }

            float Fbm(float2 p)
            {
                float v = 0, a = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    v += a * ValueNoise(p);
                    p = p * 2.02 + float2(13.7, 29.3);
                    a *= 0.5;
                }
                return v;
            }

            static const float2 kBlur[8] =
            {
                float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                float2(0.707, 0.707), float2(-0.707, 0.707), float2(0.707, -0.707), float2(-0.707, -0.707),
            };

            float4 SampleRefl(float2 uv, float blurPx)
            {
                float4 acc = tex2Dlod(_ReflTex, float4(saturate(uv), 0, 0)) * 2.0;
                if (blurPx <= 0.25) return acc * 0.5;
                float2 stepUv = _ReflTex_TexelSize.xy * blurPx;
                float wsum = 2.0;
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float2 o = kBlur[k] * stepUv;
                    acc += tex2Dlod(_ReflTex, float4(saturate(uv + o), 0, 0));
                    acc += tex2Dlod(_ReflTex, float4(saturate(uv + o * 0.45), 0, 0)) * 0.6;
                    wsum += 1.6;
                }
                return acc / wsum;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 rel = i.world.xz - _FloorCenter.xz;
                float dist = length(rel);
                float fadeDist = max(0.4, _ReflParams.z);
                float radialFade = 1.0 - smoothstep(fadeDist * 0.28, fadeDist, dist);
                if (radialFade <= 0.001) discard;

                int style = (int)round(_ReflParams.w);
                float strength = saturate(_ReflParams.x);
                float rough = saturate(_ReflParams.y);
                float ripStr = saturate(_RippleParams.x);
                float ripScale = max(0.5, _RippleParams.y);
                float phase = _RippleParams.z;
                bool keepAlpha = _RippleParams.w > 0.5;

                // 視点との角度によるフレネル(浅い角度ほど強く映り込む)
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.world);
                float ndv = saturate(abs(viewDir.y));
                float fresnel = lerp(0.55, 1.0, pow(1.0 - ndv, 2.2));

                // 質感ごとの歪み・ベース色・粗さ
                float2 distort = 0;
                float3 baseCol = _FloorColor.rgb;
                float styleRough = rough;
                float styleMask = 1.0;

                if (style == 1)
                {
                    // 濡れた路面:水たまりの艶ムラと細かなアスファルト粒
                    float puddle = smoothstep(0.32, 0.68, Fbm(rel * 1.15 + float2(3.1, 1.7)));
                    float grain = ValueNoise(rel * 22.0) - 0.5;
                    distort += float2(grain, ValueNoise(rel * 22.0 + 7.3) - 0.5) * 0.006 * (1.0 - puddle * 0.6);
                    styleRough = lerp(min(1.0, rough + 0.35), rough * 0.65, puddle);
                    styleMask = lerp(0.42, 1.0, puddle);
                    baseCol *= lerp(0.85, 1.08, puddle);
                }
                else if (style == 2)
                {
                    // 水鏡(さざ波):足元からの同心円水輪 + 静かな波紋(phase は 0〜2π で完全ループ)
                    float ring = sin(dist * 14.0 * ripScale - phase * 2.0) * exp(-dist * 1.4);
                    float w1 = sin(rel.x * 7.5 * ripScale + rel.y * 4.2 * ripScale + phase);
                    float w2 = cos(rel.x * 5.1 * ripScale - rel.y * 8.3 * ripScale - phase);
                    float2 rDir = dist > 1e-4 ? rel / dist : float2(1, 0);
                    distort += (rDir * ring * 0.012 + float2(w1, w2) * 0.008) * max(0.15, ripStr);
                }
                else if (style == 3)
                {
                    // 大理石:やわらかな石目模様
                    float n = Fbm(rel * 1.4);
                    float vein = abs(sin((rel.x * 1.8 + rel.y * 1.1) + n * 4.5));
                    vein = pow(1.0 - vein, 5.0);
                    baseCol = lerp(baseCol, lerp(baseCol, float3(0.95, 0.96, 0.98), 0.35), vein * 0.55);
                    styleRough = max(0.08, rough);
                }

                // 共通の波紋(鏡面・濡れ路面・大理石でも波紋スライダーを上げれば揺れる)
                if (style != 2 && ripStr > 0.001)
                {
                    float w1 = sin(rel.x * 7.5 * ripScale + rel.y * 4.2 * ripScale + phase);
                    float w2 = cos(rel.x * 5.1 * ripScale - rel.y * 8.3 * ripScale - phase);
                    distort += float2(w1, w2) * 0.010 * ripStr;
                }

                float2 screenUv = i.screen.xy / max(i.screen.w, 1e-5);
                float blurPx = styleRough * 14.0;
                float4 refl = SampleRefl(screenUv + distort, blurPx);

                float reflWeight = strength * fresnel * styleMask;
                if (keepAlpha)
                {
                    // 透過 PNG:鏡像がある所だけ半透明で残す(ぼけ端の乗算済み黒ずみを防ぐためアルファ割り戻し)
                    float reflA = saturate(refl.a * reflWeight * radialFade);
                    float3 reflCol = refl.a > 1e-4 ? refl.rgb / refl.a : baseCol;
                    float3 outRgb = lerp(baseCol, reflCol, 0.85);
                    return float4(outRgb, reflA);
                }

                // 通常背景:床の色と鏡像をブレンドし、足元から遠くへ滑らかに溶け込む
                float floorOpacity = saturate(_FloorCenter.w) * radialFade;
                float reflBlend = saturate(reflWeight * (0.35 + 0.65 * refl.a));
                float3 col = lerp(baseCol, refl.rgb, reflBlend);
                float alpha = saturate(max(floorOpacity, refl.a * reflWeight * radialFade));
                return float4(col, alpha);
            }
            ENDCG
        }
    }
}
