// SNAP Avatar Photo Studio:演出の粒(エディタ拡張の中だけで使う。アバターには入らない)。
// 粒 1 つ = 板 1 枚。頂点は粒の中心の位置を持ち、頂点シェーダーでカメラに向けて広げる(→ ParticleField.cs)。
//   uv  = 板の角(-1〜1)
//   uv2 = x: 直径(m), y: 画面の中での回転(ラジアン), z: 横の縮み(3D の傾き), w: アトラスのマスの番号
//   color = 粒の色(リニア)と不透明度
// 色は乗算済みアルファで重ねる。光る粒は色を足し、アルファは _KeepAlpha のときだけ明るさを入れる(透過の PNG に残す)。
// 2 つ目のパスは被写界深度のための深度の描画のときだけ(_APS_FxDepthPass = 1)、粒の濃い所を深度に書く。
Shader "Hidden/SNAPPhotoStudio/Particle"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _Grid;        // x = 横のマスの数, y = 縦のマスの数
    float _Glow;         // 明るさ
    float _Additive;     // 1 = 光る粒(色を足す)
    float _KeepAlpha;    // 1 = 光る粒の明るさをアルファにも入れる
    float _Lit;          // ライトで染める割合
    float4 _LightTint;   // ライトの色と明るさ(リニア)
    float _APS_FxDepthPass;

    struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 data : TEXCOORD1; float4 color : COLOR; };
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };

    v2f vert(appdata v)
    {
        v2f o;
        float3 center = UnityObjectToViewPos(v.vertex.xyz);
        float s, c;
        sincos(v.data.y, s, c);
        float2 corner = float2(v.uv.x * v.data.z, v.uv.y) * (v.data.x * 0.5);
        float2 off = float2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);
        o.pos = mul(UNITY_MATRIX_P, float4(center + float3(off, 0), 1));
        float cell = v.data.w;
        float cx = fmod(cell, _Grid.x);
        float cy = _Grid.y - 1 - floor(cell / _Grid.x);
        o.uv = (float2(cx, cy) + (v.uv * 0.5 + 0.5)) / _Grid.xy;
        o.color = v.color;
        return o;
    }

    float4 Shade(v2f i)
    {
        float4 t = tex2D(_MainTex, i.uv);
        float a = t.a * i.color.a;
        float3 col = t.rgb * i.color.rgb * lerp(float3(1, 1, 1), _LightTint.rgb, _Lit) * _Glow;
        return float4(col, a);
    }

    float4 frag(v2f i) : SV_Target
    {
        float4 p = Shade(i);
        if (_Additive > 0.5)
        {
            float3 add = p.rgb * p.a;
            return float4(add, _KeepAlpha * saturate(max(add.r, max(add.g, add.b))));
        }
        return float4(p.rgb * p.a, p.a);
    }

    float4 fragDepth(v2f i) : SV_Target
    {
        clip(_APS_FxDepthPass - 0.5);
        clip(tex2D(_MainTex, i.uv).a * i.color.a - 0.5);
        return 0;
    }
    ENDCG

    SubShader
    {
        Tags { "Queue" = "Transparent+10" "RenderType" = "Transparent" "IgnoreProjector" = "True" "PreviewType" = "Plane" }
        Pass
        {
            Blend One OneMinusSrcAlpha
            ZWrite Off ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG
        }
        Pass
        {
            ColorMask 0
            ZWrite On ZTest LEqual Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragDepth
            ENDCG
        }
    }
}
