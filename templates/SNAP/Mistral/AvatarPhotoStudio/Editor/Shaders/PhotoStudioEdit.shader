// SNAP Avatar Photo Studio:撮影後の写真の仕上げ(切り抜き・色・ステッカー・文字・スタンプの合成)。
// エディタ拡張の中だけで使う(アバターには入らない)。
// 色は PNG の値(sRGB)のまま扱う:テクスチャも描き先もリニア扱いで作り、値を変換せずに通す。
// 色の調整の一部(明るさ・色温度)だけ、シェーダーの中でリニアに直して計算する。
// 0〜1 は「真っすぐな(乗算していない)アルファ」、3 以降の合成は乗算済みアルファで行う。
Shader "Hidden/SNAPPhotoStudio/Edit"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    float4 _UVX, _UVY;       // 0: 出力の uv → 元の uv(x = a*u + b*v + c)
    float4 _A0, _A1, _A2;    // 1: 色の調整(下の Grade を参照)
    float4 _SplitS, _SplitH; // 1: 暗部・明部に寄せる色(a = 強さ)
    float4 _Frame;           // 1: x = 横 / 縦, y = 粒子の種, z = 粒子の細かさ(出力の短い辺の画素数)
    sampler3D _Lut;
    float4 _LutParams;       // 1: x = 強さ, y = 大きさ
    sampler2D _Mask;         // 2: 縁取り(写真の部分も含む)の被覆率
    float4 _StickerColor;    // 2: 縁取りの色
    float4 _ShadowParams;    // 2: xy = 影のずれ(uv), z = ぼけ(高さに対する uv。横は _Frame.x で割る), w = 濃さ
    float4 _BgColor;         // 2: 背景の色(a = 0 なら透過のまま)
    float4 _Color;           // 3・4: 色(a = 不透明度)

    struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

    v2f vert(appdata v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.uv;
        return o;
    }

    float3 ToLinear(float3 c) { return c <= 0.04045 ? c / 12.92 : pow(max((c + 0.055) / 1.055, 0), 2.4); }
    float3 ToGamma(float3 c) { c = max(c, 0); return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1.0 / 2.4) - 0.055; }
    float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
    float Hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }

    float3 SoftLight(float3 a, float3 b)
    {
        return b < 0.5 ? 2 * a * b + a * a * (1 - 2 * b) : 2 * a * (1 - b) + sqrt(max(a, 0)) * (2 * b - 1);
    }

    // _A0 = 露出(EV), コントラスト, 彩度, 色温度
    // _A1 = 色かぶり, 暗部, 明部, フェード
    // _A2 = 周辺減光, 粒子, セピア, 効かせる量(元の色と混ぜる)
    float3 Grade(float3 c, float2 uv)
    {
        float3 src = c;
        float3 lin = ToLinear(c) * exp2(_A0.x);
        float t = _A0.w, tint = _A1.x;
        lin *= float3(1 + 0.18 * t, 1 + 0.12 * tint, 1 - 0.18 * t) * float3(1, 1, 1) / (1 + 0.06 * abs(tint));
        c = ToGamma(lin);
        c = (c - 0.5) * (1 + _A0.y) + 0.5;
        float l = Luma(saturate(c));
        float ws = 1 - smoothstep(0.0, 0.55, l);
        float wh = smoothstep(0.45, 1.0, l);
        c += _A1.y * 0.25 * ws + _A1.z * 0.25 * wh;
        l = Luma(saturate(c));
        c = lerp(l.xxx, c, 1 + _A0.z);
        c = lerp(c, l * float3(1.07, 0.9, 0.68) + float3(0.04, 0.02, 0), _A2.z);
        c = saturate(c);
        c = lerp(c, SoftLight(c, _SplitS.rgb), _SplitS.a * (1 - smoothstep(0.0, 0.6, l)));
        c = lerp(c, SoftLight(c, _SplitH.rgb), _SplitH.a * smoothstep(0.4, 1.0, l));
        c = c * (1 - _A1.w * 0.22) + _A1.w * 0.14;
        // 周辺減光:中心 0 〜 四隅 1
        float2 d = (uv - 0.5) * float2(_Frame.x, 1);
        float r = length(d) / (0.5 * sqrt(_Frame.x * _Frame.x + 1));
        c *= 1 - _A2.x * 0.85 * smoothstep(0.3, 1.0, r);
        // 粒子:出力の画素ごとに決まった値(種で固定。プレビューと保存で粒の細かさを短い辺の割合でそろえる)
        float2 cell = floor(uv * float2(_Frame.x, 1) * _Frame.z);
        float n = Hash(cell + _Frame.y) - 0.5;
        c += n * _A2.y * 0.16;
        // LUT(PNG の値で引く)
        if (_LutParams.x > 0)
        {
            float size = _LutParams.y;
            float3 lc = tex3D(_Lut, saturate(c) * ((size - 1) / size) + 0.5 / size).rgb;
            c = lerp(c, lc, _LutParams.x);
        }
        return lerp(src, saturate(c), _A2.w);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0: 切り抜き・回転・反転(範囲の外は透明)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float3 p = float3(i.uv, 1);
                float2 suv = float2(dot(_UVX.xyz, p), dot(_UVY.xyz, p));
                if (any(suv < 0) || any(suv > 1)) return 0;
                return tex2D(_MainTex, suv);
            }
            ENDCG }

        // 1: 色の調整(真っすぐなアルファのまま)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                return float4(Grade(c.rgb, i.uv), c.a);
            }
            ENDCG }

        // 2: 白フチステッカー(写真 → 縁取り → 影 → 背景 の順に重ね、乗算済みで出す)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 Over(float4 a, float4 b) { return a + b * (1 - a.a); }
            float4 frag(v2f i) : SV_Target
            {
                float4 p = tex2D(_MainTex, i.uv);
                p.rgb *= p.a;
                float m = tex2D(_Mask, i.uv).r;
                float4 o = float4(_StickerColor.rgb * m, m);
                float s = 0;
                if (_ShadowParams.w > 0)
                {
                    float2 suv = i.uv - _ShadowParams.xy;
                    float b = _ShadowParams.z;
                    // 13 点でぼかす(中心 + 内側 4 + 外側 8)
                    s = tex2D(_Mask, suv).r * 0.2;
                    [unroll] for (int k = 0; k < 4; k++)
                    {
                        float a = k * 1.5707963;
                        s += tex2D(_Mask, suv + float2(cos(a) / _Frame.x, sin(a)) * b * 0.5).r * 0.1;
                    }
                    [unroll] for (int j = 0; j < 8; j++)
                    {
                        float a = j * 0.7853982 + 0.3927;
                        s += tex2D(_Mask, suv + float2(cos(a) / _Frame.x, sin(a)) * b).r * 0.05;
                    }
                    s *= _ShadowParams.w;
                }
                float4 c = Over(p, Over(o, float4(0, 0, 0, s)));
                if (_BgColor.a > 0) c = Over(c, float4(_BgColor.rgb, 1));
                return c;
            }
            ENDCG }

        // 3: 画像の四角(スタンプ・フレーム・紹介シートの写真・塗り)。乗算済みで重ねる
        Pass { Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 t = tex2D(_MainTex, i.uv) * _Color;
                return float4(t.rgb * t.a, t.a);
            }
            ENDCG }

        // 4: 文字(フォントのテクスチャのアルファだけ使う)。乗算済みで重ねる
        Pass { Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float a = tex2D(_MainTex, i.uv).a * _Color.a;
                return float4(_Color.rgb * a, a);
            }
            ENDCG }

        // 5: 真っすぐなアルファ → 乗算済み
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                return float4(c.rgb * c.a, c.a);
            }
            ENDCG }

        // 6: 乗算済み → 真っすぐなアルファ(PNG に書く前)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                return c.a > 1e-5 ? float4(saturate(c.rgb / c.a), c.a) : 0;
            }
            ENDCG }

        // 7: 単色で塗りつぶす(紹介シートの背景)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return float4(_Color.rgb * _Color.a, _Color.a); }
            ENDCG }

        // 8: 乗算済みの絵を、不透明度をかけて重ねる(文字のまとまりを重ねるとき)
        Pass { Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target { return tex2D(_MainTex, i.uv) * _Color.a; }
            ENDCG }

        // 9: 文字を「大きいほう」で重ねる(縁取りを何度もずらして描いても濃くならない)
        Pass { BlendOp Max Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float a = tex2D(_MainTex, i.uv).a;
                return float4(_Color.rgb * a, a);
            }
            ENDCG }

        // 10: プレビュー表示用(リニア扱いの RenderTexture の生値を、sRGB の RenderTexture へ GPU 内でそのまま写す)
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                #ifdef UNITY_COLORSPACE_GAMMA
                    return c;
                #else
                    return float4(ToLinear(c.rgb), c.a);
                #endif
            }
            ENDCG }
    }
}
