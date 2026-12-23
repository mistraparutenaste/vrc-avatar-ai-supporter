// SNAP Avatar Photo Studio:影だけを受ける床(エディタ拡張の中だけで使う。アバターには入らない)。
// 床そのものは描かず、影の所だけ「影の色 × 濃さ」を重ねる。透過の背景では影の部分だけが半透明で残る
// (色は乗算済みアルファ。書き出しで割り戻す → ScreenshotCapturer.Unpremultiply)。
//
// 影は 2 枚の地図から作る(→ ShadowFloor.cs):
//   _DirTex     … 光の向きから見たアバターの形と距離。足元はくっきり、離れるほどぼける(遮る物との距離でぼけを広げる)
//   _ContactTex … 床の下から見上げたアバターの形と高さ。床に近い所ほど濃い「接地影」
Shader "Hidden/SNAPPhotoStudio/ShadowFloor"
{
    Properties
    {
        _ShadowColor ("Shadow Color", Color) = (0, 0, 0, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent-1" "RenderType" = "SNAPShadowFloor" "IgnoreProjector" = "True" "PreviewType" = "Plane" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite On ZTest LEqual Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D_float _DirTex;
            sampler2D_float _ContactTex;
            float4 _DirOrigin, _DirRight, _DirUp, _DirFwd;   // 光の向きの地図:カメラの位置・右・上・向き
            float4 _DirMap;      // x = 1 / 地図の幅(m), y = 距離を割る値(m), z = 1 画素の大きさ(m)
            float4 _CtOrigin, _CtRight, _CtUp;   // 接地影の地図:カメラ(床の下から見上げる)の位置・右・上
            float4 _CtMap;       // x = 1 / 地図の幅(m), y = 距離を割る値(m), z = 床の高さ − カメラの高さ(m)
            float4 _Shadow;      // x = 影の濃さ, y = いちばん近い所のぼけ(m), z = 離れるほど広がるぼけ(m / m), w = 接地影の濃さ
            float4 _Contact;     // x = 接地影が出る高さ(m), y = 接地影の広がり(m)
            float4 _ShadowColor;

            struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float4 screen : TEXCOORD1; };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }

            static const float2 kDisk[16] =
            {
                float2(-0.9465, -0.1484), float2(-0.7431, 0.5353), float2(-0.5863, -0.5739), float2(-0.3935, 0.1153),
                float2(-0.2245, 0.8721), float2(-0.1407, -0.9417), float2(-0.0546, -0.3477), float2(0.0817, 0.4210),
                float2(0.2019, -0.6631), float2(0.2770, 0.0381), float2(0.3784, 0.8657), float2(0.4794, -0.2683),
                float2(0.5826, 0.4469), float2(0.7193, -0.6492), float2(0.8476, 0.1215), float2(0.9412, -0.3021),
            };

            // 画素ごとに円盤を回して、少ない数の読み取りでも縞模様にならないようにする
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

            // 光の向きの影(0 = 影なし, 1 = 真っ暗)
            float DirShadow(float3 p, float2x2 rot)
            {
                float3 d = p - _DirOrigin.xyz;
                float2 uv0 = float2(dot(d, _DirRight.xyz), dot(d, _DirUp.xyz)) * _DirMap.x + 0.5;
                float recv = dot(d, _DirFwd.xyz) / _DirMap.y;
                float bias = (0.01 + _DirMap.z * 2) / _DirMap.y;

                // 1. 遮っている物までの距離の平均(どれだけ離れているか)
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

                // 2. 距離に応じた大きさで、影になっている割合を数える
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

            // 接地影(床に近い所ほど濃い)
            float ContactShadow(float3 p, float2x2 rot)
            {
                if (_Shadow.w <= 0 || _Contact.x <= 0) return 0;
                float3 d = p - _CtOrigin.xyz;
                float2 uv0 = float2(dot(d, _CtRight.xyz), dot(d, _CtUp.xyz)) * _CtMap.x + 0.5;
                float acc = 0;
                [unroll] for (int i = 0; i < 16; i++)
                {
                    float2 uv = uv0 + mul(rot, kDisk[i]) * _Contact.y * _CtMap.x;
                    if (!Inside(uv)) continue;
                    float2 s = tex2Dlod(_ContactTex, float4(uv, 0, 0)).rg;
                    if (s.r < 0.5) continue;
                    float h = s.g * _CtMap.y - _CtMap.z;             // 床からの高さ(m)
                    float w = saturate(1 - max(h, 0) / _Contact.x);
                    acc += w * w;
                }
                return acc / 16;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2x2 rot = Rotation(i.screen);
                float dir = _Shadow.x > 0 ? DirShadow(i.world, rot) : 0;
                float contact = ContactShadow(i.world, rot);
                float a = 1 - (1 - dir * _Shadow.x) * (1 - contact * _Shadow.w);
                return float4(_ShadowColor.rgb, saturate(a));
            }
            ENDCG
        }
    }
}
