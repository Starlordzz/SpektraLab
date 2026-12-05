#include "internal.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <exception>
#include <thread>
#include <vector>

#include "platform.hpp"

namespace {

constexpr float kDisplayMidGrey = 0.4614f;
constexpr float kPi = 3.14159265358979323846f;

struct Vec2 { float x = 0, y = 0; };
struct Vec3 { float x = 0, y = 0, z = 0; };
struct Vec4 { float x = 0, y = 0, z = 0, w = 0; };

inline Vec3 operator+(Vec3 a, Vec3 b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
inline Vec3 operator-(Vec3 a, Vec3 b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
inline Vec3 operator-(Vec3 a, float s) { return {a.x - s, a.y - s, a.z - s}; }
inline Vec3 operator+(float s, Vec3 a) { return {s + a.x, s + a.y, s + a.z}; }
inline Vec3 operator*(Vec3 a, float s) { return {a.x * s, a.y * s, a.z * s}; }
inline Vec3 operator*(Vec3 a, Vec3 b) { return {a.x * b.x, a.y * b.y, a.z * b.z}; }
inline float dot3(Vec3 a, Vec3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline float clamp01(float v) { return std::clamp(v, 0.0f, 1.0f); }
inline Vec3 clamp01(Vec3 v) { return {clamp01(v.x), clamp01(v.y), clamp01(v.z)}; }
inline float mixf(float a, float b, float t) { return a + (b - a) * t; }
inline Vec3 mix3(Vec3 a, Vec3 b, float t) { return {mixf(a.x, b.x, t), mixf(a.y, b.y, t), mixf(a.z, b.z, t)}; }
inline float smoothstepf(float e0, float e1, float x) {
    const float t = clamp01((x - e0) / (e1 - e0));
    return t * t * (3.0f - 2.0f * t);
}

struct L2ResolvedUniforms {
    Vec3 wbGain{1, 1, 1};
    float exposureGain = 1.0f;
    Vec3 cbMaster{0, 0, 0};
    float contrast = 0.0f;
    Vec3 cbShadows{0, 0, 0};
    float brightness = 0.0f;
    Vec3 cbMidtones{0, 0, 0};
    float saturation = 1.0f;
    Vec3 cbHighlights{0, 0, 0};
    float highlights = 0.0f;
    Vec4 cbLum{0, 0, 0, 0};
    float shadows = 0.0f;
    float blackPoint = 0.0f;
    float whitePoint = 0.0f;
    float vignetteAmount = 0.0f;
    float vignetteMidpoint = 0.5f;
    float midGrey = kDisplayMidGrey;
    bool curvesActive = false;
    bool enabled = true;
    float vibrance = 0.0f;
    bool hslActive = false;
    bool mixerActive = false;
    float hslHue[8]{};
    float hslSat[8]{};
    float hslLum[8]{};
    Vec3 mixR{1, 0, 0};
    Vec3 mixG{0, 1, 0};
    Vec3 mixB{0, 0, 1};
    float baseLocal[11]{};
};

Vec3 zone_offset(const float z[4]) {
    const float h = z[0] * kPi / 180.0f;
    const float s = z[1] * 0.25f;
    return {
        std::cos(h) * s,
        std::cos(h - 2.0f * kPi / 3.0f) * s,
        std::cos(h + 2.0f * kPi / 3.0f) * s
    };
}

L2ResolvedUniforms resolve_uniforms(const spkwin_layer2_params& p) {
    L2ResolvedUniforms u;
    u.enabled = p.enabled != 0;
    const float t = p.temperature / 100.0f;
    const float g = p.tint / 100.0f;
    u.wbGain = {1.0f + 0.18f * t, 1.0f - 0.12f * g, 1.0f - 0.18f * t};
    u.exposureGain = std::exp2(p.exposure);
    u.contrast = p.contrast / 100.0f;
    u.brightness = p.brightness / 100.0f;
    u.highlights = p.highlights / 100.0f;
    u.shadows = p.shadows / 100.0f;
    u.blackPoint = -p.blacks / 100.0f;
    u.whitePoint = p.whites / 100.0f;
    u.saturation = 1.0f + p.saturation / 100.0f;
    u.vibrance = p.vibrance / 100.0f;
    u.vignetteAmount = p.vignette_amount / 100.0f;
    u.vignetteMidpoint = p.vignette_midpoint / 100.0f;
    u.midGrey = kDisplayMidGrey;

    u.cbMaster = zone_offset(p.cb_master);
    u.cbShadows = zone_offset(p.cb_shadows);
    u.cbMidtones = zone_offset(p.cb_midtones);
    u.cbHighlights = zone_offset(p.cb_highlights);
    u.cbLum = {p.cb_master[2] * 0.25f, p.cb_shadows[2] * 0.25f, p.cb_midtones[2] * 0.25f, p.cb_highlights[2] * 0.25f};

    u.curvesActive = p.curves_active != 0;
    u.hslActive = p.hsl_active != 0;
    if (u.hslActive) {
        const float k = (30.0f * kPi / 180.0f) / 100.0f;
        for (int i = 0; i < 8; ++i) {
            u.hslHue[i] = p.hsl_hue[i] * k;
            u.hslSat[i] = p.hsl_sat[i] * 0.01f;
            u.hslLum[i] = p.hsl_lum[i] * 0.01f;
        }
    }
    u.mixerActive = p.mixer_active != 0;
    if (u.mixerActive) {
        u.mixR = {p.mix_r[0], p.mix_r[1], p.mix_r[2]};
        u.mixG = {p.mix_g[0], p.mix_g[1], p.mix_g[2]};
        u.mixB = {p.mix_b[0], p.mix_b[1], p.mix_b[2]};
    }

    u.baseLocal[0] = p.exposure;
    u.baseLocal[1] = p.contrast;
    u.baseLocal[2] = p.brightness;
    u.baseLocal[3] = p.highlights;
    u.baseLocal[4] = p.shadows;
    u.baseLocal[5] = -p.blacks;
    u.baseLocal[6] = p.whites;
    u.baseLocal[7] = p.saturation;
    u.baseLocal[8] = p.vibrance;
    u.baseLocal[9] = p.temperature;
    u.baseLocal[10] = p.tint;
    return u;
}

inline float l2Luma(Vec3 c) { return 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z; }

inline float l2TonePosition(float l, float midGrey) {
    float m = clamp01(midGrey);
    if (m <= 0.0f || m >= 1.0f) m = 0.5f;
    return (l <= m) ? (0.5f * l / m) : (0.5f + 0.5f * (l - m) / (1.0f - m));
}

inline Vec2 l2Chroma(Vec3 d) {
    return {d.x - 0.5f * (d.y + d.z), 0.8660254f * (d.y - d.z)};
}

inline Vec3 l2FromChroma(Vec2 p) {
    const float q = p.y / 0.8660254f;
    const float s = -2.0f * 0.2126f * p.x - (0.7152f - 0.0722f) * q;
    return {p.x + 0.5f * s, 0.5f * (s + q), 0.5f * (s - q)};
}

inline Vec3 l2Vibrance(Vec3 c, float v) {
    const float mx = std::max({c.x, c.y, c.z});
    const float mn = std::min({c.x, c.y, c.z});
    const float sat = mx > 1e-4f ? clamp01((mx - mn) / mx) : 0.0f;
    const float l = l2Luma(c);
    const float k = std::max(1.0f + v * (1.0f - sat), 0.0f);
    return l + (c - l) * k;
}

inline Vec3 l2Hsl(Vec3 c, const L2ResolvedUniforms& u) {
    const float l = l2Luma(c);
    const Vec3 d = c - l;
    const Vec2 p = l2Chroma(d);
    const float chroma = std::hypot(p.x, p.y);
    if (chroma < 1e-6f) return c;
    float h = std::atan2(p.y, p.x) * 57.29577951f;
    if (h < 0.0f) h += 360.0f;
    constexpr float centres[9] = {0.0f, 30.0f, 60.0f, 120.0f, 180.0f, 240.0f, 270.0f, 300.0f, 360.0f};
    uint32_t i = 0;
    while (i < 7 && h >= centres[i + 1]) ++i;
    const uint32_t j = (i + 1) % 8;
    float t = clamp01((h - centres[i]) / (centres[i + 1] - centres[i]));
    t = t * t * (3.0f - 2.0f * t);
    const float turn = mixf(u.hslHue[i], u.hslHue[j], t);
    const float scale = std::max(1.0f + mixf(u.hslSat[i], u.hslSat[j], t), 0.0f);
    const float lift = mixf(u.hslLum[i], u.hslLum[j], t);
    const float cs = std::cos(turn), sn = std::sin(turn);
    const Vec2 q{(p.x * cs - p.y * sn) * scale, (p.x * sn + p.y * cs) * scale};
    c = Vec3{l, l, l} + l2FromChroma(q);
    return c * (1.0f + 0.5f * lift * smoothstepf(0.0f, 0.2f, chroma));
}

inline Vec3 l2Tone(Vec3 c, const L2ResolvedUniforms& u) {
    c = c * u.wbGain;
    if (u.exposureGain != 1.0f) {
        c.x = std::pow(std::max(c.x, 0.0f), 2.2f) * u.exposureGain;
        c.y = std::pow(std::max(c.y, 0.0f), 2.2f) * u.exposureGain;
        c.z = std::pow(std::max(c.z, 0.0f), 2.2f) * u.exposureGain;
        c.x = std::pow(c.x, 1.0f / 2.2f);
        c.y = std::pow(c.y, 1.0f / 2.2f);
        c.z = std::pow(c.z, 1.0f / 2.2f);
    }
    if (u.contrast != 0.0f) {
        const float k = 1.0f + u.contrast * 1.2f;
        c = (c - u.midGrey) * k + Vec3{u.midGrey, u.midGrey, u.midGrey};
    }
    if (u.brightness != 0.0f) {
        const float p = 1.0f / (1.0f + u.brightness * 0.8f);
        c.x = std::pow(std::max(c.x, 0.0f), p);
        c.y = std::pow(std::max(c.y, 0.0f), p);
        c.z = std::pow(std::max(c.z, 0.0f), p);
    }
    float l = l2TonePosition(l2Luma(c), u.midGrey);
    if (u.shadows != 0.0f) {
        float w = (1.0f - l); w = w * w;
        c = c + (Vec3{1, 1, 1} - c) * (u.shadows * 0.25f * w);
    }
    if (u.highlights != 0.0f) {
        const float w = l * l;
        const Vec3 ref = u.highlights > 0.0f ? (Vec3{1, 1, 1} - c) : c;
        c = c + ref * (u.highlights * 0.25f * w);
    }
    const float span = std::max(1.0f - u.blackPoint - u.whitePoint, 0.05f);
    c = (c - u.blackPoint) * (1.0f / span);

    l = l2Luma(c);
    if (u.saturation != 1.0f) {
        c = l + (c - l) * u.saturation;
    }
    bool moved = false;
    if (u.vibrance != 0.0f) { c = l2Vibrance(c, u.vibrance); moved = true; }
    if (u.hslActive) { c = l2Hsl(c, u); moved = true; }
    if (u.mixerActive) { c = {dot3(u.mixR, c), dot3(u.mixG, c), dot3(u.mixB, c)}; moved = true; }
    if (moved) l = l2Luma(c);

    auto nz3 = [](Vec3 v) { return v.x != 0.0f || v.y != 0.0f || v.z != 0.0f; };
    if (nz3(u.cbMaster) || nz3(u.cbShadows) || nz3(u.cbMidtones) || nz3(u.cbHighlights) ||
        u.cbLum.x != 0.0f || u.cbLum.y != 0.0f || u.cbLum.z != 0.0f || u.cbLum.w != 0.0f) {
        const float ls = clamp01(l2TonePosition(l, u.midGrey));
        const float wS = (1.0f - ls) * (1.0f - ls);
        const float wH = ls * ls;
        const float wM = std::max(1.0f - wS - wH, 0.0f);
        c = c + u.cbMaster + u.cbShadows * wS + u.cbMidtones * wM + u.cbHighlights * wH;
        const float lumGain = 1.0f + u.cbLum.x + u.cbLum.y * wS + u.cbLum.z * wM + u.cbLum.w * wH;
        c = c * lumGain;
    }
    return c;
}

inline float l2Curve(const float* table, float x, uint32_t row) {
    const float v = clamp01(x) * 255.0f;
    const uint32_t i = std::min(uint32_t(v), 254u);
    const float f = v - float(i);
    const float* r = table + row * 256u;
    return mixf(r[i], r[i + 1u], f);
}

inline Vec3 l2Apply(Vec3 c, float u_coord, float v_coord, const L2ResolvedUniforms& u, const float* curves) {
    if (!u.enabled) return c;
    c = l2Tone(c, u);
    if (u.curvesActive) {
        c = clamp01(c);
        const float ly = l2Luma(c);
        const float ly2 = l2Curve(curves, ly, 1u);
        c = c * (ly > 1e-4f ? (ly2 / ly) : 1.0f);
        c = clamp01(c);
        c = {l2Curve(curves, c.x, 0u), l2Curve(curves, c.y, 0u), l2Curve(curves, c.z, 0u)};
        c = {l2Curve(curves, c.x, 2u), l2Curve(curves, c.y, 3u), l2Curve(curves, c.z, 4u)};
    }
    if (u.vignetteAmount != 0.0f) {
        const float px = (u_coord - 0.5f) * 2.0f;
        const float py = (v_coord - 0.5f) * 2.0f;
        const float d = std::hypot(px, py);
        const float fall = smoothstepf(u.vignetteMidpoint * 1.2f, 1.5f, d);
        c = c * (1.0f + u.vignetteAmount * fall * 0.9f);
    }
    return c;
}

inline float l2MaskSample(const spkwin_local_layer& layer, float s, float t) {
    if (!layer.mask_u16 || layer.width == 0 || layer.height == 0) return 0.0f;
    const float x = s * float(layer.width) - 0.5f;
    const float y = t * float(layer.height) - 0.5f;
    const int64_t x0 = static_cast<int64_t>(std::floor(x));
    const int64_t y0 = static_cast<int64_t>(std::floor(y));
    const float fx = x - float(x0), fy = y - float(y0);
    auto at = [&](int64_t i, int64_t j) -> float {
        const uint32_t ci = uint32_t(std::clamp<int64_t>(i, 0, int64_t(layer.width) - 1));
        const uint32_t cj = uint32_t(std::clamp<int64_t>(j, 0, int64_t(layer.height) - 1));
        return float(layer.mask_u16[size_t(cj) * layer.width + ci]) / 65535.0f;
    };
    const float top = mixf(at(x0, y0), at(x0 + 1, y0), fx);
    const float bot = mixf(at(x0, y0 + 1), at(x0 + 1, y0 + 1), fx);
    return mixf(top, bot, fy);
}

inline L2ResolvedUniforms l2LocalBlock(const L2ResolvedUniforms& base,
                                       const spkwin_local_layer* layers, uint32_t count,
                                       float u_coord, float v_coord) {
    L2ResolvedUniforms v = base;
    float d[11] = {};
    const uint32_t n = std::min(count, 8u);
    for (uint32_t l = 0; l < n; ++l) {
        if (!layers[l].enabled || layers[l].coverage <= 0.0f) continue;
        const float k = layers[l].coverage * l2MaskSample(layers[l], u_coord, v_coord);
        if (k == 0.0f) continue;
        for (int j = 0; j < 11; ++j) d[j] += k * layers[l].delta[j];
    }
    if (d[0] != 0.0f) v.exposureGain = std::exp2(base.baseLocal[0] + d[0]);
    if (d[1] != 0.0f) v.contrast = (base.baseLocal[1] + d[1]) / 100.0f;
    if (d[2] != 0.0f) v.brightness = (base.baseLocal[2] + d[2]) / 100.0f;
    if (d[3] != 0.0f) v.highlights = (base.baseLocal[3] + d[3]) / 100.0f;
    if (d[4] != 0.0f) v.shadows = (base.baseLocal[4] + d[4]) / 100.0f;
    if (d[5] != 0.0f) v.blackPoint = (base.baseLocal[5] + d[5]) / 100.0f;
    if (d[6] != 0.0f) v.whitePoint = (base.baseLocal[6] + d[6]) / 100.0f;
    if (d[7] != 0.0f) v.saturation = 1.0f + (base.baseLocal[7] + d[7]) / 100.0f;
    if (d[8] != 0.0f) v.vibrance = (base.baseLocal[8] + d[8]) / 100.0f;
    if (d[9] != 0.0f || d[10] != 0.0f) {
        const float tt = (base.baseLocal[9] + d[9]) / 100.0f;
        const float gg = (base.baseLocal[10] + d[10]) / 100.0f;
        v.wbGain = {1.0f + 0.18f * tt, 1.0f - 0.12f * gg, 1.0f - 0.18f * tt};
    }
    return v;
}

// --- LUT step (port of Layer2LUT.swift) ---------------------------------

struct Mat3f { float m[9]; };

Mat3f mul3x3(const Mat3f& a, const Mat3f& b) {
    Mat3f o{};
    for (int r = 0; r < 3; ++r)
        for (int c = 0; c < 3; ++c)
            o.m[r * 3 + c] = a.m[r * 3 + 0] * b.m[0 * 3 + c] + a.m[r * 3 + 1] * b.m[1 * 3 + c] + a.m[r * 3 + 2] * b.m[2 * 3 + c];
    return o;
}

Vec3 mul3v(const Mat3f& a, Vec3 v) {
    return {
        a.m[0] * v.x + a.m[1] * v.y + a.m[2] * v.z,
        a.m[3] * v.x + a.m[4] * v.y + a.m[5] * v.z,
        a.m[6] * v.x + a.m[7] * v.y + a.m[8] * v.z
    };
}

Mat3f inv3x3(const Mat3f& a) {
    const double a00 = a.m[0], a01 = a.m[1], a02 = a.m[2];
    const double a10 = a.m[3], a11 = a.m[4], a12 = a.m[5];
    const double a20 = a.m[6], a21 = a.m[7], a22 = a.m[8];
    const double c00 = a11 * a22 - a12 * a21;
    const double c01 = -(a10 * a22 - a12 * a20);
    const double c02 = a10 * a21 - a11 * a20;
    const double det = a00 * c00 + a01 * c01 + a02 * c02;
    const double id = det != 0.0 ? 1.0 / det : 1.0;
    return {{
        float(c00 * id), float(-(a01 * a22 - a02 * a21) * id), float((a01 * a12 - a02 * a11) * id),
        float(c01 * id), float((a00 * a22 - a02 * a20) * id), float(-(a00 * a12 - a02 * a10) * id),
        float(c02 * id), float(-(a00 * a21 - a01 * a20) * id), float((a00 * a11 - a01 * a10) * id)
    }};
}

Mat3f to_xyz_d65(double rx, double ry, double gx, double gy, double bx, double by) {
    auto xyz = [](double x, double y) -> std::array<double, 3> {
        return {x / y, 1.0, (1.0 - x - y) / y};
    };
    const auto r = xyz(rx, ry), g = xyz(gx, gy), b = xyz(bx, by), w = xyz(0.3127, 0.3290);
    Mat3f m{{float(r[0]), float(g[0]), float(b[0]), float(r[1]), float(g[1]), float(b[1]), float(r[2]), float(g[2]), float(b[2])}};
    const Vec3 s = mul3v(inv3x3(m), {float(w[0]), float(w[1]), float(w[2])});
    return {{
        m.m[0] * s.x, m.m[1] * s.y, m.m[2] * s.z,
        m.m[3] * s.x, m.m[4] * s.y, m.m[5] * s.z,
        m.m[6] * s.x, m.m[7] * s.y, m.m[8] * s.z
    }};
}

struct LutRuntime {
    bool active = false;
    bool convert = false;
    uint32_t curve = 0;
    uint32_t n = 0;
    float intensity = 1.0f;
    Vec3 dmin{0, 0, 0}, dmax{1, 1, 1}, scale{1, 1, 1};
    Mat3f in_m{};
    Mat3f out_m{};
    const float* table = nullptr;
};

LutRuntime make_lut_runtime(const spkwin_layer2_params& p) {
    LutRuntime r;
    if (!p.enabled || !p.lut_enabled || !p.lut_table || p.lut_size < 2 || p.lut_intensity <= 0.0f) return r;
    r.active = true;
    r.n = p.lut_size;
    r.table = p.lut_table;
    r.intensity = clamp01(p.lut_intensity);
    r.dmin = {p.lut_dmin[0], p.lut_dmin[1], p.lut_dmin[2]};
    r.dmax = {p.lut_dmax[0], p.lut_dmax[1], p.lut_dmax[2]};
    const float top = float(r.n - 1);
    r.scale = {
        top / std::max(r.dmax.x - r.dmin.x, 1e-6f),
        top / std::max(r.dmax.y - r.dmin.y, 1e-6f),
        top / std::max(r.dmax.z - r.dmin.z, 1e-6f)
    };
    if (p.lut_encoding != 0) {
        const Mat3f p3 = to_xyz_d65(0.680, 0.320, 0.265, 0.690, 0.150, 0.060);
        const Mat3f rec709 = to_xyz_d65(0.640, 0.330, 0.300, 0.600, 0.150, 0.060);
        r.convert = true;
        r.curve = (p.lut_encoding == 2) ? 1u : 0u;
        r.in_m = mul3x3(inv3x3(rec709), p3);
        r.out_m = mul3x3(inv3x3(p3), rec709);
    }
    return r;
}

inline float lut_decode(float v, uint32_t curve) {
    const float a = std::fabs(v), s = v < 0.0f ? -1.0f : 1.0f;
    const float l = (curve == 1u) ? std::pow(a, 2.4f)
                                  : (a <= 0.04045f ? a / 12.92f : std::pow((a + 0.055f) / 1.055f, 2.4f));
    return s * l;
}

inline float lut_encode(float l, uint32_t curve) {
    const float a = std::fabs(l), s = l < 0.0f ? -1.0f : 1.0f;
    const float v = (curve == 1u) ? std::pow(a, 1.0f / 2.4f)
                                  : (a <= 0.0031308f ? a * 12.92f : 1.055f * std::pow(a, 1.0f / 2.4f) - 0.055f);
    return s * v;
}

inline Vec3 l2LutApply(Vec3 c, const LutRuntime& L) {
    if (!L.active) return c;
    c.x = std::isnan(c.x) ? 0.0f : c.x;
    c.y = std::isnan(c.y) ? 0.0f : c.y;
    c.z = std::isnan(c.z) ? 0.0f : c.z;
    Vec3 e = c;
    if (L.convert) {
        const Vec3 lin{lut_decode(c.x, 0u), lut_decode(c.y, 0u), lut_decode(c.z, 0u)};
        const Vec3 t = mul3v(L.in_m, lin);
        e = {lut_encode(t.x, L.curve), lut_encode(t.y, L.curve), lut_encode(t.z, L.curve)};
    }
    const Vec3 k{
        std::clamp(e.x, L.dmin.x, L.dmax.x),
        std::clamp(e.y, L.dmin.y, L.dmax.y),
        std::clamp(e.z, L.dmin.z, L.dmax.z)
    };
    const float max_idx = float(L.n - 1);
    const Vec3 p{
        std::clamp((k.x - L.dmin.x) * L.scale.x, 0.0f, max_idx),
        std::clamp((k.y - L.dmin.y) * L.scale.y, 0.0f, max_idx),
        std::clamp((k.z - L.dmin.z) * L.scale.z, 0.0f, max_idx)
    };
    const uint32_t i0x = std::min(uint32_t(std::floor(p.x)), L.n - 2u);
    const uint32_t i0y = std::min(uint32_t(std::floor(p.y)), L.n - 2u);
    const uint32_t i0z = std::min(uint32_t(std::floor(p.z)), L.n - 2u);
    const float fx = p.x - float(i0x), fy = p.y - float(i0y), fz = p.z - float(i0z);
    auto at = [&](uint32_t r, uint32_t g, uint32_t b) -> Vec3 {
        const size_t idx = 3u * (size_t(r) + L.n * (size_t(g) + L.n * size_t(b)));
        return {L.table[idx], L.table[idx + 1], L.table[idx + 2]};
    };
    const Vec3 x00 = mix3(at(i0x, i0y, i0z), at(i0x + 1, i0y, i0z), fx);
    const Vec3 x10 = mix3(at(i0x, i0y + 1, i0z), at(i0x + 1, i0y + 1, i0z), fx);
    const Vec3 x01 = mix3(at(i0x, i0y, i0z + 1), at(i0x + 1, i0y, i0z + 1), fx);
    const Vec3 x11 = mix3(at(i0x, i0y + 1, i0z + 1), at(i0x + 1, i0y + 1, i0z + 1), fx);
    Vec3 o = mix3(mix3(x00, x10, fy), mix3(x01, x11, fy), fz) + (e - k);
    if (L.convert) {
        const Vec3 lin{lut_decode(o.x, L.curve), lut_decode(o.y, L.curve), lut_decode(o.z, L.curve)};
        const Vec3 t = mul3v(L.out_m, lin);
        o = {lut_encode(t.x, 0u), lut_encode(t.y, 0u), lut_encode(t.z, 0u)};
    }
    return L.intensity >= 1.0f ? o : mix3(c, o, L.intensity);
}

inline uint16_t to16(float v) {
    if (std::isnan(v)) return 0u;
    return uint16_t(std::clamp(v, 0.0f, 1.0f) * 65535.0f + 0.5f);
}

template <typename Fn>
void parallel_rows(uint32_t rows, Fn&& body) {
    const unsigned threads = std::min<unsigned>(spkhost::hardware_threads(), std::max<uint32_t>(1u, rows / 16u));
    if (threads <= 1) {
        body(0u, rows);
        return;
    }
    std::vector<std::thread> pool;
    pool.reserve(threads);
    const uint32_t step = (rows + threads - 1) / threads;
    for (unsigned t = 0; t < threads; ++t) {
        const uint32_t y0 = t * step;
        const uint32_t y1 = std::min(rows, y0 + step);
        if (y0 < y1) pool.emplace_back([&, y0, y1] { body(y0, y1); });
    }
    for (auto& th : pool) th.join();
}

}  // namespace

namespace spkwin {

void layer2_eval_p3_row_major(
    const uint16_t* p3_rgba16, uint32_t width, uint32_t height,
    const spkwin_layer2_params& params,
    const spkwin_local_layer* local_layers, uint32_t local_count,
    uint16_t* out_p3_rgba16) {
    const L2ResolvedUniforms u = resolve_uniforms(params);
    const LutRuntime lut = make_lut_runtime(params);
    const bool has_local = local_layers && local_count > 0;
    parallel_rows(height, [&](uint32_t y0, uint32_t y1) {
        for (uint32_t y = y0; y < y1; ++y) {
            const float v_coord = (float(y) + 0.5f) / float(height);
            for (uint32_t x = 0; x < width; ++x) {
                const size_t i = (size_t(y) * width + x) * 4u;
                Vec3 c{
                    float(p3_rgba16[i + 0]) / 65535.0f,
                    float(p3_rgba16[i + 1]) / 65535.0f,
                    float(p3_rgba16[i + 2]) / 65535.0f
                };
                if (u.enabled) {
                    const float u_coord = (float(x) + 0.5f) / float(width);
                    if (has_local) {
                        const L2ResolvedUniforms lu = l2LocalBlock(u, local_layers, local_count, u_coord, v_coord);
                        c = l2Apply(c, u_coord, v_coord, lu, params.curves);
                    } else {
                        c = l2Apply(c, u_coord, v_coord, u, params.curves);
                    }
                    c = l2LutApply(c, lut);
                }
                out_p3_rgba16[i + 0] = to16(c.x);
                out_p3_rgba16[i + 1] = to16(c.y);
                out_p3_rgba16[i + 2] = to16(c.z);
                out_p3_rgba16[i + 3] = 65535u;
            }
        }
    });
}

void layer2_eval_p3_float_row_major(
    const uint16_t* p3_rgba16, uint32_t width, uint32_t height,
    const spkwin_layer2_params& params,
    const spkwin_local_layer* local_layers, uint32_t local_count,
    std::vector<float>& out_rgb_float3) {
    out_rgb_float3.resize(size_t(width) * height * 3u);
    const L2ResolvedUniforms u = resolve_uniforms(params);
    const LutRuntime lut = make_lut_runtime(params);
    const bool has_local = local_layers && local_count > 0;
    parallel_rows(height, [&](uint32_t y0, uint32_t y1) {
        for (uint32_t y = y0; y < y1; ++y) {
            const float v_coord = (float(y) + 0.5f) / float(height);
            for (uint32_t x = 0; x < width; ++x) {
                const size_t si = (size_t(y) * width + x) * 4u;
                const size_t di = (size_t(y) * width + x) * 3u;
                Vec3 c{
                    float(p3_rgba16[si + 0]) / 65535.0f,
                    float(p3_rgba16[si + 1]) / 65535.0f,
                    float(p3_rgba16[si + 2]) / 65535.0f
                };
                if (u.enabled) {
                    const float u_coord = (float(x) + 0.5f) / float(width);
                    if (has_local) {
                        const L2ResolvedUniforms lu = l2LocalBlock(u, local_layers, local_count, u_coord, v_coord);
                        c = l2Apply(c, u_coord, v_coord, lu, params.curves);
                    } else {
                        c = l2Apply(c, u_coord, v_coord, u, params.curves);
                    }
                    c = l2LutApply(c, lut);
                }
                out_rgb_float3[di + 0] = c.x;
                out_rgb_float3[di + 1] = c.y;
                out_rgb_float3[di + 2] = c.z;
            }
        }
    });
}

void apply_sharpen_unsharp_p3(
    std::vector<uint16_t>& p3_rgba16, uint32_t width, uint32_t height,
    float amount, float radius) {
    if (!(amount > 0.0f) || width < 3 || height < 3) return;
    const float k = std::clamp(amount, 0.0f, 2.0f);
    const int rad = std::clamp(int(std::lround(std::max(0.5f, radius))), 1, 4);
    const std::vector<uint16_t> src = p3_rgba16;
    parallel_rows(height, [&](uint32_t y0, uint32_t y1) {
        for (uint32_t y = y0; y < y1; ++y) {
            for (uint32_t x = 0; x < width; ++x) {
                float acc[3] = {0.0f, 0.0f, 0.0f};
                float wsum = 0.0f;
                for (int dy = -rad; dy <= rad; ++dy) {
                    const uint32_t yy = uint32_t(std::clamp<int>(int(y) + dy, 0, int(height) - 1));
                    for (int dx = -rad; dx <= rad; ++dx) {
                        const uint32_t xx = uint32_t(std::clamp<int>(int(x) + dx, 0, int(width) - 1));
                        const float wt = std::exp(-0.5f * float(dx * dx + dy * dy) / std::max(0.25f, radius * radius));
                        const size_t si = (size_t(yy) * width + xx) * 4u;
                        acc[0] += float(src[si + 0]) * wt;
                        acc[1] += float(src[si + 1]) * wt;
                        acc[2] += float(src[si + 2]) * wt;
                        wsum += wt;
                    }
                }
                const size_t di = (size_t(y) * width + x) * 4u;
                for (int c = 0; c < 3; ++c) {
                    const float orig = float(src[di + c]) / 65535.0f;
                    const float blur = (acc[c] / wsum) / 65535.0f;
                    p3_rgba16[di + c] = to16(orig + k * (orig - blur));
                }
            }
        }
    });
}

void apply_cached_transform_float(const spkwin_engine::CachedTransform& xf, std::vector<float>& rgb) {
    if (xf.xform.identity() || rgb.empty()) return;
    // OutputTransform::to_linear parallelizes across rows; split into full rows of 256 pixels
    // plus any trailing remainder (< 256 pixels) so arbitrary sample counts stay multi-threaded.
    const size_t pixels = rgb.size() / 3u;
    std::vector<uint16_t> tmp(pixels * 4u);
    constexpr uint32_t kRowW = 256u;
    const uint32_t full_rows = uint32_t(pixels / kRowW);
    const uint32_t rem = uint32_t(pixels % kRowW);
    parallel_rows(full_rows + (rem > 0u ? 1u : 0u), [&](uint32_t y0, uint32_t y1) {
        const size_t p0 = size_t(y0) * kRowW;
        const size_t p1 = std::min(pixels, size_t(y1) * kRowW);
        for (size_t i = p0; i < p1; ++i) {
            tmp[i * 4u + 0] = to16(rgb[i * 3u + 0]);
            tmp[i * 4u + 1] = to16(rgb[i * 3u + 1]);
            tmp[i * 4u + 2] = to16(rgb[i * 3u + 2]);
            tmp[i * 4u + 3] = 65535u;
        }
    });

    std::vector<float> lin_main;
    if (full_rows > 0u) {
        xf.xform.to_linear(tmp.data(), kRowW, full_rows, kRowW, lin_main);
    }
    std::vector<float> lin_tail;
    if (rem > 0u) {
        xf.xform.to_linear(tmp.data() + size_t(full_rows) * kRowW * 4u, rem, 1u, rem, lin_tail);
    }

    const uint32_t dst_mode = xf.dst_mode;
    parallel_rows(full_rows + (rem > 0u ? 1u : 0u), [&](uint32_t y0, uint32_t y1) {
        const size_t main_elems = lin_main.size();
        const size_t f0 = size_t(y0) * kRowW * 3u;
        const size_t f1 = std::min(rgb.size(), size_t(y1) * kRowW * 3u);
        for (size_t i = f0; i < f1; ++i) {
            const float v = (i < main_elems) ? lin_main[i] : lin_tail[i - main_elems];
            rgb[i] = spkhost::cctf_encode_mode(std::clamp(v, 0.0f, 1.0f), dst_mode);
        }
    });
}

}  // namespace spkwin

extern "C" {

SPKWIN_API void spkwin_layer2_default_params(spkwin_layer2_params* out) noexcept {
    if (!out) return;
    std::memset(out, 0, sizeof(*out));
    out->enabled = 1;
    out->vignette_midpoint = 50.0f;
    out->mix_r[0] = 1.0f;
    out->mix_g[1] = 1.0f;
    out->mix_b[2] = 1.0f;
    for (int r = 0; r < 5; ++r)
        for (int i = 0; i < 256; ++i)
            out->curves[r * 256 + i] = float(i) / 255.0f;
    out->lut_intensity = 1.0f;
    out->lut_dmax[0] = out->lut_dmax[1] = out->lut_dmax[2] = 1.0f;
}

SPKWIN_API void spkwin_view_default_state(spkwin_view_state* out) noexcept {
    if (!out) return;
    std::memset(out, 0, sizeof(*out));
    out->zoom = 0.0f;  // fit
    out->crop_w = 1.0f;
    out->crop_h = 1.0f;
    out->split_pos = 0.5f;
    out->bg_r = 20.0f / 255.0f;
    out->bg_g = 20.0f / 255.0f;
    out->bg_b = 22.0f / 255.0f;
}

SPKWIN_API spkwin_status spkwin_layer2_apply(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             spkwin_rgba16_frame** out_p3_frame, char** out_error) noexcept {
    try {
        if (!engine || !prophoto_frame || !out_p3_frame) {
            spkwin::set_err(out_error, "invalid arguments to layer2_apply");
            return SPKWIN_ERR_USER;
        }
        *out_p3_frame = nullptr;
        std::string err;
        if (!spkwin::ensure_display_p3(engine, prophoto_frame, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_ENGINE;
        }
        spkwin_layer2_params params{};
        if (layer2) params = *layer2;
        else spkwin_layer2_default_params(&params);

        auto* out = new spkwin_rgba16_frame();
        out->width = prophoto_frame->width;
        out->height = prophoto_frame->height;
        out->space = spkwin_frame_space::display_p3;
        out->rgba16.resize(prophoto_frame->p3_rgba16.size());
        spkwin::layer2_eval_p3_row_major(
            prophoto_frame->p3_rgba16.data(),
            prophoto_frame->width, prophoto_frame->height,
            params, local_layers, local_count,
            out->rgba16.data());
        if (params.sharpen_amount > 0.0f) {
            spkwin::apply_sharpen_unsharp_p3(out->rgba16, out->width, out->height,
                                             params.sharpen_amount, params.sharpen_radius);
        }
        *out_p3_frame = out;
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

static spkwin_status compute_histogram(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                        const spkwin_layer2_params* layer2,
                                        const spkwin_local_layer* local_layers, uint32_t local_count,
                                        const spkwin_view_state* view,
                                        uint32_t out_bins_1024[1024], char** out_error) noexcept {
    try {
        if (!engine || !prophoto_frame || !out_bins_1024) return SPKWIN_ERR_USER;
        std::memset(out_bins_1024, 0, sizeof(uint32_t) * 1024);
        std::string err;
        if (!spkwin::ensure_display_p3(engine, prophoto_frame, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_ENGINE;
        }
        spkwin_layer2_params params{};
        if (layer2) params = *layer2;
        else spkwin_layer2_default_params(&params);

        const L2ResolvedUniforms u = resolve_uniforms(params);
        const LutRuntime lut = make_lut_runtime(params);
        const bool has_local = local_layers && local_count > 0;
        const uint32_t w = prophoto_frame->width, h = prophoto_frame->height;
        const uint16_t* p3 = prophoto_frame->p3_rgba16.data();
        const int turn = view ? ((view->rotate_steps % 4) + 4) % 4 : 0;
        const uint32_t oriented_w = turn & 1 ? h : w;
        const uint32_t oriented_h = turn & 1 ? w : h;
        const uint32_t sample_w = view ? std::max(1L, std::lround(oriented_w * view->crop_w)) : w;
        const uint32_t sample_h = view ? std::max(1L, std::lround(oriented_h * view->crop_h)) : h;
        const uint32_t stride = std::max(1u, (std::max(sample_w, sample_h) + 319u) / 320u);
        const uint32_t grid_w = (sample_w + stride - 1u) / stride;
        const uint32_t grid_h = (sample_h + stride - 1u) / stride;
        const size_t grid_n = size_t(grid_w) * grid_h;
        const double radians = view ? -view->straighten_deg * (3.141592653589793 / 180.0) : 0.0;
        const double cs = std::cos(radians), sn = std::sin(radians);

        std::vector<float> grid_rgb(grid_n * 3u);
        std::vector<uint8_t> grid_valid(grid_n, 0u);
        parallel_rows(grid_h, [&](uint32_t gy0, uint32_t gy1) {
            for (uint32_t gy = gy0; gy < gy1; ++gy) {
                const uint32_t y = gy * stride;
                const float sy_base = (float(y) + 0.5f) / float(sample_h);
                for (uint32_t gx = 0; gx < grid_w; ++gx) {
                    const uint32_t x = gx * stride;
                    float sx = (float(x) + 0.5f) / float(sample_w);
                    float sy = sy_base;
                    if (view) {
                        sx = view->crop_x + sx * view->crop_w;
                        sy = view->crop_y + sy * view->crop_h;
                        const double px = (sx - 0.5) * oriented_w, py = (sy - 0.5) * oriented_h;
                        sx = float((cs * px - sn * py) / oriented_w + 0.5);
                        sy = float((sn * px + cs * py) / oriented_h + 0.5);
                        if (view->flip_h) sx = 1.0f - sx;
                        if (view->flip_v) sy = 1.0f - sy;
                        const float before_x = sx;
                        if (turn == 1) { sx = sy; sy = 1.0f - before_x; }
                        else if (turn == 2) { sx = 1.0f - sx; sy = 1.0f - sy; }
                        else if (turn == 3) { sx = 1.0f - sy; sy = before_x; }
                        if (sx < 0.0f || sx > 1.0f || sy < 0.0f || sy > 1.0f) continue;
                    }
                    const uint32_t ix = std::min(w - 1u, uint32_t(sx * w));
                    const uint32_t iy = std::min(h - 1u, uint32_t(sy * h));
                    const size_t i = (size_t(iy) * w + ix) * 4u;
                    Vec3 c{float(p3[i]) / 65535.0f, float(p3[i + 1]) / 65535.0f, float(p3[i + 2]) / 65535.0f};
                    if (u.enabled) {
                        const auto local = has_local ? l2LocalBlock(u, local_layers, local_count, sx, sy) : u;
                        c = l2LutApply(l2Apply(c, sx, sy, local, params.curves), lut);
                    }
                    c = clamp01(c);
                    const size_t gi = size_t(gy) * grid_w + gx;
                    grid_rgb[gi * 3u + 0] = c.x;
                    grid_rgb[gi * 3u + 1] = c.y;
                    grid_rgb[gi * 3u + 2] = c.z;
                    grid_valid[gi] = 1u;
                }
            }
        });

        std::vector<float> samples;
        samples.reserve(grid_n * 3u);
        for (size_t gi = 0; gi < grid_n; ++gi) {
            if (grid_valid[gi]) {
                samples.push_back(grid_rgb[gi * 3u + 0]);
                samples.push_back(grid_rgb[gi * 3u + 1]);
                samples.push_back(grid_rgb[gi * 3u + 2]);
            }
        }
        if (view) {
            auto transform = spkwin::get_transform(engine, "Display P3", "sRGB", err);
            if (!transform) {
                spkwin::set_err(out_error, err);
                return SPKWIN_ERR_ENGINE;
            }
            spkwin::apply_cached_transform_float(*transform, samples);
        }

        auto bin = [](float value) { return uint32_t(clamp01(value) * 255.0f + 0.5f); };
        for (size_t i = 0; i < samples.size(); i += 3) {
            const Vec3 c{samples[i], samples[i + 1], samples[i + 2]};
            ++out_bins_1024[bin(c.x)];
            ++out_bins_1024[256u + bin(c.y)];
            ++out_bins_1024[512u + bin(c.z)];
            ++out_bins_1024[768u + bin(l2Luma(c))];
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_compute_histogram(
    spkwin_engine* engine, spkwin_rgba16_frame* frame, const spkwin_layer2_params* layer2,
    const spkwin_local_layer* layers, uint32_t count, uint32_t bins[1024], char** out_error) noexcept {
    return compute_histogram(engine, frame, layer2, layers, count, nullptr, bins, out_error);
}

SPKWIN_API spkwin_status spkwin_compute_view_histogram(
    spkwin_engine* engine, spkwin_rgba16_frame* frame, const spkwin_layer2_params* layer2,
    const spkwin_local_layer* layers, uint32_t count, const spkwin_view_state* view,
    uint32_t bins[1024], char** out_error) noexcept {
    if (!view) return SPKWIN_ERR_USER;
    return compute_histogram(engine, frame, layer2, layers, count, view, bins, out_error);
}

SPKWIN_API spkwin_status spkwin_sample_pixel(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             float norm_u, float norm_v,
                                             float out_rgb_0_1[3], char** out_error) noexcept {
    try {
        if (!engine || !prophoto_frame || !out_rgb_0_1) return SPKWIN_ERR_USER;
        std::string err;
        if (!spkwin::ensure_display_p3(engine, prophoto_frame, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_ENGINE;
        }
        spkwin_layer2_params params{};
        if (layer2) params = *layer2;
        else spkwin_layer2_default_params(&params);

        const uint32_t x = std::min(prophoto_frame->width - 1, uint32_t(clamp01(norm_u) * float(prophoto_frame->width - 1) + 0.5f));
        const uint32_t y = std::min(prophoto_frame->height - 1, uint32_t(clamp01(norm_v) * float(prophoto_frame->height - 1) + 0.5f));
        const size_t i = (size_t(y) * prophoto_frame->width + x) * 4u;
        const uint16_t* p3 = prophoto_frame->p3_rgba16.data();
        Vec3 c{
            float(p3[i + 0]) / 65535.0f,
            float(p3[i + 1]) / 65535.0f,
            float(p3[i + 2]) / 65535.0f
        };
        const L2ResolvedUniforms u = resolve_uniforms(params);
        if (u.enabled) {
            const float u_coord = (float(x) + 0.5f) / float(prophoto_frame->width);
            const float v_coord = (float(y) + 0.5f) / float(prophoto_frame->height);
            if (local_layers && local_count > 0) {
                const L2ResolvedUniforms lu = l2LocalBlock(u, local_layers, local_count, u_coord, v_coord);
                c = l2Apply(c, u_coord, v_coord, lu, params.curves);
            } else {
                c = l2Apply(c, u_coord, v_coord, u, params.curves);
            }
            c = l2LutApply(c, make_lut_runtime(params));
        }
        c = clamp01(c);
        out_rgb_0_1[0] = c.x;
        out_rgb_0_1[1] = c.y;
        out_rgb_0_1[2] = c.z;
        return SPKWIN_OK;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_compute_saliency_mask(const spkwin_rgba16_frame* frame,
                                                      uint32_t mask_w, uint32_t mask_h,
                                                      uint16_t* out_mask_u16) noexcept {
    try {
        if (!frame || frame->rgba16.empty() || mask_w == 0 || mask_h == 0 || !out_mask_u16) {
            return SPKWIN_ERR_USER;
        }
        // Spectral-residual + center-prior foreground saliency starter for Subject Masks,
        // designed as the offline fallback behind ISubjectSegmenter.
        const uint16_t* src = frame->has_p3_cache ? frame->p3_rgba16.data() : frame->rgba16.data();
        const uint32_t sw = frame->width, sh = frame->height;
        std::vector<float> lab(size_t(mask_w) * mask_h * 3u);
        float mean_l = 0.0f, mean_a = 0.0f, mean_b = 0.0f;
        for (uint32_t y = 0; y < mask_h; ++y) {
            const uint32_t sy = std::min(sh - 1, uint32_t((float(y) + 0.5f) / mask_h * sh));
            for (uint32_t x = 0; x < mask_w; ++x) {
                const uint32_t sx = std::min(sw - 1, uint32_t((float(x) + 0.5f) / mask_w * sw));
                const size_t si = (size_t(sy) * sw + sx) * 4u;
                const float r = float(src[si + 0]) / 65535.0f;
                const float g = float(src[si + 1]) / 65535.0f;
                const float b = float(src[si + 2]) / 65535.0f;
                const float L = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                const float A = r - g;
                const float B = 0.5f * (r + g) - b;
                const size_t di = (size_t(y) * mask_w + x) * 3u;
                lab[di + 0] = L; lab[di + 1] = A; lab[di + 2] = B;
                mean_l += L; mean_a += A; mean_b += B;
            }
        }
        const float inv = 1.0f / float(mask_w * mask_h);
        mean_l *= inv; mean_a *= inv; mean_b *= inv;

        std::vector<float> sal(size_t(mask_w) * mask_h);
        float max_s = 1e-6f;
        for (uint32_t y = 0; y < mask_h; ++y) {
            const float ny = (float(y) + 0.5f) / float(mask_h) - 0.5f;
            for (uint32_t x = 0; x < mask_w; ++x) {
                const float nx = (float(x) + 0.5f) / float(mask_w) - 0.5f;
                const size_t di = (size_t(y) * mask_w + x) * 3u;
                const float dl = lab[di + 0] - mean_l;
                const float da = lab[di + 1] - mean_a;
                const float db = lab[di + 2] - mean_b;
                const float contrast = std::sqrt(dl * dl + 2.0f * (da * da + db * db));
                const float center_prior = std::exp(-4.5f * (nx * nx + ny * ny));
                const float s = contrast * (0.35f + 0.65f * center_prior);
                sal[size_t(y) * mask_w + x] = s;
                max_s = std::max(max_s, s);
            }
        }
        for (size_t i = 0; i < sal.size(); ++i) {
            const float norm = clamp01(sal[i] / (0.65f * max_s));
            const float soft = smoothstepf(0.18f, 0.72f, norm);
            out_mask_u16[i] = uint16_t(soft * 65535.0f + 0.5f);
        }
        return SPKWIN_OK;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

}  // extern "C"
