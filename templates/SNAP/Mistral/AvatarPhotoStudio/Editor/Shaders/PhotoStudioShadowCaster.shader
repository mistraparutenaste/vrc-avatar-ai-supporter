// SNAP Avatar Photo Studio:床の影の計算用(エディタ拡張の中だけで使う。アバターには入らない)。
// 影用のカメラから RenderWithShader(…, "RenderType") で使い、アバターの形と「カメラからの距離」を写す。
//   R = 1(何かがある) / G = カメラの向きに沿った距離 ÷ _APS_CasterRange
// 半透明(RenderType = Transparent)のものはエフェクトなので影を落とさない。切り抜き(TransparentCutout)は _MainTex のアルファで切り抜く。
Shader "Hidden/SNAPPhotoStudio/ShadowCaster"
{
    CGINCLUDE
    #include "UnityCG.cginc"

    float4 _APS_CasterOrigin;   // xyz = 影用カメラの位置
    float4 _APS_CasterDir;      // xyz = 影用カメラの向き
    float _APS_CasterRange;     // 距離を割る値(m)

    struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; float2 uv : TEXCOORD1; };

    sampler2D _MainTex;
    float4 _MainTex_ST;
    float _Cutoff;

    v2f vert(appdata_base v)
    {
        v2f o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
        o.uv = TRANSFORM_TEX(v.texcoord.xy, _MainTex);
        return o;
    }

    float4 Encode(float3 world)
    {
        float d = dot(world - _APS_CasterOrigin.xyz, _APS_CasterDir.xyz) / _APS_CasterRange;
        return float4(1, d, 0, 1);
    }

    float4 fragOpaque(v2f i) : SV_Target { return Encode(i.world); }

    float4 fragCutout(v2f i) : SV_Target
    {
        clip(tex2D(_MainTex, i.uv).a - _Cutoff);
        return Encode(i.world);
    }
    ENDCG

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Cull Off ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragOpaque
            ENDCG
        }
    }

    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" }
        Pass
        {
            Cull Off ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment fragCutout
            ENDCG
        }
    }
}
