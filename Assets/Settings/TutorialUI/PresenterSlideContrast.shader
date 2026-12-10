Shader "ReHear/UI/Presenter Slide Contrast"
{
    Properties
    {
        [PerRendererData] _MainTex ("Slide Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _ContrastStrength ("Contrast Strength", Range(0, 0.5)) = 0.30
        _InkStrength ("Fine Dark Text", Range(0, 1)) = 0.84
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct Attributes
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 localPosition : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _TextureSampleAdd;
            half4 _Color;
            half _ContrastStrength;
            half _InkStrength;
            float4 _ClipRect;

            half InkLuminance(half3 rgb)
            {
                return dot(rgb, half3(0.2126h, 0.7152h, 0.0722h));
            }

            half3 Darker(half3 ink, half3 tap)
            {
                return InkLuminance(tap) < InkLuminance(ink) ? tap : ink;
            }

            half3 FineTap(float2 uv, float2 across, float2 up, half3 center)
            {
                half4 tap = tex2Dgrad(_MainTex, saturate(uv), across, up);
                return lerp(center, tap.rgb, tap.a);
            }

            half3 RestoreDarkStrokes(half3 center, float2 uv, float2 across, float2 up)
            {
                float2 fineAcross = across * 0.30;
                float2 fineUp = up * 0.30;
                // Read inside this screen pixel at a finer mip level to recover thin glyphs.
                float2 a = (across + up) * 0.26;
                float2 b = (across - up) * 0.26;
                half3 middle = FineTap(uv, fineAcross, fineUp, center);
                half3 topRight = FineTap(uv + a, fineAcross, fineUp, center);
                half3 bottomLeft = FineTap(uv - a, fineAcross, fineUp, center);
                half3 bottomRight = FineTap(uv + b, fineAcross, fineUp, center);
                half3 topLeft = FineTap(uv - b, fineAcross, fineUp, center);
                half3 darkest = Darker(Darker(center, middle),
                    Darker(Darker(topRight, bottomLeft), Darker(bottomRight, topLeft)));
                half3 coverage = (2.0h * middle + topRight + bottomLeft + bottomRight + topLeft) / 6.0h;
                // A weighted footprint softens the change when a thin stroke moves between pixels.
                half3 ink = lerp(coverage, darkest, 0.58h);
                half darkness = InkLuminance(darkest);
                half spread = max(darkest.r, max(darkest.g, darkest.b)) - min(darkest.r, min(darkest.g, darkest.b));
                half neutralInk = 1.0h - smoothstep(0.055h, 0.20h, spread);
                half visibleEdge = smoothstep(0.025h, 0.19h, InkLuminance(center) - darkness);
                half darkDetail = 1.0h - smoothstep(0.08h, 0.36h, darkness);
                return lerp(center, ink, _InkStrength * neutralInk * visibleEdge * darkDetail);
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.position);
                output.localPosition = input.position.xy;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color * _Color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 across = ddx(input.uv);
                float2 up = ddy(input.uv);
                // Use a slightly finer filter footprint so small details survive oblique viewing.
                const float detailFootprint = 0.75;
                half4 color = tex2Dgrad(_MainTex, saturate(input.uv),
                    across * detailFootprint, up * detailFootprint) + _TextureSampleAdd;
                half3 rgb = RestoreDarkStrokes(color.rgb, input.uv, across, up);
                #ifndef UNITY_COLORSPACE_GAMMA
                rgb = LinearToGammaSpace(rgb);
                #endif
                // Darken the edges of near-black lettering while keeping the tone curve continuous.
                half luminance = InkLuminance(rgb);
                half spread = max(rgb.r, max(rgb.g, rgb.b)) - min(rgb.r, min(rgb.g, rgb.b));
                half neutralShadow = 1.0h - smoothstep(0.05h, 0.18h, spread);
                half blackInk = 1.0h - smoothstep(0.04h, 0.32h, luminance);
                rgb *= 1.0h - _InkStrength * 0.8h * neutralShadow * blackInk;
                half shadowWeight = 1.0h - smoothstep(0.08h, 0.52h, luminance);
                half contrast = 2.0h * luminance - 1.0h - 0.45h * shadowWeight;
                rgb += _ContrastStrength * contrast * rgb * (1.0h - rgb);
                #ifndef UNITY_COLORSPACE_GAMMA
                rgb = GammaToLinearSpace(rgb);
                #endif
                half inPhoto = step(0.0, input.uv.x) * step(input.uv.x, 1.0) *
                    step(0.0, input.uv.y) * step(input.uv.y, 1.0);
                color.rgb = lerp(half3(.012h, .012h, .012h), rgb, inPhoto);
                color.a = lerp(1.0h, color.a, inPhoto);
                color *= input.color;
                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(input.localPosition, _ClipRect);
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001h);
                #endif
                color.rgb *= color.a;
                return color;
            }
            ENDCG
        }
    }
}
