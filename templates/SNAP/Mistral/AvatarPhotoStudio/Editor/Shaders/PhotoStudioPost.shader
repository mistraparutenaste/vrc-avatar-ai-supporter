// SNAP Avatar Photo Studio:撮影・プレビュー用の効果(環境遮蔽・被写界深度・ブルーム・色の調整・トーンカーブ・周辺減光・光の演出)。
// エディタ拡張の中だけで使う(アバターには入らない)。透過背景のアルファを保つため、色は乗算済みアルファとして扱う。
Shader "Hidden/SNAPPhotoStudio/Post"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D_float _DepthRaw;   // 深度だけの描画の深度バッファ
    float4 _ZParams;             // 深度バッファの値 → 視点からの距離(_ZBufferParams と同じ形)
    float4 _ZOrtho;              // x = 1 で平行投影, y = near, z = far, w = 1 で逆 Z
    sampler2D_float _DepthTex;   // 視点からの距離(m)
    float4 _DepthTex_TexelSize;
    sampler2D _AoTex;            // 環境遮蔽(暗くする量。0 = そのまま)
    sampler2D _BloomTex;
    sampler2D _BaseTex;          // ブルームの拡大:同じ大きさの段(足し合わせる側)
    float4 _Focus;       // x = ピントの距離, y = ピントの合う幅(前後), z = ぼけが最大になるまでの距離, w = 最大のぼけの半径(px)
    float4 _Bloom;       // x = 強さ, y = しきい値
    float4 _Grade;       // x = 露出(EV), y = コントラスト, z = 彩度, w = 色温度
    float4 _Grade2;      // x = 色かぶり(緑-マゼンタ), y = 周辺減光, z = 横 / 縦
    float4 _Tone;        // x = 暗部, y = 明部, z = 黒の締まり
    float4 _Ao;          // x = 範囲(m), y = 強さ, z = 0.5 / tan(縦の画角 / 2), w = 横 / 縦
    float _AoFar;        // これより遠い所は背景とみなす(環境遮蔽をかけない)
    float _BloomSampleScale;
    // 光の演出
    sampler2D _RaysTex;  // 光の筋(放射状にぼかしたもの)
    float4 _LightUv;     // xy = 光源の画面上の位置, z = これより遠い所が「被写体より奥」(m), w = 横 / 縦
    float4 _Rays;        // rgb = 光の筋の色 × 強さ(リニア)
    float _RaysStep;     // 放射状のぼかしの長さ(光源までの距離に対する割合)
    float _Flare;        // レンズフレアの強さ
    float4 _Leak;        // x = 光の漏れの強さ, y = 差し込む所(0 左上, 1 上, 2 右上, 3 右, 4 左)
    float4 _LeakColor;   // 光の漏れの色(ガンマ)
    float4 _Grain;       // x = 粒子感, y = 粒の大きさ(px), z = 動画のコマ(0 = 写真。コマごとにノイズを変える)
    float _FxKeepAlpha;  // 1 = 透過の背景で光を半透明で残す
    // SP7:3D 空間ゴボ投影・足元ミスト/深度フォグ・ブラックミスト・前景ボケフレーム
    float4 _CamPos;      // xyz = カメラ位置
    float4 _CamRight;    // xyz = カメラ右
    float4 _CamUp;       // xyz = カメラ上
    float4 _CamFwd;      // xyz = カメラ前方
    float4 _CamProj;     // x = tan(fov/2), y = aspect, z = orthoSize(0 なら透視), w = 有効深度上限(背景除外)
    sampler2D _GoboTex;
    float4 _GoboOrigin;  // xyz = 投影中心(被写体中心)
    float4 _GoboRight;   // xyz = 投影右軸(回転済み)
    float4 _GoboUp;      // xyz = 投影上軸(回転済み)
    float4 _GoboParams;  // x = 強さ(0 でオフ), y = 1/スケール, z = ぼけ(0..1), w = カラーゴボ(1 = ステンドグラス)
    float4 _GoboOffset;  // xy = UV ずらし
    float4 _GoboColor;   // rgb = 光の色(ガンマ)
    float4 _FogParams;   // x = 強さ(0 でオフ), y = タイプ(0:足元, 1:奥行き, 2:両方), z = 足元ミスト高さ(m), w = 奥行き開始距離(m)
    float4 _FogParams2;  // x = 床Y(m), y = 奥行き範囲(m), z = 動画ループ位相(0..2π), w = 透過で残す(0/1)
    float4 _FogColor;    // rgb = 霧の色(ガンマ)
    float _FogFar;       // これより遠い所を遠景(空・背景)とみなす距離(m)
    sampler2D _MistTex;  // ブラックミスト用ぼかし
    float _BlackMist;    // ブラックミスト強さ(0..1)
    sampler2D _FgTex;    // 前景ボケフレーム
    float4 _FgParams;    // x = 濃さ(0 でオフ), y = 範囲(スケール), z = ぼけ(0..1), w = 透過で残す(0/1)
    float4 _FgOffset;    // xy = 画面上の位置ずらし
    float4 _FgColor;     // rgb = 前景の色味(ガンマ)

    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

    v2f vert(appdata_img v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord;
        return o;
    }

    float3 ToGamma(float3 c)
    {
    #if defined(UNITY_COLORSPACE_GAMMA)
        return c;
    #else
        return LinearToGammaSpace(max(c, 0));
    #endif
    }

    float3 ToLinear(float3 c)
    {
    #if defined(UNITY_COLORSPACE_GAMMA)
        return c;
    #else
        return GammaToLinearSpace(max(c, 0));
    #endif
    }

    // ---- 0:深度バッファを「視点からの距離(m)」にして写す ----
    float4 fragDepth(v2f i) : SV_Target
    {
        float d = SAMPLE_DEPTH_TEXTURE(_DepthRaw, i.uv);
        if (_ZOrtho.x > 0.5)
        {
            float t = _ZOrtho.w > 0.5 ? (1.0 - d) : d;
            return lerp(_ZOrtho.y, _ZOrtho.z, t);
        }
        return 1.0 / (_ZParams.z * d + _ZParams.w);
    }

    // ---- 1:被写界深度(ぼけの円の中から集める) ----
    float Coc(float d)
    {
        return saturate((abs(d - _Focus.x) - _Focus.y) / max(_Focus.z, 1e-4));
    }

    float4 fragDof(v2f i) : SV_Target
    {
        const int N = 64;
        float maxR = _Focus.w;
        float d0 = tex2Dlod(_DepthTex, float4(i.uv, 0, 0)).r;
        float c0 = Coc(d0) * maxR;
        float4 acc = tex2Dlod(_MainTex, float4(i.uv, 0, 0));
        float wsum = 1;
        [loop]
        for (int k = 1; k <= N; k++)
        {
            float r = sqrt((float)k / N) * maxR;
            float a = k * 2.39996323;
            float2 off = float2(cos(a), sin(a)) * r * _MainTex_TexelSize.xy;
            float d = tex2Dlod(_DepthTex, float4(i.uv + off, 0, 0)).r;
            float c = Coc(d) * maxR;
            // 奥のぼけは、手前のくっきりした所へにじませない(手前のぼけは前へ広がってよい)
            if (d > d0) c = min(c, c0);
            float w = saturate(c - r + 1);
            acc += tex2Dlod(_MainTex, float4(i.uv + off, 0, 0)) * w;
            wsum += w;
        }
        return acc / wsum;
    }

    // ---- 2:ブルームの明るい所を抜き出す ----
    float4 fragPrefilter(v2f i) : SV_Target
    {
        float4 c = tex2D(_MainTex, i.uv);
        float br = max(c.r, max(c.g, c.b));
        float k = max(0, br - _Bloom.y) / max(br, 1e-4);
        return float4(c.rgb * k, 0);
    }

    // ---- 3:縮小(4 点の平均) ----
    float4 fragDown(v2f i) : SV_Target
    {
        float4 o = _MainTex_TexelSize.xyxy * float4(-1, -1, 1, 1);
        return (tex2D(_MainTex, i.uv + o.xy) + tex2D(_MainTex, i.uv + o.zy) + tex2D(_MainTex, i.uv + o.xw) + tex2D(_MainTex, i.uv + o.zw)) * 0.25;
    }

    // ---- 4:拡大して足す(9 点のテント) ----
    float4 fragUp(v2f i) : SV_Target
    {
        float4 d = _MainTex_TexelSize.xyxy * float4(1, 1, -1, 0) * _BloomSampleScale;
        float4 s = tex2D(_MainTex, i.uv - d.xy);
        s += tex2D(_MainTex, i.uv - d.wy) * 2;
        s += tex2D(_MainTex, i.uv - d.zy);
        s += tex2D(_MainTex, i.uv + d.zw) * 2;
        s += tex2D(_MainTex, i.uv) * 4;
        s += tex2D(_MainTex, i.uv + d.xw) * 2;
        s += tex2D(_MainTex, i.uv + d.zy);
        s += tex2D(_MainTex, i.uv + d.wy) * 2;
        s += tex2D(_MainTex, i.uv + d.xy);
        return s * (1.0 / 16) + tex2D(_BaseTex, i.uv);
    }

    // ---- 光の演出の部品 ----
    float Hash21(float2 p)
    {
        return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
    }

    // 光源が被写体に隠れていない割合(光源のまわり 5 点の深度を見る。画面の外は少しずつ弱める)
    float FlareVisibility()
    {
        float2 L = _LightUv.xy;
        float2 o = float2(0.012 / _LightUv.w, 0.012);
        float v = 0;
        v += tex2Dlod(_DepthTex, float4(saturate(L), 0, 0)).r > _LightUv.z ? 1 : 0;
        v += tex2Dlod(_DepthTex, float4(saturate(L + float2(o.x, 0)), 0, 0)).r > _LightUv.z ? 1 : 0;
        v += tex2Dlod(_DepthTex, float4(saturate(L - float2(o.x, 0)), 0, 0)).r > _LightUv.z ? 1 : 0;
        v += tex2Dlod(_DepthTex, float4(saturate(L + float2(0, o.y)), 0, 0)).r > _LightUv.z ? 1 : 0;
        v += tex2Dlod(_DepthTex, float4(saturate(L - float2(0, o.y)), 0, 0)).r > _LightUv.z ? 1 : 0;
        float2 outside = max(0, abs(L - 0.5) - 0.5);
        return v / 5 * saturate(1 - length(outside) * 2.5);
    }

    // レンズフレア(ガンマの色)。光の芯・横の筋・十字のきらめき・輪・ゴースト 6 つ
    float3 Flare(float2 uv)
    {
        float2 asp = float2(_LightUv.w, 1);
        float2 L = _LightUv.xy;
        float2 d = (uv - L) * asp;
        float r = length(d);
        float3 f = 0;
        f += float3(1, 0.95, 0.85) * (exp(-r * r / 0.0012) * 0.9 + exp(-r * r / 0.025) * 0.28);
        f += float3(0.75, 0.85, 1) * exp(-abs(d.y) * 160) * exp(-abs(d.x) * 2.5) * 0.35;
        float ang = atan2(d.y, d.x);
        f += float3(1, 0.95, 0.9) * pow(abs(cos(ang * 3 + 0.3)), 60) * exp(-r * 9) * 0.35;
        float ringT = (r - 0.24) / 0.012;
        f += float3(0.9, 0.7, 1) * exp(-ringT * ringT) * 0.05;
        // ゴースト:光源と画面の中心を結ぶ線の上
        static const float  gPos[6] = { 0.45, 0.75, 1.15, 1.45, 1.75, 2.2 };
        static const float  gRad[6] = { 0.025, 0.055, 0.02, 0.075, 0.035, 0.11 };
        static const float3 gCol[6] = { float3(1, 0.6, 0.3), float3(0.4, 0.8, 1), float3(1, 0.9, 0.5), float3(0.5, 1, 0.6), float3(0.8, 0.5, 1), float3(0.4, 0.6, 1) };
        [unroll]
        for (int k = 0; k < 6; k++)
        {
            float2 c = L + (float2(0.5, 0.5) - L) * gPos[k];
            float gr = length((uv - c) * asp);
            float disc = smoothstep(gRad[k], gRad[k] * 0.6, gr);
            float edgeT = (gr - gRad[k] * 0.92) / (gRad[k] * 0.08 + 1e-4);
            float edge = exp(-edgeT * edgeT);
            f += gCol[k] * (disc * 0.07 + edge * 0.05);
        }
        return f;
    }

    // 光の漏れ(ガンマの色):画面の端から差し込む、大きなやわらかい光
    float3 Leak(float2 uv)
    {
        float2 asp = float2(_LightUv.w, 1);
        int side = (int)round(_Leak.y);
        float2 a  = side == 0 ? float2(-0.05, 1.05) : side == 1 ? float2(0.5, 1.15) : side == 2 ? float2(1.05, 1.05) : side == 3 ? float2(1.15, 0.6) : float2(-0.15, 0.6);
        float2 a2 = side == 0 ? float2(0.25, 1.1)   : side == 1 ? float2(0.15, 1.1) : side == 2 ? float2(0.75, 1.1)  : side == 3 ? float2(1.1, 0.25) : float2(-0.1, 0.3);
        float d1 = length((uv - a) * asp);
        float d2 = length((uv - a2) * asp);
        float s = exp(-d1 * d1 / 0.16) + 0.55 * exp(-d2 * d2 / 0.05);
        float3 warm = _LeakColor.rgb;
        float3 hot = lerp(warm, float3(1, 0.95, 0.85), 0.5);
        return lerp(warm, hot, saturate(exp(-d1 * d1 / 0.03))) * saturate(s) * _Leak.x * 0.85;
    }

    // ---- 5:仕上げ(ブルーム・光の筋を足す・露出・色温度・コントラスト・彩度・フレア・光の漏れ・周辺減光・粒子感) ----
    float4 fragFinal(v2f i) : SV_Target
    {
        float4 c = tex2D(_MainTex, i.uv);
        float a = c.a;
        // 透過の輪郭は乗算済みなので、色を割り戻してから調整し、最後にかけ直す
        float3 rgb = a > 1e-4 ? c.rgb / a : c.rgb;
        rgb *= 1 - tex2D(_AoTex, i.uv).r;
        rgb += tex2D(_BloomTex, i.uv).rgb * _Bloom.x;
        float3 fxLin = 0;   // 透過で残す光(リニア)
        if (dot(_Rays.rgb, 1) > 0)
        {
            // 被写体の上は弱く(光は奥から差し込み、手前の被写体は少しかぶるだけ)
            float bgm = saturate((tex2D(_DepthTex, i.uv).r - _LightUv.z) / 0.3);
            float3 ray = tex2D(_RaysTex, i.uv).r * _Rays.rgb * lerp(0.35, 1, bgm);
            rgb += ray;
            fxLin += ray;
        }
        if (_BlackMist > 0.001)
        {
            // ブラックミスト:ハイライト全体を映画的に柔らかく滲ませる
            rgb += tex2D(_MistTex, i.uv).rgb * (_BlackMist * 0.55);
        }
        rgb *= exp2(_Grade.x);
        rgb *= float3(1 + 0.2 * _Grade.w, 1 - 0.1 * _Grade2.x, 1 - 0.2 * _Grade.w);
        float3 g = ToGamma(rgb);
        if (_BlackMist > 0.001 && a > 1e-4)
        {
            float bmLum = dot(saturate(g), float3(0.2126, 0.7152, 0.0722));
            g = lerp(g, g * 0.94 + 0.055, _BlackMist * 0.45 * (1.0 - bmLum));
        }
        g = (g - 0.5) * (1 + _Grade.y) + 0.5;
        // トーンカーブ:暗部(- で沈める)・明部(+ で明るく)・黒の締まり。どれも 0 と 1 は動かさない
        g = saturate(g);
        float3 ig = 1 - g;
        g = g * (1 + _Tone.x * 0.6 * ig * ig);
        g = 1 - (1 - g) * (1 - _Tone.y * 0.6 * g * g);
        g = saturate((g - _Tone.z) / max(1 - _Tone.z, 1e-3));
        float l = dot(g, float3(0.2126, 0.7152, 0.0722));
        g = lerp(l.xxx, g, 1 + _Grade.z);
        if (_Flare > 0)
        {
            float3 fl = Flare(i.uv) * _Flare * FlareVisibility();
            g += fl;
            fxLin += ToLinear(saturate(fl));
        }
        if (_Leak.x > 0)
        {
            float3 lk = saturate(Leak(i.uv));
            g = 1 - (1 - saturate(g)) * (1 - lk);
            fxLin += ToLinear(lk);
        }
        rgb = ToLinear(saturate(g));
        float2 v = (i.uv - 0.5) * float2(_Grade2.z, 1);
        rgb *= 1 - _Grade2.y * smoothstep(0.2, 0.85, length(v) * 1.1);
        if (_Grain.x > 0)
        {
            // 時間で変わらない、画素の位置で決まるノイズ。中間の明るさに強く
            float2 cell = floor(i.uv * _MainTex_TexelSize.zw / _Grain.y) + _Grain.z * float2(37.13, 91.71);
            float n = Hash21(cell) + Hash21(cell + 17.31) - 1;
            float3 gg = ToGamma(rgb);
            float mid = 1 - abs(dot(gg, float3(0.333, 0.333, 0.334)) * 2 - 1);
            rgb = ToLinear(saturate(gg + n * _Grain.x * (0.05 + 0.1 * mid)));
        }
        if (_FgParams.x > 0.001)
        {
            // 前景ボケフレーム:四隅〜画面端からレンズ手前のボケを重ねる(透明部との平均化による黒フチを防ぐためアルファ重み付き)
            float2 fgUv = (i.uv - 0.5 - _FgOffset.xy) / max(_FgParams.y, 0.2) + 0.5;
            float fgBlur = _FgParams.z * 0.032;
            float4 fg0 = tex2Dlod(_FgTex, float4(saturate(fgUv), 0, 0));
            float3 fgRgb = fg0.rgb * fg0.a * 2.0;
            float fgA = fg0.a * 2.0;
            float fgW = 2.0;
            if (fgBlur > 0.0005)
            {
                static const float2 kFg[8] =
                {
                    float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                    float2(0.707, 0.707), float2(-0.707, 0.707), float2(0.707, -0.707), float2(-0.707, -0.707),
                };
                float2 asp = float2(1.0 / max(_Grade2.z, 0.2), 1.0);
                [unroll] for (int fk = 0; fk < 8; fk++)
                {
                    float4 s1 = tex2Dlod(_FgTex, float4(saturate(fgUv + kFg[fk] * fgBlur * asp), 0, 0));
                    float4 s2 = tex2Dlod(_FgTex, float4(saturate(fgUv + kFg[fk] * fgBlur * 0.45 * asp), 0, 0));
                    fgRgb += s1.rgb * s1.a + s2.rgb * s2.a * 0.6;
                    fgA += s1.a + s2.a * 0.6;
                    fgW += 1.6;
                }
            }
            float3 fgCol = fgA > 1e-4 ? fgRgb / fgA : 0;
            // 画面外の UV にはみ出した部分は端の色が伸びないよう滑らかにフェード
            float inBounds = smoothstep(-0.025, 0.0, fgUv.x) * smoothstep(-0.025, 0.0, 1.0 - fgUv.x)
                           * smoothstep(-0.025, 0.0, fgUv.y) * smoothstep(-0.025, 0.0, 1.0 - fgUv.y);
            float fga = saturate((fgA / fgW) * _FgParams.x * inBounds);
            // _FgTex は sRGB テクスチャのため Linear 空間ではサンプリング時点で Linear 済み(_FgColor のみ変換)
            float3 fgLin = saturate(fgCol) * ToLinear(saturate(_FgColor.rgb));
            if (_FgParams.w > 0.5)
            {
                // 透過背景で前景を残す(ストレートアルファの Porter-Duff Over)
                float outA = saturate(fga + a * (1.0 - fga));
                rgb = outA > 1e-4 ? (fgLin * fga + rgb * a * (1.0 - fga)) / outA : 0;
                a = outA;
            }
            else if (a > 1e-4)
            {
                rgb = lerp(rgb, fgLin, fga);
            }
        }
        if (_FxKeepAlpha > 0.5)
        {
            // 透過:被写体の色はそのまま、背景の所には光をその明るさの不透明度で残す
            float fa = saturate(max(fxLin.r, max(fxLin.g, fxLin.b)));
            float outA = saturate(a + fa * (1 - a));
            return float4(rgb * a + saturate(fxLin) * (1 - a), outA);
        }
        return float4(rgb * (a > 1e-4 ? a : 1), a);
    }

    // ---- 8:光の筋のマスク(被写体より奥 × 光源のまわりの明るさ) ----
    float4 fragRaysMask(v2f i) : SV_Target
    {
        float d = tex2D(_DepthTex, i.uv).r;
        float bg = saturate((d - _LightUv.z) / 0.3);
        float2 dd = (i.uv - _LightUv.xy) * float2(_LightUv.w, 1);
        float r2 = dot(dd, dd);
        float4 src = tex2D(_MainTex, i.uv);
        float lum = dot(src.rgb, float3(0.2126, 0.7152, 0.0722));
        float m = bg * (exp(-r2 * 7) + 0.6 * exp(-r2 * 60) + 0.1 * lum * lum * exp(-r2 * 3));
        return float4(m, m, m, 1);
    }

    // ---- 9:光の筋の放射状のぼかし(光源へ向かって集める) ----
    float4 fragRaysBlur(v2f i) : SV_Target
    {
        const int N = 40;
        float2 dir = (_LightUv.xy - i.uv) * _RaysStep / N;
        float acc = 0, wsum = 0, w = 1;
        float2 uv = i.uv;
        [loop]
        for (int k = 0; k < N; k++)
        {
            acc += tex2Dlod(_MainTex, float4(uv, 0, 0)).r * w;
            wsum += w;
            w *= 0.965;
            uv += dir;
        }
        float o = acc / wsum;
        return float4(o, o, o, 1);
    }

    // ---- 6:環境遮蔽(深度だけから) ----
    // 中心をはさんで反対側にある 2 点の深度を比べる。平らな面・斜めの面では 2 点の差が打ち消し合うので暗くならず、
    // くぼみ・物の重なり(腕と胴の間、首の下など)だけ、2 点とも手前に出ていて暗くなる。
    // 片方が大きく手前(輪郭の前にある別の物)・奥(背景)の点は数えない
    float4 fragAo(v2f i) : SV_Target
    {
        float d0 = tex2Dlod(_DepthTex, float4(i.uv, 0, 0)).r;
        if (d0 > _AoFar) return 0;
        float R = _Ao.x;
        float rUv = min(R * _Ao.z / max(d0, 1e-3), 0.15);       // 範囲を、画面の高さに対する割合に
        if (rUv * _DepthTex_TexelSize.w < 1.5) return 0;          // 1 画素より小さい範囲は意味がない
        float rnd = frac(sin(dot(floor(i.uv * _DepthTex_TexelSize.zw), float2(12.9898, 78.233))) * 43758.5453) * 6.2831853;
        const int N = 8;
        float occ = 0;
        [unroll]
        for (int k = 0; k < N; k++)
        {
            float t = (k + 0.5) / N;
            float a = k * 2.39996323 + rnd;
            float2 off = float2(cos(a) / _Ao.w, sin(a)) * (rUv * sqrt(t));
            float dA = d0 - tex2Dlod(_DepthTex, float4(i.uv + off, 0, 0)).r;   // + なら手前に出ている
            float dB = d0 - tex2Dlod(_DepthTex, float4(i.uv - off, 0, 0)).r;
            float sum = dA + dB;
            float valid = saturate(2 - max(abs(dA), abs(dB)) / R);           // 範囲の 2 倍より離れた物は数えない
            occ += saturate(sum / R) * valid;
        }
        return saturate(occ / N * 2.5 * _Ao.y);
    }

    // ---- 7:環境遮蔽のぼかし(深度の近い所だけを混ぜて、輪郭をにじませない) ----
    float4 fragAoBlur(v2f i) : SV_Target
    {
        float d0 = tex2Dlod(_DepthTex, float4(i.uv, 0, 0)).r;
        float acc = 0, wsum = 0;
        [unroll]
        for (int y = -2; y <= 2; y++)
        {
            [unroll]
            for (int x = -2; x <= 2; x++)
            {
                float2 uv = i.uv + float2(x, y) * _DepthTex_TexelSize.xy * 1.5;
                float d = tex2Dlod(_DepthTex, float4(uv, 0, 0)).r;
                float w = exp(-(x * x + y * y) * 0.25) * saturate(1 - abs(d - d0) / max(0.02 * d0, 1e-3));
                acc += tex2Dlod(_MainTex, float4(uv, 0, 0)).r * w;
                wsum += w;
            }
        }
        return acc / max(wsum, 1e-4);
    }

    // ---- 10:SP7 3D 空間ゴボ投影 ＆ 足元ミスト / 深度フォグ ----
    float DramaNoise2D(float2 p)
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

    float3 ReconstructWorldPos(float2 uv, float eyeDepth)
    {
        float2 ndc = uv * 2.0 - 1.0;
        if (_CamProj.z > 0.0001)
        {
            return _CamPos.xyz
                + _CamRight.xyz * (ndc.x * _CamProj.z * _CamProj.y)
                + _CamUp.xyz * (ndc.y * _CamProj.z)
                + _CamFwd.xyz * eyeDepth;
        }
        float3 ray = _CamFwd.xyz
            + _CamRight.xyz * (ndc.x * _CamProj.x * _CamProj.y)
            + _CamUp.xyz * (ndc.y * _CamProj.x);
        return _CamPos.xyz + ray * eyeDepth;
    }

    float4 SampleGobo(float2 uv, float soft, bool isColor)
    {
        float lod = soft * 1.25;
        if (soft <= 0.01) return tex2Dlod(_GoboTex, float4(uv, 0, 0));
        float r = soft * 0.045;
        static const float2 kGobo[8] =
        {
            float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
            float2(0.707, 0.707), float2(-0.707, 0.707), float2(0.707, -0.707), float2(-0.707, -0.707),
        };
        float4 c0 = tex2Dlod(_GoboTex, float4(uv, 0, lod));
        if (!isColor)
        {
            float4 s = c0 * 2.0;
            [unroll] for (int k = 0; k < 8; k++)
                s += tex2Dlod(_GoboTex, float4(uv + kGobo[k] * r, 0, lod));
            return s * 0.1;
        }
        // カラーゴボ(ステンドグラス)は透明黒との混色で縁が濁らないようアルファ重み付きでぼかす
        float3 accRgb = c0.rgb * c0.a * 2.0;
        float accA = c0.a * 2.0;
        [unroll] for (int k = 0; k < 8; k++)
        {
            float4 sk = tex2Dlod(_GoboTex, float4(uv + kGobo[k] * r, 0, lod));
            accRgb += sk.rgb * sk.a;
            accA += sk.a;
        }
        return float4(accA > 1e-4 ? accRgb / accA : 0, accA * 0.1);
    }

    float4 fragDrama(v2f i) : SV_Target
    {
        float4 c = tex2D(_MainTex, i.uv);
        float a = c.a;
        float3 rgb = a > 1e-4 ? c.rgb / a : c.rgb;
        float d = tex2Dlod(_DepthTex, float4(i.uv, 0, 0)).r;
        bool hasGoboGeom = d < _CamProj.w;
        float fogFar = _FogFar > 0.1 ? _FogFar : _CamProj.w;
        bool hasRealGeom = d < fogFar;
        float3 worldPos = ReconstructWorldPos(i.uv, min(d, fogFar));

        // 1. 3D 空間ゴボ投影(被写体・スタジオ壁・床など実体深度がある面へ光模様を投影)
        if (_GoboParams.x > 0.001 && hasGoboGeom && a > 1e-4)
        {
            float3 rel = worldPos - _GoboOrigin.xyz;
            float2 guv = float2(dot(rel, _GoboRight.xyz), dot(rel, _GoboUp.xyz)) * _GoboParams.y * 0.45 + 0.5 + _GoboOffset.xy;
            bool isColor = _GoboParams.w > 0.5;
            float4 gs = SampleGobo(guv, _GoboParams.z, isColor);
            float str = saturate(_GoboParams.x);
            float3 tint = ToLinear(saturate(_GoboColor.rgb));

            if (isColor)
            {
                // ステンドグラス:sRGB テクスチャのためサンプリング時点で Linear 済み(二重変換しない)
                float mask = saturate(gs.a);
                float3 glass = saturate(gs.rgb) * tint;
                float3 modCol = lerp(float3(1, 1, 1) * (1.0 - str * 0.72), lerp(float3(1, 1, 1), glass * 1.45, str), mask);
                rgb *= modCol;
            }
            else
            {
                // モノクロ系ゴボ(ブラインド・窓枠・木漏れ日・レース・スポット円)
                float mask = saturate(gs.r);
                float shade = lerp(1.0 - str * 0.76, 1.0 + str * 0.18, mask);
                float3 litTint = lerp(float3(1, 1, 1), tint, mask * str * 0.45);
                rgb *= shade * litTint;
            }
        }

        // 2. 足元ミスト ＆ 深度フォグ
        if (_FogParams.x > 0.001)
        {
            int mode = (int)round(_FogParams.y); // 0:足元ミスト, 1:奥行きフォグ, 2:両方
            float fogA = 0;

            if (mode == 0 || mode == 2)
            {
                // 足元ミスト:床からの高さが低いほど濃く、水平ノイズでゆらぐ
                // 空・背景(遠景)では極端な遠距離(900m)を使わず仮想距離(6m)で同じ高さ計算を行い、砂嵐ノイズと高さ段差を防ぐ
                float3 mistPos = hasRealGeom ? worldPos : ReconstructWorldPos(i.uv, min(6.0, fogFar));
                float h = max(0.0, mistPos.y - _FogParams2.x);
                float mistH = max(0.08, _FogParams.z);
                float hMask = exp(-h / mistH);
                float2 drift = float2(cos(_FogParams2.z), sin(_FogParams2.z)) * 0.35;
                float wisp = 0.72 + 0.28 * DramaNoise2D(mistPos.xz * 0.85 + drift);
                fogA = max(fogA, hMask * wisp);
            }
            if (mode == 1 || mode == 2)
            {
                // 深度フォグ:開始距離から遠くへ溶け込む(GoboMaxDepth ではなく実深度で判定)
                float startD = max(0.1, _FogParams.w);
                float rangeD = max(0.5, _FogParams2.y);
                float depthMask = hasRealGeom ? smoothstep(startD, startD + rangeD, d) : 1.0;
                fogA = max(fogA, depthMask);
            }

            fogA = saturate(fogA * _FogParams.x);
            float3 fogLin = ToLinear(saturate(_FogColor.rgb));
            if (_FogParams2.w > 0.5)
            {
                // 透過背景で霧を残す(ストレートアルファの Porter-Duff Over)
                float outA = saturate(fogA + a * (1.0 - fogA));
                rgb = outA > 1e-4 ? (fogLin * fogA + rgb * a * (1.0 - fogA)) / outA : 0;
                a = outA;
            }
            else if (a > 1e-4)
            {
                rgb = lerp(rgb, fogLin, fogA);
            }
        }

        return float4(rgb * (a > 1e-4 ? a : 1.0), a);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepth
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDof
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragPrefilter
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDown
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragUp
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragFinal
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAo
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragAoBlur
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragRaysMask
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragRaysBlur
            #pragma target 3.0
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDrama
            #pragma target 3.0
            ENDCG }
    }
}
