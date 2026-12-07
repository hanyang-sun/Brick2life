Shader "Hidden/Brick2Life/ProjectorWarpOutput"
{
    Properties
    {
        _MainTex ("Projector Output", 2D) = "black" {}
    }
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4x4 _InvHomography;
            float4x4 _UvTransform;
            float4 _SourceUvRect; // (minU, minV, sizeU, sizeV)
            float _Gain;
            float _ContentEnabled;
            float _ScreenAligned;
            float _ScreenFlipX;
            float _ShowGrid;
            float _GridCells;
            float _ShowCorners;
            float _SelectedCorner;
            float4 _Corner0; // BL
            float4 _Corner1; // BR
            float4 _Corner2; // TR
            float4 _Corner3; // TL
            float4 _ScreenParamsInv; // (1/width, 1/height, aspect, 0)

            float CornerDot(float2 screenUv, float2 corner, float radius, float aspect)
            {
                float2 d = screenUv - corner;
                d.x *= aspect;
                float dist = length(d);
                return smoothstep(radius, radius * 0.65, dist);
            }

            float CornerRing(float2 screenUv, float2 corner, float innerR, float outerR, float aspect)
            {
                float2 d = screenUv - corner;
                d.x *= aspect;
                float dist = length(d);
                return step(innerR, dist) * step(dist, outerR);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float2 screenUv = i.uv;
                float3 mapped = mul((float3x3)_InvHomography, float3(screenUv, 1.0));
                float3 color = float3(0, 0, 0);
                if (_ContentEnabled > 0.5 && _ScreenAligned > 0.5)
                {
                    float2 physicalUv = float2(lerp(screenUv.x, 1.0 - screenUv.x, _ScreenFlipX), screenUv.y);
                    color = tex2D(_MainTex, physicalUv).rgb * _Gain;
                }

                if (abs(mapped.z) > 1e-6)
                {
                    float2 boardUv = mapped.xy / mapped.z;
                    if (boardUv.x >= 0.0 && boardUv.x <= 1.0 && boardUv.y >= 0.0 && boardUv.y <= 1.0)
                    {
                        if (_ContentEnabled > 0.5 && _ScreenAligned < 0.5)
                        {
                            float3 oriented = mul((float3x3)_UvTransform, float3(boardUv, 1.0));
                            float2 oUv = saturate(oriented.xy / max(1e-6, abs(oriented.z)));
                            float2 sampleUv = _SourceUvRect.xy + oUv * _SourceUvRect.zw;
                            color = tex2D(_MainTex, sampleUv).rgb * _Gain;
                        }

                        if (_ShowGrid > 0.5)
                        {
                            float cells = max(1.0, _GridCells);
                            float2 g = boardUv * cells;
                            float2 distToGrid = min(frac(g), 1.0 - frac(g));
                            float lineThick = 0.032;
                            float gridMask = 1.0 - min(step(lineThick, distToGrid.x), step(lineThick, distToGrid.y));

                            float borderThick = 0.008;
                            float borderMask = (boardUv.x < borderThick || boardUv.x > 1.0 - borderThick ||
                                                boardUv.y < borderThick || boardUv.y > 1.0 - borderThick) ? 1.0 : 0.0;

                            // Subtle center crosshair
                            float2 centerDist = abs(boardUv - 0.5);
                            float crossMask = ((centerDist.x < 0.003 && centerDist.y < 0.06) ||
                                               (centerDist.y < 0.003 && centerDist.x < 0.06)) ? 1.0 : 0.0;

                            // Origin (0,0) L-bracket marker so user immediately sees board orientation
                            float originMask = ((boardUv.x < 0.08 && boardUv.y < 0.015) ||
                                                (boardUv.y < 0.08 && boardUv.x < 0.015)) ? 1.0 : 0.0;

                            float3 gridColor = float3(0.35, 0.85, 0.95) * gridMask * 0.7;
                            gridColor = max(gridColor, float3(1.0, 1.0, 1.0) * borderMask);
                            gridColor = max(gridColor, float3(1.0, 0.9, 0.3) * crossMask * 0.9);
                            gridColor = max(gridColor, float3(0.2, 1.0, 0.35) * originMask);
                            color = max(color, gridColor);
                        }
                    }
                }

                if (_ShowCorners > 0.5)
                {
                    float aspect = max(0.1, _ScreenParamsInv.z);
                    float2 corners[4] = { _Corner0.xy, _Corner1.xy, _Corner2.xy, _Corner3.xy };
                    float3 cornerColors[4] = {
                        float3(0.2, 1.0, 0.35), // BL (Origin): Green
                        float3(0.2, 0.75, 1.0), // BR: Cyan
                        float3(1.0, 0.35, 0.75),// TR: Magenta
                        float3(1.0, 0.65, 0.2)  // TL: Orange
                    };
                    [unroll]
                    for (int idx = 0; idx < 4; idx++)
                    {
                        bool selected = abs(_SelectedCorner - (float)idx) < 0.25;
                        float dotRadius = selected ? 0.015 : 0.010;
                        float d = CornerDot(screenUv, corners[idx], dotRadius, aspect);
                        float3 col = selected ? float3(1.0, 0.95, 0.15) : cornerColors[idx];
                        color = lerp(color, col, d);
                        if (selected)
                        {
                            float ring = CornerRing(screenUv, corners[idx], 0.020, 0.026, aspect);
                            color = lerp(color, float3(1.0, 1.0, 1.0), ring);
                        }
                    }
                }

                return float4(saturate(color), 1.0);
            }
            ENDCG
        }
    }
}
