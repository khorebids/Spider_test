Shader "MechanicalSpider/Abdomen Status Display"
{
    Properties
    {
        _Energy ("Energy", Range(0, 1)) = 1
        _Health ("Health", Range(0, 1)) = 0.875
        _Ammo ("Ammo", Range(0, 1)) = 0.625
        [HDR] _EnergyColor ("Energy Colour", Color) = (0.015, 2.2, 3.2, 1)
        [HDR] _HealthColor ("Health Colour", Color) = (3.2, 1.22, 0.025, 1)
        [HDR] _AmmoColor ("Ammo Colour", Color) = (3.2, 0.063, 0.043, 1)
        _GlassColor ("Glass Colour", Color) = (0.018, 0.024, 0.029, 1)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        Pass
        {
            Name "Status Display"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _EnergyColor;
                half4 _HealthColor;
                half4 _AmmoColor;
                half4 _GlassColor;
                float _Energy;
                float _Health;
                float _Ammo;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = input.uv;
                return output;
            }

            float RoundedBox(float2 pos, float2 halfSize, float radius)
            {
                float2 q = abs(pos) - halfSize + radius;
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
            }

            float Coverage(float distance)
            {
                float aa = max(fwidth(distance), 0.001);
                return 1.0 - smoothstep(-aa, aa, distance);
            }

            float Grid(float2 pos)
            {
                float2 cell = pos * float2(14.0, 13.0);
                float2 gridDistance = abs(frac(cell - 0.5) - 0.5);
                float2 aa = max(fwidth(cell), 0.01);
                float2 mask = 1.0 - smoothstep(0.012, 0.012 + aa, gridDistance);
                return max(mask.x, mask.y);
            }

            float EnergyRing(float2 pos, float radius)
            {
                const float inverseTurn = 0.159154943;
                // Zero is at twelve o'clock and the arc fills clockwise.
                float angle = frac(atan2(pos.x, pos.y + 0.000001) * inverseTurn);
                // Differentiate the angle locally to avoid a one-turn jump at the seam.
                float2 gradient = float2(pos.y, -pos.x) * inverseTurn / max(dot(pos, pos), 0.00001);
                float angleWidth = max(abs(dot(gradient, ddx(pos))) + abs(dot(gradient, ddy(pos))), 0.0001);
                float segment = frac(angle * 48.0);
                float edge = min(segment, 1.0 - segment);
                float spacing = smoothstep(0.045, 0.045 + max(angleWidth * 48.0, 0.015), edge);
                float fill = saturate(_Energy);
                float powered = smoothstep(-angleWidth, angleWidth, fill - angle) * step(0.0001, fill);
                powered = lerp(powered, 1.0, step(1.0, fill));
                float band = Coverage(abs(radius - 0.891) - 0.045);
                float spine = Coverage(abs(radius - 0.954) - 0.006);
                float halo = exp2(-37.0 * abs(radius - 0.891));
                return band * spacing * (0.11 + 0.89 * powered)
                    + spine * (0.055 + powered * 0.19) + halo * (0.025 + 0.22 * powered);
            }

            float HealthSymbol(float2 pos)
            {
                float2 q = pos - float2(-0.345, 0.515);
                float barA = RoundedBox(q, float2(0.104, 0.028), 0.009);
                float barB = RoundedBox(q, float2(0.029, 0.105), 0.009);
                float distance = min(barA, barB);
                return Coverage(distance) + 0.25 * exp2(-53.0 * max(distance, 0.0));
            }

            float AmmoSymbol(float2 pos)
            {
                float2 q = pos - float2(0.345, 0.513);
                float light = 0.0;
                [unroll]
                for (int i = -1; i <= 1; ++i)
                {
                    float2 p = q - float2(i * 0.078, 0.0);
                    float taper = lerp(0.023, 0.003, smoothstep(0.022, 0.104, p.y));
                    float cartridge = max(abs(p.x) - taper, max(p.y - 0.104, -p.y - 0.097));
                    float inner = max(abs(p.x) - max(taper - 0.008, 0.0), max(p.y - 0.075, -p.y - 0.083));
                    float rim = Coverage(cartridge) - Coverage(inner);
                    light += rim + 0.34 * Coverage(inner) + 0.15 * exp2(-57.0 * max(cartridge, 0.0));
                }
                return light;
            }

            float BarStack(float2 pos, float fill)
            {
                float station = (pos.y + 0.597) / 0.112;
                float row = floor(station);
                float valid = step(0.0, row) * step(row, 7.0);
                float width = lerp(0.27, 0.53, saturate((row + 0.25) / 3.3));
                float2 q = float2(abs(pos.x) - 0.113 - 0.5 * width, (frac(station) - 0.5) * 0.112);
                float box = RoundedBox(q, float2(width * 0.5, 0.039), 0.012);
                float outside = Coverage(box);
                float inside = Coverage(box + 0.009);
                float lit = step(row + 0.5, saturate(fill) * 8.0);
                float topSheen = 0.16 * smoothstep(-0.035, 0.034, q.y);
                float glow = exp2(-64.0 * max(box, 0.0));
                return valid * ((outside - inside) * (0.31 + 0.49 * lit)
                    + inside * (0.048 + lit * (0.74 + topSheen)) + glow * (0.024 + 0.144 * lit));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 p = (input.uv - 0.5) * 2.0;
                float radius = length(p);
                float inside = Coverage(radius - 0.815);
                float side = step(0.0, p.x);
                float scan = 0.96 + 0.04 * sin(input.uv.y * 520.0 + _Time.y * 3.0);
                float glassEdge = 1.0 - abs(dot(normalize(input.normalWS), normalize(GetWorldSpaceViewDir(input.positionWS))));
                half3 tint = lerp(_HealthColor.rgb, _AmmoColor.rgb, side);
                half3 color = _GlassColor.rgb * (1.0 - 0.44 * radius * radius)
                    + 0.019 * glassEdge * glassEdge * half3(0.45, 0.60, 0.69);
                color += inside * (Grid(p) * 0.020 + tint * 0.013 * (1.0 - radius));
                color += _EnergyColor.rgb * EnergyRing(p, radius) * scan;
                float icon = lerp(HealthSymbol(p), AmmoSymbol(p), side);
                float bars = BarStack(p, lerp(_Health, _Ammo, side));
                color += inside * tint * (icon + bars) * scan;
                float divider = Coverage(abs(p.x) - 0.010) * Coverage(radius - 0.836);
                color = lerp(color, half3(0.007, 0.012, 0.016), divider * 0.90);
                return half4(color, 1.0);
            }
            ENDHLSL
        }
    }
}
