// Test pattern for the live renderer's first step: proves drawing, sizing and frame pacing before any real style.
// A slow diagonal gradient with a bar sweeping across once every 4 seconds, so stutter and dropped frames show.

cbuffer Frame : register(b0)
{
    float  seconds;     // time since start
    float2 size;        // swap chain size in pixels
    float  pad;
};

float4 VS(uint id : SV_VertexID) : SV_Position
{
    // one triangle that covers the screen: (-1,1), (3,1), (-1,-3), wound clockwise so the default back-face culling
    // keeps it (wound the other way it is silently skipped and nothing draws)
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p.x * 2 - 1, 1 - p.y * 2, 0, 1);
}

float4 PS(float4 pos : SV_Position) : SV_Target
{
    float2 uv = pos.xy / size;
    float3 c = lerp(float3(0.02, 0.05, 0.05), float3(0.10, 0.30, 0.22), saturate(0.6 * uv.x + 0.4 * (1 - uv.y)));
    float bar = frac(seconds / 4.0);
    c += 0.5 * smoothstep(0.012, 0.0, abs(uv.x - bar)) * float3(0.6, 1.0, 0.75);
    return float4(c, 1);
}
