#include "internal.hpp"

#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_2.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <vector>

namespace {

template <class T>
struct ComPtr {
    T* ptr = nullptr;
    ComPtr() = default;
    ~ComPtr() { reset(); }
    ComPtr(const ComPtr&) = delete;
    ComPtr& operator=(const ComPtr&) = delete;
    void reset(T* p = nullptr) {
        if (ptr) ptr->Release();
        ptr = p;
    }
    T** put() { reset(); return &ptr; }
    T* operator->() const { return ptr; }
    explicit operator bool() const { return ptr != nullptr; }
};

constexpr float kPi = 3.14159265358979323846f;

// Aligned constant buffer matching HLSL cbuffer ViewportCB (multiple of 16 bytes)
struct alignas(16) ViewportCB {
    float canvasSize[2];
    float devSize[2];

    float origSize[2];
    float hasOrig;
    float hasDev;

    float zoom;
    float panX;
    float panY;
    float straightenRad;

    float cropX;
    float cropY;
    float cropW;
    float cropH;

    int32_t rotateSteps;
    int32_t flipH;
    int32_t flipV;
    int32_t compareMode;

    float splitPos;
    int32_t showCropGrid;
    int32_t maskOverlay;
    int32_t maskOverlayIdx;

    float bgColor[4];

    // Layer 2 Uniforms
    float wbGain[3];
    float exposureGain;

    float cbMaster[3];
    float contrast;

    float cbShadows[3];
    float brightness;

    float cbMidtones[3];
    float saturation;

    float cbHighlights[3];
    float highlights;

    float cbLum[4];

    float shadows;
    float blackPoint;
    float whitePoint;
    float vignetteAmount;

    float vignetteMidpoint;
    float midGrey;
    uint32_t l2Enabled;
    uint32_t curvesActive;

    float vibrance;
    uint32_t hslActive;
    uint32_t mixerActive;
    uint32_t localCount;

    float hslHue0[4];
    float hslHue1[4];
    float hslSat0[4];
    float hslSat1[4];
    float hslLum0[4];
    float hslLum1[4];

    float mixR[4];
    float mixG[4];
    float mixB[4];

    float localBase[12];           // 0..10 used + 1 pad
    float localCoverage[8];        // packed in two float4 via uint/float arrays in HLSL
    float localDelta[8 * 12];      // 8 layers * 3 float4 each (d[0..10] + pad)

    // LUT parameters
    float lutInR[4];
    float lutInG[4];
    float lutInB[4];
    float lutOutR[4];
    float lutOutG[4];
    float lutOutB[4];
    float lutDmin[4];
    float lutDmax[4];
    float lutScale[4];
    uint32_t lutEnabled;
    uint32_t lutN;
    uint32_t lutConvert;
    uint32_t lutCurve;
    float lutIntensity;
    uint32_t xfSrcMode;
    uint32_t xfDstMode;
    uint32_t xfIdentity;

    // Display P3 -> sRGB OutputTransform matrix & CAM16 parameters
    float xfMatRow0[4];
    float xfMatRow1[4];
    float xfMatRow2[4];
    float xfM2XRow0[4];
    float xfM2XRow1[4];
    float xfM2XRow2[4];
    float xfM2RRow0[4];
    float xfM2RRow1[4];
    float xfM2RRow2[4];
    float xfK[24];                 // k[0..21] + pad
    uint32_t xfCam16Active;
    uint32_t xfLightnessActive;
    uint32_t xfNl;
    uint32_t xfNh;
};

static const char* kViewportHLSL_1 = R"HLSL(
struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID) {
    VSOut o;
    float2 p = float2((vid << 1) & 2, vid & 2);
    o.pos = float4(p * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    o.uv = p;
    return o;
}

cbuffer ViewportCB : register(b0) {
    float2 canvasSize;
    float2 devSize;

    float2 origSize;
    float hasOrig;
    float hasDev;

    float zoom;
    float panX;
    float panY;
    float straightenRad;

    float cropX;
    float cropY;
    float cropW;
    float cropH;

    int rotateSteps;
    int flipH;
    int flipV;
    int compareMode;

    float splitPos;
    int showCropGrid;
    int maskOverlay;
    int maskOverlayIdx;

    float4 bgColor;

    float3 wbGain;
    float exposureGain;

    float3 cbMaster;
    float contrast;

    float3 cbShadows;
    float brightness;

    float3 cbMidtones;
    float saturation;

    float3 cbHighlights;
    float highlights;

    float4 cbLum;

    float shadows;
    float blackPoint;
    float whitePoint;
    float vignetteAmount;

    float vignetteMidpoint;
    float midGrey;
    uint l2Enabled;
    uint curvesActive;

    float vibrance;
    uint hslActive;
    uint mixerActive;
    uint localCount;

    float4 hslHue0;
    float4 hslHue1;
    float4 hslSat0;
    float4 hslSat1;
    float4 hslLum0;
    float4 hslLum1;

    float4 mixR;
    float4 mixG;
    float4 mixB;

    float4 localBase[3];
    float4 localCoverage[2];
    float4 localDelta[24];

    float4 lutInR;
    float4 lutInG;
    float4 lutInB;
    float4 lutOutR;
    float4 lutOutG;
    float4 lutOutB;
    float4 lutDmin;
    float4 lutDmax;
    float4 lutScale;
    uint lutEnabled;
    uint lutN;
    uint lutConvert;
    uint lutCurve;
    float lutIntensity;
    uint xfSrcMode;
    uint xfDstMode;
    uint xfIdentity;

    float4 xfMatRow0;
    float4 xfMatRow1;
    float4 xfMatRow2;
    float4 xfM2XRow0;
    float4 xfM2XRow1;
    float4 xfM2XRow2;
    float4 xfM2RRow0;
    float4 xfM2RRow1;
    float4 xfM2RRow2;
    float4 xfK[6];
    uint xfCam16Active;
    uint xfLightnessActive;
    uint xfNl;
    uint xfNh;
};

Texture2D<float4> texDev   : register(t0);
Texture2D<float4> texOrig  : register(t1);
Buffer<float>     bufCurve : register(t2);
Buffer<float>     bufLut   : register(t3);
Buffer<float>     bufCmax  : register(t4);
Texture2D<float>  texMasks[8] : register(t5);
SamplerState      samLinear : register(s0);

float spow(float v, float p) {
    float s = v < 0.0f ? -1.0f : (v > 0.0f ? 1.0f : 0.0f);
    return s * pow(abs(v), p);
}

float cctfDecode(float v, uint mode) {
    if (mode == 0u) return (0.040449936f >= v) ? v / 12.92f : spow((v + 0.055f) / 1.055f, 2.4f);
    if (mode == 1u) return (v < 16.0f / 512.0f) ? v / 16.0f : pow(max(v, 0.0f), 1.8f);
    if (mode == 2u) return pow(max(v, 0.0f), 563.0f / 256.0f);
    return v;
}

float cctfEncode(float v, uint mode) {
    if (mode == 0u) return (v <= 0.0031308f) ? 12.92f * v : 1.055f * spow(v, 1.0f / 2.4f) - 0.055f;
    if (mode == 1u) return (v < 1.0f / 512.0f) ? v * 16.0f : pow(max(v, 0.0f), 1.0f / 1.8f);
    if (mode == 2u) return pow(max(v, 0.0f), 256.0f / 563.0f);
    return v;
}

float getK(uint idx) {
    return xfK[idx >> 2][idx & 3];
}

float invConeHelper(float va, float Dc, float F_L) {
    float vm = va - 0.1f;
    float sv = vm >= 0.0f ? 1.0f : -1.0f;
    float av = abs(vm);
    float base_ = (av < 400.0f) ? (27.13f * av) / (400.0f - av) : 0.0f;
    return (100.0f / F_L) * sv * pow(base_, 1.0f / 0.42f) / Dc;
}

float lutDecodeHelper(float v, uint crv) {
    float a = abs(v), s = v < 0.0f ? -1.0f : 1.0f;
    float ln = crv == 1u ? pow(a, 2.4f) : (a <= 0.04045f ? a / 12.92f : pow((a + 0.055f) / 1.055f, 2.4f));
    return s * ln;
}

float lutEncodeHelper(float ln, uint crv) {
    float a = abs(ln), s = ln < 0.0f ? -1.0f : 1.0f;
    float v = crv == 1u ? pow(a, 1.0f / 2.4f) : (a <= 0.0031308f ? a * 12.92f : 1.055f * pow(a, 1.0f / 2.4f) - 0.055f);
    return s * v;
}

float3 lutAtHelper(uint r, uint g, uint b) {
    uint idx = 3u * (r + lutN * (g + lutN * b));
    return float3(bufLut[idx], bufLut[idx + 1u], bufLut[idx + 2u]);
}

)HLSL";

static const char* kViewportHLSL_2 = R"HLSL(

float3 cam16Compress(float3 rgb) {
    float F_L = getK(0), N_bb = getK(1), N_cb = getK(2), n_ = getK(3), z = getK(4), A_w = getK(5), c_ = getK(6), N_c = getK(7);
    float L_grid0 = getK(8), L_grid1 = getK(9), h_grid0 = getK(10), h_step = getK(11);
    float threshold = getK(12), limit = getK(13), power_ = getK(14);
    float lc_threshold = getK(15), lc_limit = getK(16), lc_power = getK(17), L_white = getK(18);
    float D0 = getK(19), D1 = getK(20), D2 = getK(21);

    float e_c = pow(1.64f - pow(0.29f, n_), 0.73f);
    float inv_FL4 = pow(F_L, 0.25f);

    float X = (xfM2XRow0.x * rgb.r + xfM2XRow0.y * rgb.g + xfM2XRow0.z * rgb.b) * 100.0f;
    float Y = (xfM2XRow1.x * rgb.r + xfM2XRow1.y * rgb.g + xfM2XRow1.z * rgb.b) * 100.0f;
    float Z = (xfM2XRow2.x * rgb.r + xfM2XRow2.y * rgb.g + xfM2XRow2.z * rgb.b) * 100.0f;

    float R = 0.401288f * X + 0.650173f * Y - 0.051461f * Z;
    float G = -0.250268f * X + 1.204414f * Y + 0.045854f * Z;
    float B = -0.002079f * X + 0.048952f * Y + 0.953127f * Z;

    float Rc = D0 * R, Gc = D1 * G, Bc = D2 * B;
    float sR = Rc >= 0.0f ? 1.0f : -1.0f, sG = Gc >= 0.0f ? 1.0f : -1.0f, sB = Bc >= 0.0f ? 1.0f : -1.0f;
    float fR = pow(F_L * abs(Rc) / 100.0f, 0.42f);
    float fG = pow(F_L * abs(Gc) / 100.0f, 0.42f);
    float fB = pow(F_L * abs(Bc) / 100.0f, 0.42f);
    float Ra = 400.0f * sR * fR / (27.13f + fR) + 0.1f;
    float Ga = 400.0f * sG * fG / (27.13f + fG) + 0.1f;
    float Ba = 400.0f * sB * fB / (27.13f + fB) + 0.1f;

    float a = Ra - 12.0f * Ga / 11.0f + Ba / 11.0f;
    float bb = (Ra + Ga - 2.0f * Ba) / 9.0f;
    float hrad = atan2(bb, a);
    float e_t = 0.25f * (cos(hrad + 2.0f) + 3.8f);

    float A = (2.0f * Ra + Ga + Ba / 20.0f - 0.305f) * N_bb;
    float Aratio = A / A_w;
    float sJ = Aratio >= 0.0f ? 1.0f : -1.0f;
    float J = 100.0f * sJ * pow(abs(Aratio), c_ * z);

    float den = Ra + Ga + 21.0f * Ba / 20.0f;
    float t = 0.0f;
    if (den != 0.0f) t = (50000.0f / 13.0f * N_c * N_cb * e_t * sqrt(a * a + bb * bb)) / den;
    float sq = sqrt(abs(J) / 100.0f);
    float C = (t > 0.0f) ? pow(t, 0.9f) * sq * e_c : 0.0f;
    float M = C * inv_FL4;

    float Mp = (1.0f / 0.0228f) * log(1.0f + 0.0228f * M);
    float Jp = 1.7f * J / (1.0f + 0.007f * J);
    bool lightness_moved = false;

    if (xfLightnessActive != 0u) {
        float Ln = Jp / L_white;
        if (Ln > lc_threshold) {
            lightness_moved = true;
            float lsc = lc_limit - lc_threshold;
            float lx = (Ln - lc_threshold) / lsc;
            float ly = lx / pow(1.0f + pow(lx, lc_power), 1.0f / lc_power);
            Ln = lc_threshold + lsc * ly;
        }
        Jp = Ln * L_white;
    }

    float Lc = clamp(Jp, L_grid0, L_grid1);
    float Li = (Lc - L_grid0) / (L_grid1 - L_grid0) * float(xfNl - 1u);
    int l0 = clamp(int(floor(Li)), 0, int(xfNl) - 2);
    float lf = Li - float(l0);
    float hi_ = (hrad - h_grid0) / h_step;
    float hfl = floor(hi_);
    int nhi = int(xfNh);
    int h0 = (int(hfl) % nhi + nhi) % nhi;
    int h1 = (h0 + 1) % nhi;
    float hf = hi_ - hfl;
    float c00 = bufCmax[l0 * nhi + h0], c01 = bufCmax[l0 * nhi + h1];
    float c10 = bufCmax[(l0 + 1) * nhi + h0], c11 = bufCmax[(l0 + 1) * nhi + h1];
    float Cmax = (1.0f - lf) * ((1.0f - hf) * c00 + hf * c01) + lf * ((1.0f - hf) * c10 + hf * c11);
    float safe = max(Cmax, 1e-9f);

    float d = Mp / safe;
    if (d <= threshold && !lightness_moved && t > 0.0f && sq > 0.0f && C > 0.0f) return rgb;
    if (d > threshold) {
        float sc = limit - threshold;
        float xk = (d - threshold) / sc;
        float yk = xk / pow(1.0f + pow(xk, power_), 1.0f / power_);
        d = threshold + sc * yk;
    }
    float Mp_new = d * safe;
    float M_new = (exp(Mp_new * 0.0228f) - 1.0f) / 0.0228f;
    float J_new = Jp / (1.7f - 0.007f * Jp);
    float C_new = M_new / inv_FL4;

    float sJ2 = J_new >= 0.0f ? 1.0f : -1.0f;
    float A2 = A_w * sJ2 * pow(abs(J_new) / 100.0f, 1.0f / (c_ * z));
    float sq2 = sqrt(abs(J_new) / 100.0f);
    float t2 = (sq2 > 0.0f && C_new > 0.0f) ? pow(C_new / (sq2 * e_c), 1.0f / 0.9f) : 0.0f;
    float ca = cos(hrad), sa = sin(hrad);
    float p2 = A2 / N_bb + 0.305f;
    float p3 = 21.0f / 20.0f;
    float a2 = 0.0f, b2 = 0.0f;
    if (t2 != 0.0f) {
        float p1 = ((50000.0f / 13.0f) * N_c * N_cb * e_t) / t2;
        if (abs(sa) >= abs(ca)) {
            float p4 = p1 / sa;
            b2 = (p2 * (2.0f + p3) * (460.0f / 1403.0f)) /
                 (p4 + (2.0f + p3) * (220.0f / 1403.0f) * (ca / sa) - (27.0f / 1403.0f) + p3 * (6300.0f / 1403.0f));
            a2 = b2 * (ca / sa);
        } else {
            float p5 = p1 / ca;
            a2 = (p2 * (2.0f + p3) * (460.0f / 1403.0f)) /
                 (p5 + (2.0f + p3) * (220.0f / 1403.0f) - ((27.0f / 1403.0f) - p3 * (6300.0f / 1403.0f)) * (sa / ca));
            b2 = a2 * (sa / ca);
        }
    }
    float Ra2 = (460.0f * p2 + 451.0f * a2 + 288.0f * b2) / 1403.0f;
    float Ga2 = (460.0f * p2 - 891.0f * a2 - 261.0f * b2) / 1403.0f;
    float Ba2 = (460.0f * p2 - 220.0f * a2 - 6300.0f * b2) / 1403.0f;

    float nR = invConeHelper(Ra2, D0, F_L), nG = invConeHelper(Ga2, D1, F_L), nB = invConeHelper(Ba2, D2, F_L);
    float nX = (1.86206786f * nR - 1.01125463f * nG + 0.14918677f * nB) * 0.01f;
    float nY = (0.38752654f * nR + 0.62144744f * nG - 0.00897398f * nB) * 0.01f;
    float nZ = (-0.01584150f * nR - 0.03412294f * nG + 1.04996444f * nB) * 0.01f;
    return float3(
        xfM2RRow0.x * nX + xfM2RRow0.y * nY + xfM2RRow0.z * nZ,
        xfM2RRow1.x * nX + xfM2RRow1.y * nY + xfM2RRow1.z * nZ,
        xfM2RRow2.x * nX + xfM2RRow2.y * nY + xfM2RRow2.z * nZ
    );
}

float3 outputToSrgb(float3 p3) {
    if (xfIdentity != 0u) return saturate(p3);
    float3 lin = float3(
        cctfDecode(p3.r, xfSrcMode),
        cctfDecode(p3.g, xfSrcMode),
        cctfDecode(p3.b, xfSrcMode)
    );
    float3 dstLin = float3(
        xfMatRow0.x * lin.r + xfMatRow0.y * lin.g + xfMatRow0.z * lin.b,
        xfMatRow1.x * lin.r + xfMatRow1.y * lin.g + xfMatRow1.z * lin.b,
        xfMatRow2.x * lin.r + xfMatRow2.y * lin.g + xfMatRow2.z * lin.b
    );
    if (xfCam16Active != 0u) {
        dstLin = cam16Compress(dstLin);
    }
    return saturate(float3(
        cctfEncode(saturate(dstLin.r), xfDstMode),
        cctfEncode(saturate(dstLin.g), xfDstMode),
        cctfEncode(saturate(dstLin.b), xfDstMode)
    ));
}

)HLSL";

static const char* kViewportHLSL_3 = R"HLSL(

float l2Luma(float3 c) { return dot(c, float3(0.2126f, 0.7152f, 0.0722f)); }

float l2TonePosition(float l, float mg) {
    float m = saturate(mg);
    if (m <= 0.0f || m >= 1.0f) m = 0.5f;
    return (l <= m) ? 0.5f * l / m : 0.5f + 0.5f * (l - m) / (1.0f - m);
}

float2 l2Chroma(float3 d) {
    return float2(d.r - 0.5f * (d.g + d.b), 0.8660254f * (d.g - d.b));
}

float3 l2FromChroma(float2 p) {
    float q = p.y / 0.8660254f;
    float s = -2.0f * 0.2126f * p.x - (0.7152f - 0.0722f) * q;
    return float3(p.x + 0.5f * s, 0.5f * (s + q), 0.5f * (s - q));
}

float3 l2Vibrance(float3 c, float v) {
    float mx = max(max(c.r, c.g), c.b), mn = min(min(c.r, c.g), c.b);
    float sat = mx > 1e-4f ? saturate((mx - mn) / mx) : 0.0f;
    float l = l2Luma(c);
    return l + (c - l) * max(1.0f + v * (1.0f - sat), 0.0f);
}

float3 l2Hsl(float3 c) {
    float l = l2Luma(c);
    float3 d = c - l;
    float2 p = l2Chroma(d);
    float chroma = length(p);
    if (chroma < 1e-6f) return c;
    float h = atan2(p.y, p.x) * 57.29577951f;
    if (h < 0.0f) h += 360.0f;
    const float centres[9] = { 0.0f, 30.0f, 60.0f, 120.0f, 180.0f, 240.0f, 270.0f, 300.0f, 360.0f };
    float hue[8] = { hslHue0.x, hslHue0.y, hslHue0.z, hslHue0.w, hslHue1.x, hslHue1.y, hslHue1.z, hslHue1.w };
    float sat[8] = { hslSat0.x, hslSat0.y, hslSat0.z, hslSat0.w, hslSat1.x, hslSat1.y, hslSat1.z, hslSat1.w };
    float lum[8] = { hslLum0.x, hslLum0.y, hslLum0.z, hslLum0.w, hslLum1.x, hslLum1.y, hslLum1.z, hslLum1.w };
    uint i = 0u;
    [unroll] for (uint k = 0u; k < 7u; ++k) { if (h >= centres[k + 1u]) i = k + 1u; }
    uint j = (i + 1u) % 8u;
    float t = saturate((h - centres[i]) / (centres[i + 1u] - centres[i]));
    t = t * t * (3.0f - 2.0f * t);
    float turn = lerp(hue[i], hue[j], t), scale = max(1.0f + lerp(sat[i], sat[j], t), 0.0f);
    float lift = lerp(lum[i], lum[j], t);
    float cs = cos(turn), sn = sin(turn);
    float2 q = float2(p.x * cs - p.y * sn, p.x * sn + p.y * cs) * scale;
    c = l + l2FromChroma(q);
    return c * (1.0f + 0.5f * lift * smoothstep(0.0f, 0.2f, chroma));
}

float l2Curve(float x, uint row) {
    float v = saturate(x) * 255.0f;
    uint i = min(uint(v), 254u);
    float f = v - float(i);
    uint off = row * 256u;
    return lerp(bufCurve[off + i], bufCurve[off + i + 1u], f);
}

float getLocalBase(uint idx) { return localBase[idx >> 2][idx & 3]; }
float getLocalCov(uint l) { return localCoverage[l >> 2][l & 3]; }
float getLocalDelta(uint l, uint j) { uint a = l * 3u + (j >> 2); return localDelta[a][j & 3]; }

float3 l2ApplyFull(float3 c, float2 uv) {
    if (l2Enabled == 0u) return c;
    float3 wb = wbGain;
    float expG = exposureGain, con = contrast, bri = brightness;
    float hi = highlights, sh = shadows, bp = blackPoint, wp = whitePoint;
    float sat = saturation, vib = vibrance;

    if (localCount > 0u) {
        float d[11] = { 0,0,0,0,0,0,0,0,0,0,0 };
        uint n = min(localCount, 8u);
        [loop] for (uint l = 0u; l < n; ++l) {
            float cov = getLocalCov(l);
            if (cov <= 0.0f) continue;
            float m = 0.0f;
            if (l == 0u) m = texMasks[0].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 1u) m = texMasks[1].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 2u) m = texMasks[2].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 3u) m = texMasks[3].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 4u) m = texMasks[4].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 5u) m = texMasks[5].SampleLevel(samLinear, uv, 0.0f);
            else if (l == 6u) m = texMasks[6].SampleLevel(samLinear, uv, 0.0f);
            else m = texMasks[7].SampleLevel(samLinear, uv, 0.0f);
            float k = cov * m;
            if (k == 0.0f) continue;
            for (uint j = 0u; j < 11u; ++j) d[j] += k * getLocalDelta(l, j);
        }
        if (d[0] != 0.0f) expG = exp2(getLocalBase(0) + d[0]);
        if (d[1] != 0.0f) con = (getLocalBase(1) + d[1]) / 100.0f;
        if (d[2] != 0.0f) bri = (getLocalBase(2) + d[2]) / 100.0f;
        if (d[3] != 0.0f) hi = (getLocalBase(3) + d[3]) / 100.0f;
        if (d[4] != 0.0f) sh = (getLocalBase(4) + d[4]) / 100.0f;
        if (d[5] != 0.0f) bp = (getLocalBase(5) + d[5]) / 100.0f;
        if (d[6] != 0.0f) wp = (getLocalBase(6) + d[6]) / 100.0f;
        if (d[7] != 0.0f) sat = 1.0f + (getLocalBase(7) + d[7]) / 100.0f;
        if (d[8] != 0.0f) vib = (getLocalBase(8) + d[8]) / 100.0f;
        if (d[9] != 0.0f || d[10] != 0.0f) {
            float tt = (getLocalBase(9) + d[9]) / 100.0f;
            float gg = (getLocalBase(10) + d[10]) / 100.0f;
            wb = float3(1.0f + 0.18f * tt, 1.0f - 0.12f * gg, 1.0f - 0.18f * tt);
        }
    }

    c *= wb;
    if (expG != 1.0f) {
        c = pow(max(c, 0.0f), 2.2f) * expG;
        c = pow(c, 1.0f / 2.2f);
    }
    if (con != 0.0f) {
        float k = 1.0f + con * 1.2f;
        c = (c - midGrey) * k + midGrey;
    }
    if (bri != 0.0f) {
        c = pow(max(c, 0.0f), 1.0f / (1.0f + bri * 0.8f));
    }
    float l = l2TonePosition(l2Luma(c), midGrey);
    if (sh != 0.0f) {
        float w = (1.0f - l); w = w * w;
        c += sh * 0.25f * w * (1.0f - c);
    }
    if (hi != 0.0f) {
        float w = l * l;
        c += hi * 0.25f * w * (hi > 0.0f ? (1.0f - c) : c);
    }
    c = (c - bp) / max(1.0f - bp - wp, 0.05f);
    l = l2Luma(c);
    if (sat != 1.0f) c = l + (c - l) * sat;
    bool moved = false;
    if (vib != 0.0f) { c = l2Vibrance(c, vib); moved = true; }
    if (hslActive != 0u) { c = l2Hsl(c); moved = true; }
    if (mixerActive != 0u) { c = float3(dot(mixR.xyz, c), dot(mixG.xyz, c), dot(mixB.xyz, c)); moved = true; }
    if (moved) l = l2Luma(c);

    if (any(cbMaster != 0.0f) || any(cbShadows != 0.0f) || any(cbMidtones != 0.0f) ||
        any(cbHighlights != 0.0f) || any(cbLum != 0.0f)) {
        float ls = saturate(l2TonePosition(l, midGrey));
        float wS = (1.0f - ls) * (1.0f - ls);
        float wH = ls * ls;
        float wM = max(1.0f - wS - wH, 0.0f);
        c += cbMaster + cbShadows * wS + cbMidtones * wM + cbHighlights * wH;
        c *= 1.0f + cbLum.x + cbLum.y * wS + cbLum.z * wM + cbLum.w * wH;
    }

    if (curvesActive != 0u) {
        c = saturate(c);
        float ly = l2Luma(c);
        float ly2 = l2Curve(ly, 1u);
        c *= (ly > 1e-4f) ? (ly2 / ly) : 1.0f;
        c = saturate(c);
        c = float3(l2Curve(c.r, 0u), l2Curve(c.g, 0u), l2Curve(c.b, 0u));
        c = float3(l2Curve(c.r, 2u), l2Curve(c.g, 3u), l2Curve(c.b, 4u));
    }

    if (vignetteAmount != 0.0f) {
        float d = length((uv - 0.5f) * 2.0f);
        float fall = smoothstep(vignetteMidpoint * 1.2f, 1.5f, d);
        c *= 1.0f + vignetteAmount * fall * 0.9f;
    }

    if (lutEnabled != 0u && lutN >= 2u && lutIntensity > 0.0f) {
        float3 e = c;
        if (lutConvert != 0u) {
            float3 lin = float3(lutDecodeHelper(c.r, 0u), lutDecodeHelper(c.g, 0u), lutDecodeHelper(c.b, 0u));
            e = float3(
                lutEncodeHelper(dot(lutInR.xyz, lin), lutCurve),
                lutEncodeHelper(dot(lutInG.xyz, lin), lutCurve),
                lutEncodeHelper(dot(lutInB.xyz, lin), lutCurve)
            );
        }
        float3 k = clamp(e, lutDmin.xyz, lutDmax.xyz);
        float3 p = clamp((k - lutDmin.xyz) * lutScale.xyz, 0.0f, float(lutN - 1u));
        uint3 i0 = min(uint3(floor(p)), lutN - 2u);
        float3 f = p - float3(i0);
        uint3 i1 = i0 + 1u;
        float3 x00 = lerp(lutAtHelper(i0.x, i0.y, i0.z), lutAtHelper(i1.x, i0.y, i0.z), f.x);
        float3 x10 = lerp(lutAtHelper(i0.x, i1.y, i0.z), lutAtHelper(i1.x, i1.y, i0.z), f.x);
        float3 x01 = lerp(lutAtHelper(i0.x, i0.y, i1.z), lutAtHelper(i1.x, i0.y, i1.z), f.x);
        float3 x11 = lerp(lutAtHelper(i0.x, i1.y, i1.z), lutAtHelper(i1.x, i1.y, i1.z), f.x);
        float3 o = lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z) + (e - k);
        if (lutConvert != 0u) {
            float3 lin = float3(lutDecodeHelper(o.r, lutCurve), lutDecodeHelper(o.g, lutCurve), lutDecodeHelper(o.b, lutCurve));
            o = float3(
                lutEncodeHelper(dot(lutOutR.xyz, lin), 0u),
                lutEncodeHelper(dot(lutOutG.xyz, lin), 0u),
                lutEncodeHelper(dot(lutOutB.xyz, lin), 0u)
            );
        }
        c = lutIntensity >= 1.0f ? o : lerp(c, o, lutIntensity);
    }
    return c;
}

)HLSL";

static const char* kViewportHLSL_4 = R"HLSL(

float4 PSMain(VSOut inp) : SV_Target {
    if (hasDev < 0.5f) return bgColor;

    float2 boxMin = float2(0.0f, 0.0f);
    float2 boxSize = canvasSize;
    bool sideOrig = false;
    if (compareMode == 2) {
        if (inp.uv.x < 0.5f) {
            boxSize.x = canvasSize.x * 0.5f - 1.0f;
            sideOrig = true;
        } else {
            boxMin.x = canvasSize.x * 0.5f + 1.0f;
            boxSize.x = canvasSize.x * 0.5f - 1.0f;
        }
        if (abs(inp.uv.x * canvasSize.x - canvasSize.x * 0.5f) < 1.0f) {
            return float4(0.28f, 0.28f, 0.31f, 1.0f);
        }
    }

    float2 orientedSize = ((rotateSteps & 1) != 0) ? devSize.yx : devSize.xy;
    float2 croppedPx = orientedSize * float2(max(cropW, 0.001f), max(cropH, 0.001f));
    float fitScale = min(boxSize.x / max(croppedPx.x, 1.0f), boxSize.y / max(croppedPx.y, 1.0f));
    float effScale = (zoom <= 0.0f) ? fitScale : (fitScale * zoom);

    float2 dispSize = croppedPx * effScale;
    float2 boxCenter = boxMin + boxSize * 0.5f + float2(panX * dispSize.x, panY * dispSize.y);
    float2 localPx = inp.uv * canvasSize - boxCenter;
    float2 cropUV = localPx / dispSize + 0.5f;

    if (cropUV.x < 0.0f || cropUV.x > 1.0f || cropUV.y < 0.0f || cropUV.y > 1.0f) {
        return bgColor;
    }

    // Rule-of-thirds crop overlay
    if (showCropGrid != 0) {
        float2 pxToEdge = min(cropUV, 1.0f - cropUV) * dispSize;
        if (pxToEdge.x < 1.2f || pxToEdge.y < 1.2f) return float4(0.90f, 0.90f, 0.92f, 1.0f);
        float gx1 = abs(cropUV.x - 1.0f / 3.0f) * dispSize.x;
        float gx2 = abs(cropUV.x - 2.0f / 3.0f) * dispSize.x;
        float gy1 = abs(cropUV.y - 1.0f / 3.0f) * dispSize.y;
        float gy2 = abs(cropUV.y - 2.0f / 3.0f) * dispSize.y;
        if (gx1 < 0.7f || gx2 < 0.7f || gy1 < 0.7f || gy2 < 0.7f) {
            return float4(0.75f, 0.75f, 0.78f, 1.0f);
        }
    }

    if (compareMode == 1 && abs(inp.uv.x - splitPos) * canvasSize.x < 1.2f) {
        return float4(0.95f, 0.95f, 0.96f, 1.0f);
    }

    // Map cropUV -> normalized frame coordinates (straighten + rotate + flip)
    float2 u = float2(cropX + cropUV.x * cropW, cropY + cropUV.y * cropH);
    if (abs(straightenRad) > 1e-6f) {
        float2 p = (u - 0.5f) * orientedSize;
        float c = cos(-straightenRad), s = sin(-straightenRad);
        u = float2(c * p.x - s * p.y, s * p.x + c * p.y) / orientedSize + 0.5f;
    }
    if (flipH != 0) u.x = 1.0f - u.x;
    if (flipV != 0) u.y = 1.0f - u.y;
    int rot = ((rotateSteps % 4) + 4) % 4;
    if (rot == 1) u = float2(u.y, 1.0f - u.x);
    else if (rot == 2) u = float2(1.0f - u.x, 1.0f - u.y);
    else if (rot == 3) u = float2(1.0f - u.y, u.x);

    if (u.x < 0.0f || u.x > 1.0f || u.y < 0.0f || u.y > 1.0f) {
        return bgColor;
    }

    bool showOrig = (compareMode == 3) ||
                    (compareMode == 1 && inp.uv.x < splitPos) ||
                    (compareMode == 2 && sideOrig);

    float3 srgb;
    if (showOrig) {
        if (hasOrig > 0.5f) {
            srgb = texOrig.SampleLevel(samLinear, u, 0.0f).rgb;
        } else {
            float3 p3 = texDev.SampleLevel(samLinear, u, 0.0f).rgb;
            srgb = outputToSrgb(p3);
        }
    } else {
        float3 p3 = texDev.SampleLevel(samLinear, u, 0.0f).rgb;
        p3 = saturate(l2ApplyFull(p3, u));
        srgb = outputToSrgb(p3);
    }

    if (maskOverlay != 0 && !showOrig && localCount > 0u) {
        int idx = maskOverlayIdx >= 0 ? maskOverlayIdx : 0;
        float m = 0.0f;
        if (idx == 0) m = texMasks[0].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 1) m = texMasks[1].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 2) m = texMasks[2].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 3) m = texMasks[3].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 4) m = texMasks[4].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 5) m = texMasks[5].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 6) m = texMasks[6].SampleLevel(samLinear, u, 0.0f);
        else if (idx == 7) m = texMasks[7].SampleLevel(samLinear, u, 0.0f);
        srgb = lerp(srgb, float3(0.88f, 0.14f, 0.14f), saturate(m) * 0.48f);
    }

    return float4(saturate(srgb), 1.0f);
}
)HLSL";

}  // namespace

struct spkwin_viewport {
    spkwin_engine* engine = nullptr;
    HWND hwnd = nullptr;
    int32_t width = 1;
    int32_t height = 1;

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> swapchain;
    ComPtr<ID3D11RenderTargetView> backbufferRtv;

    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11Buffer> cb;
    ComPtr<ID3D11SamplerState> sampler;

    ComPtr<ID3D11Texture2D> texDev;
    ComPtr<ID3D11ShaderResourceView> srvDev;
    ComPtr<ID3D11Texture2D> texOrig;
    ComPtr<ID3D11ShaderResourceView> srvOrig;
    ComPtr<ID3D11Buffer> bufCurve;
    ComPtr<ID3D11ShaderResourceView> srvCurve;
    ComPtr<ID3D11Buffer> bufLut;
    ComPtr<ID3D11ShaderResourceView> srvLut;
    ComPtr<ID3D11Buffer> bufCmax;
    ComPtr<ID3D11ShaderResourceView> srvCmax;
    ComPtr<ID3D11Texture2D> texMasks[8];
    ComPtr<ID3D11ShaderResourceView> srvMasks[8];
    ComPtr<ID3D11Texture2D> dummyMaskTex;
    ComPtr<ID3D11ShaderResourceView> dummyMaskSrv;

    uint32_t devW = 0, devH = 0;
    uint32_t origW = 0, origH = 0;
    uint32_t localCount = 0;
    int32_t activeOverlayIdx = 0;
    float localCoverage[8]{};
    float localDelta[8][11]{};
    std::vector<float> lutStorage;
    spkwin_layer2_params layer2{};
    spkwin_view_state view{};
    std::shared_ptr<const spkwin_engine::CachedTransform> p3ToSrgb;
};

namespace {

void register_wnd_class() {
    static bool registered = false;
    if (registered) return;
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"SpektraLabD3DViewport";
    wc.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512));
    RegisterClassExW(&wc);
    registered = true;
}

bool create_float_buffer_srv(ID3D11Device* dev, const float* data, UINT count,
                             ComPtr<ID3D11Buffer>& buf, ComPtr<ID3D11ShaderResourceView>& srv) {
    D3D11_BUFFER_DESC bd{};
    bd.ByteWidth = std::max<UINT>(4u, count * sizeof(float));
    bd.Usage = D3D11_USAGE_DEFAULT;
    bd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    std::vector<float> zero;
    if (!data || count == 0) zero.resize(std::max<UINT>(1, count));
    D3D11_SUBRESOURCE_DATA init{};
    init.pSysMem = (data && count > 0) ? data : zero.data();
    if (FAILED(dev->CreateBuffer(&bd, &init, buf.put()))) return false;

    D3D11_SHADER_RESOURCE_VIEW_DESC sd{};
    sd.Format = DXGI_FORMAT_R32_FLOAT;
    sd.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
    sd.Buffer.FirstElement = 0;
    sd.Buffer.NumElements = std::max<UINT>(1u, count);
    return SUCCEEDED(dev->CreateShaderResourceView(buf.ptr, &sd, srv.put()));
}

void update_backbuffer(spkwin_viewport* vp) {
    if (!vp->swapchain) return;
    vp->backbufferRtv.reset();
    ComPtr<ID3D11Texture2D> bb;
    if (SUCCEEDED(vp->swapchain->GetBuffer(0, IID_PPV_ARGS(bb.put())))) {
        vp->device->CreateRenderTargetView(bb.ptr, nullptr, vp->backbufferRtv.put());
    }
}

void fill_cb(spkwin_viewport* vp, int32_t rw, int32_t rh, ViewportCB& cb) {
    std::memset(&cb, 0, sizeof(cb));
    cb.canvasSize[0] = float(std::max(1, rw));
    cb.canvasSize[1] = float(std::max(1, rh));
    cb.devSize[0] = float(std::max(1u, vp->devW));
    cb.devSize[1] = float(std::max(1u, vp->devH));
    cb.origSize[0] = float(std::max(1u, vp->origW));
    cb.origSize[1] = float(std::max(1u, vp->origH));
    cb.hasOrig = vp->srvOrig ? 1.0f : 0.0f;
    cb.hasDev = vp->srvDev ? 1.0f : 0.0f;

    cb.zoom = vp->view.zoom;
    cb.panX = vp->view.pan_x;
    cb.panY = vp->view.pan_y;
    cb.straightenRad = vp->view.straighten_deg * (kPi / 180.0f);
    cb.cropX = vp->view.crop_x;
    cb.cropY = vp->view.crop_y;
    cb.cropW = vp->view.crop_w > 0.0f ? vp->view.crop_w : 1.0f;
    cb.cropH = vp->view.crop_h > 0.0f ? vp->view.crop_h : 1.0f;
    cb.rotateSteps = vp->view.rotate_steps;
    cb.flipH = vp->view.flip_h;
    cb.flipV = vp->view.flip_v;
    cb.compareMode = vp->view.compare_mode;
    cb.splitPos = vp->view.split_pos;
    cb.showCropGrid = vp->view.show_crop_grid;
    cb.maskOverlay = vp->view.mask_overlay;
    cb.maskOverlayIdx = vp->activeOverlayIdx;
    cb.bgColor[0] = vp->view.bg_r;
    cb.bgColor[1] = vp->view.bg_g;
    cb.bgColor[2] = vp->view.bg_b;
    cb.bgColor[3] = 1.0f;

    const auto& p = vp->layer2;
    const float t = p.temperature / 100.0f, g = p.tint / 100.0f;
    cb.wbGain[0] = 1.0f + 0.18f * t;
    cb.wbGain[1] = 1.0f - 0.12f * g;
    cb.wbGain[2] = 1.0f - 0.18f * t;
    cb.exposureGain = std::exp2(p.exposure);
    cb.contrast = p.contrast / 100.0f;
    cb.brightness = p.brightness / 100.0f;
    cb.highlights = p.highlights / 100.0f;
    cb.shadows = p.shadows / 100.0f;
    cb.blackPoint = -p.blacks / 100.0f;
    cb.whitePoint = p.whites / 100.0f;
    cb.saturation = 1.0f + p.saturation / 100.0f;
    cb.vibrance = p.vibrance / 100.0f;
    cb.vignetteAmount = p.vignette_amount / 100.0f;
    cb.vignetteMidpoint = p.vignette_midpoint / 100.0f;
    cb.midGrey = 0.4614f;
    cb.l2Enabled = p.enabled ? 1u : 0u;
    cb.curvesActive = p.curves_active ? 1u : 0u;
    cb.hslActive = p.hsl_active ? 1u : 0u;
    cb.mixerActive = p.mixer_active ? 1u : 0u;
    cb.localCount = vp->localCount;

    auto set_zone = [](float dst[3], const float z[4]) {
        const float h = z[0] * kPi / 180.0f, s = z[1] * 0.25f;
        dst[0] = std::cos(h) * s;
        dst[1] = std::cos(h - 2.0f * kPi / 3.0f) * s;
        dst[2] = std::cos(h + 2.0f * kPi / 3.0f) * s;
    };
    set_zone(cb.cbMaster, p.cb_master);
    set_zone(cb.cbShadows, p.cb_shadows);
    set_zone(cb.cbMidtones, p.cb_midtones);
    set_zone(cb.cbHighlights, p.cb_highlights);
    cb.cbLum[0] = p.cb_master[2] * 0.25f;
    cb.cbLum[1] = p.cb_shadows[2] * 0.25f;
    cb.cbLum[2] = p.cb_midtones[2] * 0.25f;
    cb.cbLum[3] = p.cb_highlights[2] * 0.25f;

    const float hk = (30.0f * kPi / 180.0f) / 100.0f;
    for (int i = 0; i < 4; ++i) {
        cb.hslHue0[i] = p.hsl_hue[i] * hk;
        cb.hslHue1[i] = p.hsl_hue[i + 4] * hk;
        cb.hslSat0[i] = p.hsl_sat[i] * 0.01f;
        cb.hslSat1[i] = p.hsl_sat[i + 4] * 0.01f;
        cb.hslLum0[i] = p.hsl_lum[i] * 0.01f;
        cb.hslLum1[i] = p.hsl_lum[i + 4] * 0.01f;
    }
    for (int i = 0; i < 3; ++i) {
        cb.mixR[i] = p.mix_r[i];
        cb.mixG[i] = p.mix_g[i];
        cb.mixB[i] = p.mix_b[i];
    }

    cb.localBase[0] = p.exposure;
    cb.localBase[1] = p.contrast;
    cb.localBase[2] = p.brightness;
    cb.localBase[3] = p.highlights;
    cb.localBase[4] = p.shadows;
    cb.localBase[5] = -p.blacks;
    cb.localBase[6] = p.whites;
    cb.localBase[7] = p.saturation;
    cb.localBase[8] = p.vibrance;
    cb.localBase[9] = p.temperature;
    cb.localBase[10] = p.tint;
    for (uint32_t l = 0; l < 8; ++l) {
        cb.localCoverage[l] = vp->localCoverage[l];
        for (int j = 0; j < 11; ++j) cb.localDelta[l * 12 + j] = vp->localDelta[l][j];
    }

    cb.lutEnabled = (p.lut_enabled && p.lut_size >= 2 && !vp->lutStorage.empty()) ? 1u : 0u;
    cb.lutN = p.lut_size;
    cb.lutIntensity = p.lut_intensity;
    for (int i = 0; i < 3; ++i) {
        cb.lutDmin[i] = p.lut_dmin[i];
        cb.lutDmax[i] = p.lut_dmax[i];
        cb.lutScale[i] = float(std::max(1u, p.lut_size - 1u)) / std::max(p.lut_dmax[i] - p.lut_dmin[i], 1e-6f);
    }
    if (p.lut_encoding != 0) {
        // Compute Display P3 <-> Rec.709 / sRGB conversion rows matching Layer2LUT.swift
        auto to_xyz = [](double rx, double ry, double gx, double gy, double bx, double by) {
            auto xyz = [](double x, double y) -> std::array<double, 3> { return {x / y, 1.0, (1.0 - x - y) / y}; };
            const auto r = xyz(rx, ry), g = xyz(gx, gy), b = xyz(bx, by), w = xyz(0.3127, 0.3290);
            std::array<double, 9> m{r[0], g[0], b[0], r[1], g[1], b[1], r[2], g[2], b[2]};
            auto inv = [](const std::array<double, 9>& a) {
                const double c00 = a[4] * a[8] - a[5] * a[7];
                const double c01 = -(a[3] * a[8] - a[5] * a[6]);
                const double c02 = a[3] * a[7] - a[4] * a[6];
                const double id = 1.0 / (a[0] * c00 + a[1] * c01 + a[2] * c02);
                return std::array<double, 9>{
                    c00 * id, -(a[1] * a[8] - a[2] * a[7]) * id, (a[1] * a[5] - a[2] * a[4]) * id,
                    c01 * id, (a[0] * a[8] - a[2] * a[6]) * id, -(a[0] * a[5] - a[2] * a[3]) * id,
                    c02 * id, -(a[0] * a[7] - a[1] * a[6]) * id, (a[0] * a[4] - a[1] * a[3]) * id
                };
            };
            const auto im = inv(m);
            const double sx = im[0] * w[0] + im[1] * w[1] + im[2] * w[2];
            const double sy = im[3] * w[0] + im[4] * w[1] + im[5] * w[2];
            const double sz = im[6] * w[0] + im[7] * w[1] + im[8] * w[2];
            return std::array<double, 9>{m[0] * sx, m[1] * sy, m[2] * sz, m[3] * sx, m[4] * sy, m[5] * sz, m[6] * sx, m[7] * sy, m[8] * sz};
        };
        auto inv9 = [](const std::array<double, 9>& a) {
            const double c00 = a[4] * a[8] - a[5] * a[7];
            const double c01 = -(a[3] * a[8] - a[5] * a[6]);
            const double c02 = a[3] * a[7] - a[4] * a[6];
            const double id = 1.0 / (a[0] * c00 + a[1] * c01 + a[2] * c02);
            return std::array<double, 9>{
                c00 * id, -(a[1] * a[8] - a[2] * a[7]) * id, (a[1] * a[5] - a[2] * a[4]) * id,
                c01 * id, (a[0] * a[8] - a[2] * a[6]) * id, -(a[0] * a[5] - a[2] * a[3]) * id,
                c02 * id, -(a[0] * a[7] - a[1] * a[6]) * id, (a[0] * a[4] - a[1] * a[3]) * id
            };
        };
        auto mul9 = [](const std::array<double, 9>& a, const std::array<double, 9>& b) {
            std::array<double, 9> o{};
            for (int r = 0; r < 3; ++r)
                for (int c = 0; c < 3; ++c)
                    o[r * 3 + c] = a[r * 3] * b[c] + a[r * 3 + 1] * b[3 + c] + a[r * 3 + 2] * b[6 + c];
            return o;
        };
        const auto p3m = to_xyz(0.680, 0.320, 0.265, 0.690, 0.150, 0.060);
        const auto srgbm = to_xyz(0.640, 0.330, 0.300, 0.600, 0.150, 0.060);
        const auto into = mul9(inv9(srgbm), p3m);
        const auto back = mul9(inv9(p3m), srgbm);
        cb.lutConvert = 1u;
        cb.lutCurve = (p.lut_encoding == 2u) ? 1u : 0u;
        for (int i = 0; i < 3; ++i) {
            cb.lutInR[i] = float(into[i]); cb.lutInG[i] = float(into[3 + i]); cb.lutInB[i] = float(into[6 + i]);
            cb.lutOutR[i] = float(back[i]); cb.lutOutG[i] = float(back[3 + i]); cb.lutOutB[i] = float(back[6 + i]);
        }
    }

    if (vp->p3ToSrgb) {
        const auto& xf = *vp->p3ToSrgb;
        cb.xfSrcMode = xf.src_mode;
        cb.xfDstMode = xf.dst_mode;
        cb.xfIdentity = xf.xform.identity() ? 1u : 0u;
        for (int i = 0; i < 3; ++i) {
            cb.xfMatRow0[i] = xf.matrix[i];
            cb.xfMatRow1[i] = xf.matrix[3 + i];
            cb.xfMatRow2[i] = xf.matrix[6 + i];
            cb.xfM2XRow0[i] = xf.m2x[i];
            cb.xfM2XRow1[i] = xf.m2x[3 + i];
            cb.xfM2XRow2[i] = xf.m2x[6 + i];
            cb.xfM2RRow0[i] = xf.m2r[i];
            cb.xfM2RRow1[i] = xf.m2r[3 + i];
            cb.xfM2RRow2[i] = xf.m2r[6 + i];
        }
        for (int i = 0; i < 22; ++i) cb.xfK[i] = xf.k[i];
        cb.xfCam16Active = xf.cam16 ? 1u : 0u;
        cb.xfLightnessActive = xf.lightness ? 1u : 0u;
        cb.xfNl = xf.nl;
        cb.xfNh = xf.nh;
    } else {
        cb.xfIdentity = 1u;
    }
}

bool render_into_rtv(spkwin_viewport* vp, ID3D11RenderTargetView* rtv, int32_t rw, int32_t rh) {
    if (!rtv || rw <= 0 || rh <= 0) return false;
    ViewportCB host_cb{};
    fill_cb(vp, rw, rh, host_cb);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    if (FAILED(vp->context->Map(vp->cb.ptr, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped))) return false;
    std::memcpy(mapped.pData, &host_cb, sizeof(host_cb));
    vp->context->Unmap(vp->cb.ptr, 0);

    D3D11_VIEWPORT dv{};
    dv.Width = float(rw);
    dv.Height = float(rh);
    dv.MaxDepth = 1.0f;

    ID3D11RenderTargetView* rtvs[1] = {rtv};
    vp->context->OMSetRenderTargets(1, rtvs, nullptr);
    vp->context->RSSetViewports(1, &dv);
    vp->context->IASetInputLayout(nullptr);
    vp->context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    vp->context->VSSetShader(vp->vs.ptr, nullptr, 0);
    vp->context->PSSetShader(vp->ps.ptr, nullptr, 0);
    ID3D11Buffer* cbs[1] = {vp->cb.ptr};
    vp->context->PSSetConstantBuffers(0, 1, cbs);
    ID3D11SamplerState* sams[1] = {vp->sampler.ptr};
    vp->context->PSSetSamplers(0, 1, sams);

    ID3D11ShaderResourceView* srvs[13]{};
    srvs[0] = vp->srvDev ? vp->srvDev.ptr : vp->dummyMaskSrv.ptr;
    srvs[1] = vp->srvOrig ? vp->srvOrig.ptr : vp->dummyMaskSrv.ptr;
    srvs[2] = vp->srvCurve.ptr;
    srvs[3] = vp->srvLut.ptr;
    srvs[4] = vp->srvCmax.ptr;
    for (int i = 0; i < 8; ++i) srvs[5 + i] = vp->srvMasks[i] ? vp->srvMasks[i].ptr : vp->dummyMaskSrv.ptr;
    vp->context->PSSetShaderResources(0, 13, srvs);
    vp->context->Draw(3, 0);
    return true;
}

}  // namespace

extern "C" {

SPKWIN_API spkwin_viewport* spkwin_viewport_create(HWND parent_hwnd, spkwin_engine* engine,
                                                   int32_t width, int32_t height,
                                                   char** out_error) noexcept {
    try {
        if (!engine) {
            spkwin::set_err(out_error, "engine is null");
            return nullptr;
        }
        std::unique_ptr<spkwin_viewport, decltype(&spkwin_viewport_destroy)> owner(
            new spkwin_viewport(), &spkwin_viewport_destroy);
        auto* vp = owner.get();
        auto fail = [&](const char* message) {
            spkwin::set_err(out_error, message);
            return static_cast<spkwin_viewport*>(nullptr);
        };
        vp->engine = engine;
        vp->width = std::max(1, width);
        vp->height = std::max(1, height);
        spkwin_layer2_default_params(&vp->layer2);
        spkwin_view_default_state(&vp->view);

        register_wnd_class();
        if (parent_hwnd) {
            vp->hwnd = CreateWindowExW(
                0, L"SpektraLabD3DViewport", L"",
                WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                0, 0, vp->width, vp->height,
                parent_hwnd, nullptr, GetModuleHandleW(nullptr), nullptr);
            if (!vp->hwnd) {
                spkwin::set_err(out_error, "CreateWindowExW failed for D3D11 viewport");
                return nullptr;
            }
        }

        UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;
        D3D_FEATURE_LEVEL flOut{};
        const D3D_FEATURE_LEVEL fls[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
        HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, flags,
                                       fls, 2, D3D11_SDK_VERSION,
                                       vp->device.put(), &flOut, vp->context.put());
        if (FAILED(hr)) {
            hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, flags,
                                   fls, 2, D3D11_SDK_VERSION,
                                   vp->device.put(), &flOut, vp->context.put());
        }
        if (FAILED(hr)) {
            spkwin::set_err(out_error, "D3D11CreateDevice failed (hardware and WARP)");
            return nullptr;
        }

        if (vp->hwnd) {
            ComPtr<IDXGIDevice> dxgiDev;
            ComPtr<IDXGIAdapter> adapter;
            ComPtr<IDXGIFactory2> factory;
            if (SUCCEEDED(vp->device->QueryInterface(IID_PPV_ARGS(dxgiDev.put()))) &&
                SUCCEEDED(dxgiDev->GetAdapter(adapter.put())) &&
                SUCCEEDED(adapter->GetParent(IID_PPV_ARGS(factory.put())))) {
                DXGI_SWAP_CHAIN_DESC1 sd{};
                sd.Width = UINT(vp->width);
                sd.Height = UINT(vp->height);
                sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
                sd.SampleDesc.Count = 1;
                sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
                sd.BufferCount = 2;
                sd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
                if (SUCCEEDED(factory->CreateSwapChainForHwnd(vp->device.ptr, vp->hwnd, &sd, nullptr, nullptr, vp->swapchain.put()))) {
                    update_backbuffer(vp);
                }
            }
            if (!vp->swapchain || !vp->backbufferRtv)
                return fail("D3D11 swap chain or backbuffer could not be created");
        }

        ComPtr<ID3DBlob> vsBlob, psBlob, errBlob;
        const std::string hlsl = std::string(kViewportHLSL_1) + kViewportHLSL_2 + kViewportHLSL_3 + kViewportHLSL_4;
        const UINT compileFlags = D3DCOMPILE_IEEE_STRICTNESS | D3DCOMPILE_OPTIMIZATION_LEVEL2;
        hr = D3DCompile(hlsl.data(), hlsl.size(), "viewport.hlsl", nullptr, nullptr,
                        "VSMain", "vs_5_0", compileFlags, 0, vsBlob.put(), errBlob.put());
        if (FAILED(hr)) {
            std::string msg = "VS compile failed";
            if (errBlob) msg.assign(static_cast<const char*>(errBlob->GetBufferPointer()), errBlob->GetBufferSize());
            spkwin::set_err(out_error, msg);
            return nullptr;
        }
        errBlob.reset();
        hr = D3DCompile(hlsl.data(), hlsl.size(), "viewport.hlsl", nullptr, nullptr,
                        "PSMain", "ps_5_0", compileFlags, 0, psBlob.put(), errBlob.put());
        if (FAILED(hr)) {
            std::string msg = "PS compile failed";
            if (errBlob) msg.assign(static_cast<const char*>(errBlob->GetBufferPointer()), errBlob->GetBufferSize());
            spkwin::set_err(out_error, msg);
            return nullptr;
        }
        if (FAILED(vp->device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, vp->vs.put())) ||
            FAILED(vp->device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, vp->ps.put())))
            return fail("D3D11 viewport shader creation failed");

        D3D11_BUFFER_DESC cbd{};
        cbd.ByteWidth = UINT((sizeof(ViewportCB) + 15) & ~size_t(15));
        cbd.Usage = D3D11_USAGE_DYNAMIC;
        cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        cbd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
        if (FAILED(vp->device->CreateBuffer(&cbd, nullptr, vp->cb.put())))
            return fail("D3D11 viewport constant buffer creation failed");

        D3D11_SAMPLER_DESC samp{};
        samp.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        samp.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
        samp.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
        samp.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        samp.MaxLOD = D3D11_FLOAT32_MAX;
        if (FAILED(vp->device->CreateSamplerState(&samp, vp->sampler.put())))
            return fail("D3D11 viewport sampler creation failed");

        // Dummy 1x1 mask & default buffers
        uint16_t dummy4[4] = {0, 0, 0, 65535};
        D3D11_TEXTURE2D_DESC td{};
        td.Width = 1; td.Height = 1; td.MipLevels = 1; td.ArraySize = 1;
        td.Format = DXGI_FORMAT_R16G16B16A16_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA init{dummy4, 8, 0};
        if (SUCCEEDED(vp->device->CreateTexture2D(&td, &init, vp->dummyMaskTex.put()))) {
            vp->device->CreateShaderResourceView(vp->dummyMaskTex.ptr, nullptr, vp->dummyMaskSrv.put());
        }

        std::string xfErr;
        vp->p3ToSrgb = spkwin::get_transform(engine, "Display P3", "sRGB", xfErr);
        if (!vp->p3ToSrgb) {
            spkwin::set_err(out_error, xfErr);
            return nullptr;
        }
        const auto& transform = *vp->p3ToSrgb;
        const UINT cmax_count = transform.cmax ? transform.nl * transform.nh : 0;
        if (!vp->dummyMaskSrv ||
            !create_float_buffer_srv(vp->device.ptr, transform.cmax, cmax_count, vp->bufCmax, vp->srvCmax) ||
            !create_float_buffer_srv(vp->device.ptr, vp->layer2.curves, 5 * 256, vp->bufCurve, vp->srvCurve) ||
            !create_float_buffer_srv(vp->device.ptr, nullptr, 12, vp->bufLut, vp->srvLut))
            return fail("D3D11 viewport resource creation failed");
        return owner.release();
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return nullptr;
    } catch (...) {
        return nullptr;
    }
}

SPKWIN_API void spkwin_viewport_destroy(spkwin_viewport* vp) noexcept {
    if (!vp) return;
    if (vp->hwnd) DestroyWindow(vp->hwnd);
    delete vp;
}

SPKWIN_API HWND spkwin_viewport_hwnd(const spkwin_viewport* vp) noexcept {
    return vp ? vp->hwnd : nullptr;
}

SPKWIN_API spkwin_status spkwin_viewport_resize(spkwin_viewport* vp, int32_t width, int32_t height) noexcept {
    if (!vp) return SPKWIN_ERR_USER;
    vp->width = std::max(1, width);
    vp->height = std::max(1, height);
    if (vp->hwnd) SetWindowPos(vp->hwnd, nullptr, 0, 0, vp->width, vp->height, SWP_NOZORDER | SWP_NOACTIVATE);
    if (vp->swapchain) {
        vp->context->OMSetRenderTargets(0, nullptr, nullptr);
        vp->backbufferRtv.reset();
        if (FAILED(vp->swapchain->ResizeBuffers(0, UINT(vp->width), UINT(vp->height), DXGI_FORMAT_UNKNOWN, 0)))
            return SPKWIN_ERR_GPU;
        update_backbuffer(vp);
        if (!vp->backbufferRtv) return SPKWIN_ERR_GPU;
    }
    return SPKWIN_OK;
}

SPKWIN_API spkwin_status spkwin_viewport_set_source(spkwin_viewport* vp,
                                                    spkwin_rgba16_frame* developed_prophoto,
                                                    const spkwin_rgba16_frame* original_srgb_opt,
                                                    const spkwin_local_layer* local_layers,
                                                    uint32_t local_count,
                                                    int32_t active_overlay_layer_idx,
                                                    char** out_error) noexcept {
    try {
        if (!vp || !vp->engine) return SPKWIN_ERR_USER;
        vp->activeOverlayIdx = active_overlay_layer_idx;
        if (developed_prophoto) {
            std::string err;
            if (!spkwin::ensure_display_p3(vp->engine, developed_prophoto, err)) {
                spkwin::set_err(out_error, err);
                return SPKWIN_ERR_ENGINE;
            }
            vp->devW = developed_prophoto->width;
            vp->devH = developed_prophoto->height;
            D3D11_TEXTURE2D_DESC td{};
            td.Width = vp->devW; td.Height = vp->devH; td.MipLevels = 1; td.ArraySize = 1;
            td.Format = DXGI_FORMAT_R16G16B16A16_UNORM;
            td.SampleDesc.Count = 1;
            td.Usage = D3D11_USAGE_DEFAULT;
            td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            D3D11_SUBRESOURCE_DATA init{developed_prophoto->p3_rgba16.data(), vp->devW * 8u, 0};
            vp->texDev.reset();
            vp->srvDev.reset();
            if (FAILED(vp->device->CreateTexture2D(&td, &init, vp->texDev.put())) ||
                FAILED(vp->device->CreateShaderResourceView(vp->texDev.ptr, nullptr, vp->srvDev.put()))) {
                spkwin::set_err(out_error, "D3D11 failed uploading developed texture");
                return SPKWIN_ERR_GPU;
            }
        } else {
            vp->texDev.reset();
            vp->srvDev.reset();
            vp->devW = vp->devH = 0;
        }

        if (original_srgb_opt && !original_srgb_opt->rgba16.empty()) {
            vp->origW = original_srgb_opt->width;
            vp->origH = original_srgb_opt->height;
            D3D11_TEXTURE2D_DESC td{};
            td.Width = vp->origW; td.Height = vp->origH; td.MipLevels = 1; td.ArraySize = 1;
            td.Format = DXGI_FORMAT_R16G16B16A16_UNORM;
            td.SampleDesc.Count = 1;
            td.Usage = D3D11_USAGE_DEFAULT;
            td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            D3D11_SUBRESOURCE_DATA init{original_srgb_opt->rgba16.data(), vp->origW * 8u, 0};
            vp->texOrig.reset();
            vp->srvOrig.reset();
            if (SUCCEEDED(vp->device->CreateTexture2D(&td, &init, vp->texOrig.put()))) {
                vp->device->CreateShaderResourceView(vp->texOrig.ptr, nullptr, vp->srvOrig.put());
            }
        } else {
            vp->texOrig.reset();
            vp->srvOrig.reset();
            vp->origW = vp->origH = 0;
        }

        vp->localCount = local_layers ? std::min(local_count, 8u) : 0u;
        for (uint32_t l = 0; l < 8; ++l) {
            vp->texMasks[l].reset();
            vp->srvMasks[l].reset();
            vp->localCoverage[l] = 0.0f;
            std::memset(vp->localDelta[l], 0, sizeof(vp->localDelta[l]));
            if (l < vp->localCount && local_layers[l].enabled && local_layers[l].mask_u16 &&
                local_layers[l].width > 0 && local_layers[l].height > 0) {
                vp->localCoverage[l] = local_layers[l].coverage;
                std::memcpy(vp->localDelta[l], local_layers[l].delta, sizeof(vp->localDelta[l]));
                D3D11_TEXTURE2D_DESC md{};
                md.Width = local_layers[l].width; md.Height = local_layers[l].height;
                md.MipLevels = 1; md.ArraySize = 1;
                md.Format = DXGI_FORMAT_R16_UNORM;
                md.SampleDesc.Count = 1;
                md.Usage = D3D11_USAGE_DEFAULT;
                md.BindFlags = D3D11_BIND_SHADER_RESOURCE;
                D3D11_SUBRESOURCE_DATA minit{local_layers[l].mask_u16, local_layers[l].width * 2u, 0};
                if (FAILED(vp->device->CreateTexture2D(&md, &minit, vp->texMasks[l].put())) ||
                    FAILED(vp->device->CreateShaderResourceView(vp->texMasks[l].ptr, nullptr, vp->srvMasks[l].put()))) {
                    spkwin::set_err(out_error, "D3D11 local mask upload failed");
                    return SPKWIN_ERR_GPU;
                }
            }
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_viewport_set_layer2(spkwin_viewport* vp,
                                                    const spkwin_layer2_params* layer2,
                                                    char** out_error) noexcept {
    try {
        if (!vp || !layer2) return SPKWIN_ERR_USER;
        vp->layer2 = *layer2;
        if (!create_float_buffer_srv(vp->device.ptr, vp->layer2.curves, 5 * 256, vp->bufCurve, vp->srvCurve)) {
            spkwin::set_err(out_error, "D3D11 curve upload failed");
            return SPKWIN_ERR_GPU;
        }
        bool lut_uploaded;
        if (layer2->lut_enabled && layer2->lut_table && layer2->lut_size >= 2) {
            const size_t n = size_t(layer2->lut_size) * layer2->lut_size * layer2->lut_size * 3u;
            vp->lutStorage.assign(layer2->lut_table, layer2->lut_table + n);
            vp->layer2.lut_table = vp->lutStorage.data();
            lut_uploaded = create_float_buffer_srv(vp->device.ptr, vp->lutStorage.data(), UINT(n), vp->bufLut, vp->srvLut);
        } else {
            vp->lutStorage.clear();
            vp->layer2.lut_table = nullptr;
            lut_uploaded = create_float_buffer_srv(vp->device.ptr, nullptr, 12, vp->bufLut, vp->srvLut);
        }
        if (!lut_uploaded) {
            spkwin::set_err(out_error, "D3D11 LUT upload failed");
            return SPKWIN_ERR_GPU;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_viewport_set_view_state(spkwin_viewport* vp,
                                                        const spkwin_view_state* state) noexcept {
    if (!vp || !state) return SPKWIN_ERR_USER;
    vp->view = *state;
    return SPKWIN_OK;
}

SPKWIN_API spkwin_status spkwin_viewport_render(spkwin_viewport* vp, char** out_error) noexcept {
    try {
        if (!vp) return SPKWIN_ERR_USER;
        if (!vp->hwnd) return SPKWIN_OK;
        if (!vp->swapchain || !vp->backbufferRtv) {
            spkwin::set_err(out_error, "D3D11 viewport backbuffer is unavailable");
            return SPKWIN_ERR_GPU;
        }
        if (!render_into_rtv(vp, vp->backbufferRtv.ptr, vp->width, vp->height)) {
            spkwin::set_err(out_error, "D3D11 viewport draw failed");
            return SPKWIN_ERR_GPU;
        }
        if (FAILED(vp->swapchain->Present(1, 0))) {
            spkwin::set_err(out_error, "D3D11 Present failed");
            return SPKWIN_ERR_GPU;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_viewport_readback_rgba8(spkwin_viewport* vp, int32_t width, int32_t height,
                                                        uint8_t** out_rgba8, char** out_error) noexcept {
    try {
        if (!vp || width <= 0 || height <= 0 || !out_rgba8) return SPKWIN_ERR_USER;
        *out_rgba8 = nullptr;

        D3D11_TEXTURE2D_DESC td{};
        td.Width = UINT(width);
        td.Height = UINT(height);
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = D3D11_BIND_RENDER_TARGET;

        ComPtr<ID3D11Texture2D> rtTex, stageTex;
        ComPtr<ID3D11RenderTargetView> rtv;
        if (FAILED(vp->device->CreateTexture2D(&td, nullptr, rtTex.put())) ||
            FAILED(vp->device->CreateRenderTargetView(rtTex.ptr, nullptr, rtv.put()))) {
            spkwin::set_err(out_error, "D3D11 readback RT creation failed");
            return SPKWIN_ERR_GPU;
        }

        if (!render_into_rtv(vp, rtv.ptr, width, height)) {
            spkwin::set_err(out_error, "D3D11 readback draw failed");
            return SPKWIN_ERR_GPU;
        }

        td.Usage = D3D11_USAGE_STAGING;
        td.BindFlags = 0;
        td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(vp->device->CreateTexture2D(&td, nullptr, stageTex.put()))) {
            spkwin::set_err(out_error, "D3D11 readback staging creation failed");
            return SPKWIN_ERR_GPU;
        }
        vp->context->CopyResource(stageTex.ptr, rtTex.ptr);

        D3D11_MAPPED_SUBRESOURCE mapped{};
        if (FAILED(vp->context->Map(stageTex.ptr, 0, D3D11_MAP_READ, 0, &mapped))) {
            spkwin::set_err(out_error, "D3D11 readback map failed");
            return SPKWIN_ERR_GPU;
        }
        const size_t bytes = size_t(width) * height * 4u;
        uint8_t* dst = static_cast<uint8_t*>(std::malloc(bytes));
        if (!dst) {
            vp->context->Unmap(stageTex.ptr, 0);
            return SPKWIN_ERR_INTERNAL;
        }
        const uint8_t* src = static_cast<const uint8_t*>(mapped.pData);
        for (int32_t y = 0; y < height; ++y) {
            std::memcpy(dst + size_t(y) * width * 4u, src + size_t(y) * mapped.RowPitch, size_t(width) * 4u);
        }
        vp->context->Unmap(stageTex.ptr, 0);
        *out_rgba8 = dst;
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

}  // extern "C"
