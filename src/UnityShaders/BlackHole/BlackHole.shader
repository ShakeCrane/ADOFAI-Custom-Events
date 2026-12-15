Shader "Hidden/PEV/BlackHole"
{
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        GrabPass { }

        Pass
        {
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex pev_vertex
            #pragma fragment pev_fragment
            #include "UnityCG.cginc"

            Texture2D<float4> _GrabTexture;
            SamplerState sampler_GrabTexture;
            Texture2D<float4> _LensData;
            SamplerState sampler_LensData;
            Texture2D<float4> _StyleData;
            SamplerState sampler_StyleData;
            Texture2D<float4> _ColorData;
            SamplerState sampler_ColorData;
            float4 _PEVTime;

            struct PEVVertexInput
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
            };

            struct PEVVertexOutput
            {
                float4 position : SV_POSITION;
                float2 sceneUV : TEXCOORD0;
            };

            float2 PEVGrabUV(float2 uv)
            {
                uv.y = (uv.y - 0.5) * _ProjectionParams.x + 0.5;
            #if UNITY_UV_STARTS_AT_TOP
                return float2(uv.x, 1.0 - uv.y);
            #else
                return uv;
            #endif
            }

            PEVVertexOutput pev_vertex(PEVVertexInput input)
            {
                PEVVertexOutput output;
                output.position = UnityObjectToClipPos(input.vertex);
                float4 viewport = ComputeScreenPos(output.position);
                output.sceneUV = viewport.xy / viewport.w;
                return output;
            }

            float4 pev_fragment(PEVVertexOutput input) : SV_Target
            {
                float2 uv = saturate(input.sceneUV);
                float4 lens = _LensData.Sample(sampler_LensData, uv);
                float opacity = saturate(lens.a);
                if (opacity <= 0.001)
                    discard;

                float2 offset = (lens.rg - 0.5) * 0.15;
                float2 sourceUV = saturate(uv + offset);
                float3 scene = _GrabTexture.Sample(sampler_GrabTexture, PEVGrabUV(sourceUV)).rgb;

                float4 style = _StyleData.Sample(sampler_StyleData, uv);
                float4 ringColor = _ColorData.Sample(sampler_ColorData, uv);
                float radius = saturate(lens.b);
                float coreSize = clamp(style.r, 0.08, 0.65);
                float ringWidth = clamp(style.g, 0.015, 0.2);
                float ringIntensity = saturate(style.b) * 3.0;

                float aa = max(fwidth(radius), 0.0015);
                float core = 1.0 - smoothstep(coreSize - aa, coreSize + aa, radius);
                float ringCenter = coreSize + ringWidth * 0.82;
                float ringDistance = abs(radius - ringCenter);
                float ring = 1.0 - smoothstep(ringWidth * 0.30, ringWidth, ringDistance);
                float glow = exp(-ringDistance / max(ringWidth * 1.75, 0.01)) * ringIntensity * 0.18;

                float2 radial = normalize(offset + float2(0.00001, 0.00001));
                float angle = atan2(radial.y, radial.x);
                float swirl = 0.82 + 0.18 * sin(angle * 5.0 + _PEVTime.y * 1.8);
                float3 accretion = ringColor.rgb * (ring * ringIntensity * swirl + glow);

                float3 rgb = lerp(scene, float3(0.0, 0.0, 0.0), core);
                rgb += accretion;
                return float4(saturate(rgb) * opacity, opacity);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
