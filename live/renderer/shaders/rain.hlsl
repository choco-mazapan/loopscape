// Code-rain, drawn live. The same steps as the style maker (make_style.rain_frame) and the answer key's rebuild():
// per cell, the falling streams' light in that cell and the photo's brightness give a colour; per pixel, a letter's
// ink blends that colour over the background. The CPU moves the stream heads each frame (k0, f); everything else is
// loaded once from the exported style data.
//
// The vertex shader is the full-screen triangle in test.hlsl.

cbuffer Rain : register(b0)
{
    float2 offset;     // where the style's top-left corner lands in the target, in pixels
    float  scale;      // target pixels per style pixel
    float  strength;   // rain strength (the style maker's --rain-strength)
    int2   crop;       // the visible picture's corner inside the padded cell grid, in pixels
    int2   cell;       // cell size in pixels (w, h)
    int2   view;       // the visible picture's size in pixels (w, h)
    int2   unused;
};

struct Stream          // one falling stream, two slots per column (amp 0 = empty slot)
{
    int   track;       // rows in one lap: the column height plus tail plus gap
    int   k0;          // the row the head has just passed
    float f;           // how far it is towards the next row, 0..1
    float tail;        // tail length in rows
    float amp;         // stream strength
    float3 unused;
};

Texture2D<float>       brightness : register(t0);   // per cell, 0..1
Texture2D<uint>        photoLetter : register(t1);  // per cell, letter index for the still photo
Texture2D<uint>        codeLetter : register(t2);   // per cell, letter index where rain passes
Texture2DArray<float>  atlas : register(t3);        // letters: cell-sized ink masks, 0..1
Texture1D<float4>      palette : register(t4);      // 256 colours, 0 = background
StructuredBuffer<Stream> streams : register(t5);    // column * 2 + slot

float Tail(int d, float len)
{
    float x = max(0.0, 1.0 - d / len);
    return d < len ? x * x : 0.0;
}

float4 PS(float4 pos : SV_Position) : SV_Target
{
    int2 sp = clamp(int2(floor((pos.xy - offset) / scale)), int2(0, 0), view - 1) + crop;
    int2 c = int2(uint2(sp) / uint2(cell));   // both positive; unsigned division is the fast kind
    int2 inCell = sp - c * cell;

    float dark = 1.0, unlit = 1.0;
    [unroll] for (int k = 0; k < 2; k++) {
        Stream s = streams[c.x * 2 + k];
        if (s.amp > 0.0) {
            // rows behind the head, around the track. The loader guarantees track >= rows in a column, so adding one
            // track keeps the numbers positive and the remainder well defined (HLSL's % with a negative side isn't).
            uint t = uint(s.track);
            int d0 = int(uint(s.k0 - c.y + s.track) % t);
            int d1 = int(uint(s.k0 + 1 - c.y + s.track) % t);
            float lit = s.amp * ((1.0 - s.f) * Tail(d0, s.tail) + s.f * Tail(d1, s.tail));
            float head = s.amp * ((1.0 - s.f) * (d0 == 0 ? 1.0 : 0.0) + s.f * (d1 == 0 ? 1.0 : 0.0));
            dark *= 1.0 - lit;
            unlit *= 1.0 - head;
        }
    }
    float r = saturate((1.0 - dark) * strength);
    float head = saturate((1.0 - unlit) * strength);

    float p = brightness.Load(int3(c, 0));
    float lo = 0.06 + 0.62 * p;
    float b = lo + (1.0 - lo) * (r > 0.0 ? pow(r, 1.3) : 0.0) * (0.75 + 0.25 * p);
    b = b + (1.0 - b) * 0.85 * head;
    uint idx = uint(clamp(b * 255.0 + 0.5, 0.0, 255.0));
    float3 colour = palette.Load(int2(idx, 0)).rgb;
    float3 bg = palette.Load(int2(0, 0)).rgb;

    float w = saturate(r / 0.35);
    float a0 = atlas.Load(int4(inCell, photoLetter.Load(int3(c, 0)), 0));
    float a1 = atlas.Load(int4(inCell, codeLetter.Load(int3(c, 0)), 0));
    float alpha = a0 + (a1 - a0) * w;
    return float4(bg + (colour - bg) * alpha, 1.0);
}
