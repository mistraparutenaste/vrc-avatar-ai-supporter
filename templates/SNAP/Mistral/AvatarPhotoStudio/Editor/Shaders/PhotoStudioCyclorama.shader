// SNAP Avatar Photo Studio:光と影を受けるミニスタジオ背景(R 付き曲面ホリゾント壁・床)。
// 既存の ShadowFloor が生成した影マップ(_DirTex / _ContactTex)を共有し、
// アバターのシルエット影が足元から曲面を登って後ろの壁まで自然に落ちる。外部素材ゼロ(質感 4 種はプロシージャル)。
Shader "Hidden/SNAPPhotoStudio/Cyclorama"
{
    Properties
    {
        _WallColor ("Wall Color", Color) = (0.94, 0.94, 0.95, 1)
        _ShadowColor ("Shadow Color", Color) = (0, 0, 0, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }
        Pass
        {
            ZWrite On ZTest LEqual Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            float4 _WallColor;
            float4 _WallParams;      // x = 質感(0:白ホリ, 1:モルタル, 2:漆喰, 3:暗幕), y = 質感の強さ, z = 基準床Y, w = 影マップ有効(0/1)
            float4 _WallLightDir;    // xyz = メイン光が進む向き(正規化)
            float4 _WallLightCol;    // rgb = メイン光の色 × 強さ(リニア)
            float4 _WallAmbient;     // rgb = 環境光(リニア)

            // ShadowFloor と同じ影マップ入力
            sampler2D_float _DirTex;
            sampler2D_float _ContactTex;
            float4 _DirOrigin, _DirRight, _DirUp, _DirFwd;
            float4 _DirMap;
            float4 _CtOrigin, _CtRight, _CtUp;
            float4 _CtMap;
            float4 _Shadow;          // x = 影の濃さ, y = 近いぼけ, z = 遠いぼけ, w = 接地影濃さ
            float4 _Contact;         // x = 接地影高さ, y = 接地影広がり
            float4 _ShadowColor;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 screen : TEXCOORD2;
                float2 uv : TEXCOORD3;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = normalize(UnityObjectToWorldNormal(v.normal));
                o.screen = ComputeScreenPos(o.pos);
                o.uv = v.texcoord.xy;
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float Fbm(float2 p)
            {
                float v = 0, a = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    v += a * ValueNoise(p);
                    p = p * 2.03 + float2(17.1, 31.7);
                    a *= 0.5;
                }
                return v;
            }

            static const float2 kDisk[16] =
            {
                float2(-0.9465, -0.1484), float2(-0.7431, 0.5353), float2(-0.5863, -0.5739), float2(-0.3935, 0.1153),
                float2(-0.2245, 0.8721), float2(-0.1407, -0.9417), float2(-0.0546, -0.3477), float2(0.0817, 0.4210),
                float2(0.2019, -0.6631), float2(0.2770, 0.0381), float2(0.3784, 0.8657), float2(0.4794, -0.2683),
                float2(0.5826, 0.4469), float2(0.7193, -0.6492), float2(0.8476, 0.1215), float2(0.9412, -0.3021),
            };

            float2x2 Rotation(float4 screen)
            {
                float2 p = screen.xy / max(screen.w, 1e-5) * _ScreenParams.xy;
                float n = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
                float a = n * 6.2831853;
                float s, c;
                sincos(a, s, c);
                return float2x2(c, -s, s, c);
            }

            bool Inside(float2 uv) { return all(uv > 0) && all(uv < 1); }

            float DirShadow(float3 p, float2x2 rot)
            {
                if (_Shadow.x <= 0.001) return 0;
                float3 d = p - _DirOrigin.xyz;
                float2 uv0 = float2(dot(d, _DirRight.xyz), dot(d, _DirUp.xyz)) * _DirMap.x + 0.5;
                if (!Inside(uv0)) return 0;
                float recv = dot(d, _DirFwd.xyz) / _DirMap.y;
                float bias = (0.015 + _DirMap.z * 2.5) / _DirMap.y;

                float search = max(_Shadow.y + _Shadow.z * 0.6, _DirMap.z * 4);
                float sum = 0, n = 0;
                [unroll] for (int i = 0; i < 16; i++)
                {
                    float2 uv = uv0 + mul(rot, kDisk[i]) * search * _DirMap.x;
                    if (!Inside(uv)) continue;
                    float2 s = tex2Dlod(_DirTex, float4(uv, 0, 0)).rg;
                    if (s.r > 0.5 && s.g < recv - bias) { sum += s.g; n += 1; }
                }
                if (n < 0.5) return 0;
                float dist = max(0, (recv - sum / n) * _DirMap.y);

                float radius = max(_Shadow.y + _Shadow.z * dist, _DirMap.z * 1.5);
                float hit = 0;
                [unroll] for (int j = 0; j < 16; j++)
                {
                    float2 o = mul(rot, kDisk[j]) * radius * _DirMap.x;
                    float2 uvA = uv0 + o;
                    float2 uvB = uv0 + float2(-o.y, o.x) * 0.55;
                    if (Inside(uvA)) { float2 s = tex2Dlod(_DirTex, float4(uvA, 0, 0)).rg; if (s.r > 0.5 && s.g < recv - bias) hit += 1; }
                    if (Inside(uvB)) { float2 s = tex2Dlod(_DirTex, float4(uvB, 0, 0)).rg; if (s.r > 0.5 && s.g < recv - bias) hit += 1; }
                }
                return hit / 32;
            }

            float ContactShadow(float3 p, float2x2 rot)
            {
                if (_Shadow.w <= 0.001 || _Contact.x <= 0.001) return 0;
                // 接地影は床面付近にだけ効かせる
                float above = abs(p.y - _WallParams.z);
                if (above > 0.25) return 0;
                float floorMask = 1.0 - smoothstep(0.02, 0.25, above);

                float3 d = p - _CtOrigin.xyz;
                float2 uv0 = float2(dot(d, _CtRight.xyz), dot(d, _CtUp.xyz)) * _CtMap.x + 0.5;
                if (!Inside(uv0)) return 0;
                float acc = 0;
                [unroll] for (int i = 0; i < 16; i++)
                {
                    float2 uv = uv0 + mul(rot, kDisk[i]) * _Contact.y * _CtMap.x;
                    if (!Inside(uv)) continue;
                    float2 s = tex2Dlod(_ContactTex, float4(uv, 0, 0)).rg;
                    if (s.r < 0.5) continue;
                    float h = s.g * _CtMap.y - _CtMap.z;
                    float w = saturate(1 - max(h, 0) / _Contact.x);
                    acc += w * w;
                }
                return (acc / 16) * floorMask;
            }

            float4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.normal);
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.world);
                int style = (int)round(_WallParams.x);
                float texStr = saturate(_WallParams.y);

                // UV はホリゾントの展開座標(x:横 m, y:床からの弧長 m)
                float2 p = i.uv;
                float3 albedo = _WallColor.rgb;
                float sheen = 0;

                if (style == 1)
                {
                    // モルタル:多層のコンクリートムラ + 細かい粒感
                    float n1 = Fbm(p * 0.65);
                    float n2 = ValueNoise(p * 6.5);
                    float bands = sin(p.y * 2.2 + n1 * 3.0) * 0.5 + 0.5;
                    float delta = (n1 - 0.5) * 0.26 + (n2 - 0.5) * 0.08 + (bands - 0.5) * 0.06;
                    albedo *= saturate(1.0 + delta * texStr);
                }
                else if (style == 2)
                {
                    // 漆喰:コテ塗りのやわらかなうねり + 暖かな凹凸感
                    float n1 = Fbm(float2(p.x * 0.9, p.y * 1.4));
                    float n2 = Fbm(float2(p.x * 2.6 + n1 * 1.4, p.y * 3.2 - n1 * 0.9));
                    float stroke = (n2 - 0.5) * 0.22 + (n1 - 0.5) * 0.12;
                    albedo *= saturate(1.0 + stroke * texStr);
                }
                else if (style == 3)
                {
                    // 暗幕:ゆるやかなドレープ縦ひだ + ベルベット風の浅い光沢
                    float fold = sin(p.x * 3.4 + Fbm(p * 0.4) * 1.6) * 0.5 + 0.5;
                    float grain = ValueNoise(p * 14.0) - 0.5;
                    albedo *= saturate(1.0 + ((fold - 0.5) * 0.30 + grain * 0.06) * texStr);
                    sheen = pow(1.0 - saturate(dot(n, viewDir)), 3.0) * 0.14 * texStr;
                }
                else
                {
                    // 白ホリ:ごくわずかなスタジオ紙のきめと穏やかな周辺減衰
                    float fine = (ValueNoise(p * 12.0) - 0.5) * 0.03 * texStr;
                    albedo *= saturate(1.0 + fine);
                }

                // 柔らかいラップライティング(R 曲面の陰影が自然に見える)
                float3 L = normalize(-_WallLightDir.xyz);
                float ndl = saturate(dot(n, L) * 0.65 + 0.35);
                float3 lit = albedo * (_WallAmbient.rgb + _WallLightCol.rgb * ndl) + sheen;

                // 影マップによる落ち影(床〜R曲面〜後ろの壁まで連続して落ちる)
                if (_WallParams.w > 0.5)
                {
                    float2x2 rot = Rotation(i.screen);
                    float facing = smoothstep(-0.1, 0.15, dot(n, -_DirFwd.xyz));
                    float dirSh = DirShadow(i.world, rot) * facing;
                    float ctSh = ContactShadow(i.world, rot);
                    float sh = saturate(1.0 - (1.0 - dirSh * _Shadow.x) * (1.0 - ctSh * _Shadow.w));
                    lit = lerp(lit, lit * _ShadowColor.rgb * 0.45 + _ShadowColor.rgb * 0.15, sh);
                }

                // 左右・奥の端で自然なスタジオ周辺減光
                float edge = smoothstep(5.0, 14.0, length(p - float2(0, 2.0)));
                lit *= lerp(1.0, 0.82, edge * 0.6);

                return float4(max(lit, 0), 1.0);
            }
            ENDCG
        }
    }
}
