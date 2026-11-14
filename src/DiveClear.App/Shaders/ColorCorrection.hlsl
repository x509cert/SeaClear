StructuredBuffer<uint> Input : register(t0);
StructuredBuffer<double> C : register(t1);
StructuredBuffer<uint> Encoding : register(t2);
RWStructuredBuffer<uint> Output : register(u0);

precise double Luma(double r, double g, double b)
{
    precise double value = C[526] * r + C[527] * g + C[528] * b;
    return value;
}

precise double Grade(double v)
{
    precise double value = max(double(0), (v * C[514] - C[529]) * C[515] + C[529]);
    return value;
}

precise double Protect(double v)
{
    if (C[533] == double(0) || v <= C[524])
        return v;
    precise double excess = v - C[524];
    precise double value = C[524] + C[525] * (excess / (C[525] + excess));
    return value;
}

uint Encode(double v)
{
    if (v <= double(0)) return 0;
    if (v >= double(1)) return 255;
    precise double bucket = v * double(4096);
    uint result = Encoding[(uint)bucket];
    return result < 255 && v >= C[256 + result] ? result + 1 : result;
}

[numthreads(512, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    uint count, stride;
    Input.GetDimensions(count, stride);
    uint index = id.x + id.y * 65535u * 512u;
    if (index >= count) return;
    uint pixel = Input[index];
    precise double r = C[(pixel >> 16) & 255];
    precise double g = C[(pixel >> 8) & 255];
    precise double b = C[pixel & 255];
    if (C[534] > double(0))
    {
        precise double estimate = g * C[535] + b * (double(1) - C[535]);
        r += max(double(0), estimate - r) * C[534];
    }
    precise double original = Luma(r, g, b);
    r *= C[511];
    g *= C[512];
    b *= C[513];
    precise double changed = Luma(r, g, b);
    precise double normalization = changed > double(0) ? original / changed : double(1);
    r *= normalization;
    g *= normalization;
    b *= normalization;
    precise double divisor = double(1) - C[517];
    r = max(double(0), (r - C[517] * C[530]) / divisor);
    g = max(double(0), (g - C[517] * C[531]) / divisor);
    b = max(double(0), (b - C[517] * C[532]) / divisor);
    precise double luma = Luma(r, g, b);
    r = luma + (r - luma) * C[516];
    g = luma + (g - luma) * C[516];
    b = luma + (b - luma) * C[516];
    r = Grade(r) * C[518] + C[521];
    g = Grade(g) * C[519] + C[522];
    b = Grade(b) * C[520] + C[523];
    r = Protect(r);
    g = Protect(g);
    b = Protect(b);
    Output[index] = (pixel & 0xff000000) | (Encode(r) << 16) | (Encode(g) << 8) | Encode(b);
}
