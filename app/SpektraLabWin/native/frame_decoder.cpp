#include "internal.hpp"

#include <wincodec.h>
#include <objbase.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <mutex>
#include <thread>
#include <vector>

#include "platform.hpp"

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

struct ComScope {
    bool did_init = false;
    ComScope() {
        const HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        did_init = (hr == S_OK || hr == S_FALSE);
    }
    ~ComScope() {
        if (did_init) CoUninitialize();
    }
};

void copy_str(char* dst, size_t cap, const std::string& src) {
    if (!dst || cap == 0) return;
    const size_t n = std::min(src.size(), cap - 1);
    std::memcpy(dst, src.data(), n);
    dst[n] = '\0';
}

void fill_probe_info(const spkhost::Probe& p, spkwin_probe_info* out) {
    std::memset(out, 0, sizeof(*out));
    out->width = p.width;
    out->height = p.height;
    out->orientation = p.metadata.orientation;
    out->is_raw = p.kind == spkhost::FileKind::Raw ? 1 : 0;
    if (p.metadata.as_shot_temperature_k && p.metadata.as_shot_tint) {
        out->has_as_shot_wb = 1;
        out->as_shot_temp_k = *p.metadata.as_shot_temperature_k;
        out->as_shot_tint = *p.metadata.as_shot_tint;
    }
    out->iso = p.metadata.iso.value_or(0.0);
    out->shutter_s = p.metadata.shutter_s.value_or(0.0);
    out->aperture = p.metadata.aperture.value_or(0.0);
    out->focal_mm = p.metadata.focal_mm.value_or(0.0);
    copy_str(out->make, sizeof(out->make), p.metadata.make);
    copy_str(out->model, sizeof(out->model), p.metadata.model);
    copy_str(out->lens, sizeof(out->lens), p.metadata.lens);
    copy_str(out->datetime_original, sizeof(out->datetime_original), p.metadata.datetime_original);
    copy_str(out->kind, sizeof(out->kind), spkhost::kind_name(p.kind));
}

int wic_orientation(IWICBitmapFrameDecode* frame) {
    ComPtr<IWICMetadataQueryReader> metadata;
    if (FAILED(frame->GetMetadataQueryReader(metadata.put()))) return 1;
    PROPVARIANT value;
    PropVariantInit(&value);
    int orientation = 1;
    if (SUCCEEDED(metadata->GetMetadataByName(L"/app1/ifd/{ushort=274}", &value)) ||
        SUCCEEDED(metadata->GetMetadataByName(L"/ifd/{ushort=274}", &value))) {
        if (value.vt == VT_UI2 && value.uiVal >= 1 && value.uiVal <= 8)
            orientation = value.uiVal;
    }
    PropVariantClear(&value);
    return orientation;
}

bool wic_thumbnail_in_srgb(IWICImagingFactory* factory, IWICBitmapFrameDecode* frame,
                          IWICBitmapSource* source, UINT width, UINT buffer_size, BYTE* output) {
    UINT count = 0;
    if (FAILED(frame->GetColorContexts(0, nullptr, &count)) || count == 0 || count > 16) return false;
    std::vector<ComPtr<IWICColorContext>> owners(count);
    std::vector<IWICColorContext*> contexts(count);
    for (UINT i = 0; i < count; ++i) {
        if (FAILED(factory->CreateColorContext(owners[i].put()))) return false;
        contexts[i] = owners[i].ptr;
    }
    UINT read = 0;
    if (FAILED(frame->GetColorContexts(count, contexts.data(), &read))) return false;

    ComPtr<IWICColorContext> srgb;
    if (FAILED(factory->CreateColorContext(srgb.put())) || FAILED(srgb->InitializeFromExifColorSpace(1))) return false;
    for (UINT i = 0; i < std::min(count, read); ++i) {
        WICColorContextType type = WICColorContextUninitialized;
        if (FAILED(contexts[i]->GetType(&type)) || type != WICColorContextProfile) continue;
        ComPtr<IWICColorTransform> transform;
        if (SUCCEEDED(factory->CreateColorTransformer(transform.put())) &&
            SUCCEEDED(transform->Initialize(source, contexts[i], srgb.ptr, GUID_WICPixelFormat32bppRGBA)))
            return SUCCEEDED(transform->CopyPixels(nullptr, width * 4, buffer_size, output));
    }
    return false;
}

bool wic_probe_and_decode(const std::filesystem::path& path,
                          uint32_t max_long_edge_or_0,
                          bool as_rgba8,
                          std::vector<uint8_t>& out_rgba8,
                          std::vector<float>& out_prophoto_rgb,
                          uint32_t& out_w, uint32_t& out_h,
                          std::string& error) {
    ComScope com;
    ComPtr<IWICImagingFactory> factory;
    HRESULT hr = CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                  IID_PPV_ARGS(factory.put()));
    if (FAILED(hr)) { error = "WIC imaging factory unavailable"; return false; }

    ComPtr<IWICBitmapDecoder> decoder;
    hr = factory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ,
                                            WICDecodeMetadataCacheOnLoad, decoder.put());
    if (FAILED(hr)) { error = "WIC could not decode file"; return false; }

    ComPtr<IWICBitmapFrameDecode> frame;
    hr = decoder->GetFrame(0, frame.put());
    if (FAILED(hr)) { error = "WIC failed reading frame 0"; return false; }

    UINT w = 0, h = 0;
    frame->GetSize(&w, &h);
    if (w == 0 || h == 0) { error = "empty WIC image"; return false; }

    ComPtr<IWICBitmapSource> source;
    source.ptr = frame.ptr;
    source.ptr->AddRef();

    const int orientation = wic_orientation(frame.ptr);

    if (max_long_edge_or_0 > 0 && std::max(w, h) > max_long_edge_or_0) {
        const double scale = double(max_long_edge_or_0) / double(std::max(w, h));
        const UINT nw = std::max<UINT>(1, UINT(std::lround(w * scale)));
        const UINT nh = std::max<UINT>(1, UINT(std::lround(h * scale)));
        ComPtr<IWICBitmapScaler> scaler;
        if (SUCCEEDED(factory->CreateBitmapScaler(scaler.put())) &&
            SUCCEEDED(scaler->Initialize(source.ptr, nw, nh, WICBitmapInterpolationModeFant))) {
            source.reset(scaler.ptr);
            source.ptr->AddRef();
            w = nw; h = nh;
        }
    }

    ComPtr<IWICFormatConverter> converter;
    hr = factory->CreateFormatConverter(converter.put());
    if (FAILED(hr)) { error = "WIC CreateFormatConverter failed"; return false; }

    const GUID fmt = as_rgba8 ? GUID_WICPixelFormat32bppRGBA : GUID_WICPixelFormat24bppRGB;
    hr = converter->Initialize(source.ptr, fmt, WICBitmapDitherTypeNone, nullptr, 0.0,
                               WICBitmapPaletteTypeCustom);
    if (FAILED(hr)) { error = "WIC pixel format conversion failed"; return false; }

    if (as_rgba8) {
        out_rgba8.resize(size_t(w) * h * 4);
        if (!wic_thumbnail_in_srgb(factory.ptr, frame.ptr, source.ptr, w, UINT(out_rgba8.size()), out_rgba8.data())) {
            hr = converter->CopyPixels(nullptr, w * 4, UINT(out_rgba8.size()), out_rgba8.data());
            if (FAILED(hr)) { error = "WIC CopyPixels RGBA8 failed"; return false; }
        }
        spkhost::apply_orientation(out_rgba8, w, h, 4, orientation);
        out_w = w; out_h = h;
        return true;
    }

    std::vector<uint8_t> rgb8(size_t(w) * h * 3);
    hr = converter->CopyPixels(nullptr, w * 3, UINT(rgb8.size()), rgb8.data());
    if (FAILED(hr)) { error = "WIC CopyPixels RGB failed"; return false; }

    out_prophoto_rgb.resize(size_t(w) * h * 3);
    for (size_t i = 0; i < rgb8.size(); ++i) {
        out_prophoto_rgb[i] = float(rgb8[i]) / 255.0f;
    }

    // Try reading embedded ICC profile from WIC, else assume sRGB.
    spkhost::RgbSpace space = spkhost::srgb_space();
    UINT icc_count = 0;
    if (SUCCEEDED(frame->GetColorContexts(0, nullptr, &icc_count)) && icc_count > 0) {
        std::vector<IWICColorContext*> ctxs(icc_count, nullptr);
        bool ok_alloc = true;
        for (UINT c = 0; c < icc_count; ++c) {
            if (FAILED(factory->CreateColorContext(&ctxs[c]))) ok_alloc = false;
        }
        if (ok_alloc && SUCCEEDED(frame->GetColorContexts(icc_count, ctxs.data(), &icc_count))) {
            WICColorContextType ctype = WICColorContextUninitialized;
            if (SUCCEEDED(ctxs[0]->GetType(&ctype)) && ctype == WICColorContextProfile) {
                UINT bytes = 0;
                if (SUCCEEDED(ctxs[0]->GetProfileBytes(0, nullptr, &bytes)) && bytes > 128) {
                    std::vector<uint8_t> icc(bytes);
                    if (SUCCEEDED(ctxs[0]->GetProfileBytes(bytes, icc.data(), &bytes))) {
                        spkhost::RgbSpace parsed;
                        std::string ignore;
                        if (spkhost::parse_icc(icc, parsed, ignore)) space = std::move(parsed);
                    }
                }
            }
        }
        for (auto* c : ctxs) if (c) c->Release();
    }

    spkhost::to_linear_prophoto(space, out_prophoto_rgb);
    spkhost::apply_orientation(out_prophoto_rgb, w, h, 3, orientation);
    out_w = w; out_h = h;
    return true;
}

inline void sample_bilinear_clamped(const float* src, uint32_t w, uint32_t h, uint32_t ch,
                                    double x, double y, float out[3]) {
    const double fx = x - 0.5, fy = y - 0.5;
    const int64_t x0 = static_cast<int64_t>(std::floor(fx));
    const int64_t y0 = static_cast<int64_t>(std::floor(fy));
    const float tx = float(fx - double(x0));
    const float ty = float(fy - double(y0));
    auto at = [&](int64_t ix, int64_t iy) -> const float* {
        const uint32_t cx = uint32_t(std::clamp<int64_t>(ix, 0, int64_t(w) - 1));
        const uint32_t cy = uint32_t(std::clamp<int64_t>(iy, 0, int64_t(h) - 1));
        return src + (size_t(cy) * w + cx) * ch;
    };
    const float* p00 = at(x0, y0);
    const float* p10 = at(x0 + 1, y0);
    const float* p01 = at(x0, y0 + 1);
    const float* p11 = at(x0 + 1, y0 + 1);
    for (int c = 0; c < 3; ++c) {
        const float top = p00[c] * (1.0f - tx) + p10[c] * tx;
        const float bot = p01[c] * (1.0f - tx) + p11[c] * tx;
        out[c] = top * (1.0f - ty) + bot * ty;
    }
}

void apply_custom_lens(spkwin_float_frame& frame, const spkwin_decode_options& opts) {
    const double k1 = opts.lens_distortion_k1;
    const double v1 = opts.lens_vignetting_k1;
    const double tca_r = opts.lens_tca_r > 0.0 ? opts.lens_tca_r : 1.0;
    const double tca_b = opts.lens_tca_b > 0.0 ? opts.lens_tca_b : 1.0;
    if (k1 == 0.0 && v1 == 0.0 && tca_r == 1.0 && tca_b == 1.0) return;

    const uint32_t w = frame.width, h = frame.height, ch = frame.channels;
    const double cx = 0.5 * w, cy = 0.5 * h;
    const double norm = 0.5 * std::hypot(double(w), double(h));
    if (norm <= 1e-6) return;

    std::vector<float> src = std::move(frame.data);
    frame.data.resize(size_t(w) * h * ch);

    // Vignetting gain helper: corners get boosted when v1 < 0.
    // Distortion: POLY3 r_d = r_u * (1 - k1 + k1 * r_u^2) matching engine/host/lens_correct.hpp.
    auto sample_ch = [&](double sx, double sy, int c) -> float {
        const double fx = sx - 0.5, fy = sy - 0.5;
        const int64_t x0 = static_cast<int64_t>(std::floor(fx));
        const int64_t y0 = static_cast<int64_t>(std::floor(fy));
        const float tx = float(fx - double(x0)), ty = float(fy - double(y0));
        auto at = [&](int64_t ix, int64_t iy) -> float {
            const uint32_t ux = uint32_t(std::clamp<int64_t>(ix, 0, int64_t(w) - 1));
            const uint32_t uy = uint32_t(std::clamp<int64_t>(iy, 0, int64_t(h) - 1));
            return src[(size_t(uy) * w + ux) * ch + c];
        };
        const float t = at(x0, y0) * (1.0f - tx) + at(x0 + 1, y0) * tx;
        const float b = at(x0, y0 + 1) * (1.0f - tx) + at(x0 + 1, y0 + 1) * tx;
        return t * (1.0f - ty) + b * ty;
    };

    for (uint32_t y = 0; y < h; ++y) {
        const double dy = (double(y) + 0.5 - cy) / norm;
        for (uint32_t x = 0; x < w; ++x) {
            const double dx = (double(x) + 0.5 - cx) / norm;
            const double r2 = dx * dx + dy * dy;
            const double dscale = (1.0 - k1 + k1 * r2);
            const double gain = 1.0 / std::max(0.25, 1.0 + v1 * r2);

            const double gx = cx + dx * dscale * norm;
            const double gy = cy + dy * dscale * norm;
            const double rx = cx + dx * dscale * tca_r * norm;
            const double ry = cy + dy * dscale * tca_r * norm;
            const double bx = cx + dx * dscale * tca_b * norm;
            const double by = cy + dy * dscale * tca_b * norm;

            float* dst = frame.data.data() + (size_t(y) * w + x) * ch;
            dst[0] = float(sample_ch(rx, ry, 0) * gain);
            dst[1] = float(sample_ch(gx, gy, 1) * gain);
            dst[2] = float(sample_ch(bx, by, 2) * gain);
            if (ch == 4) dst[3] = 1.0f;
        }
    }
}

void apply_host_cut(spkwin_float_frame& frame, const spkwin_decode_options& opts) {
    if (!opts.has_cut) return;
    const double cx0 = opts.cut_x, cy0 = opts.cut_y;
    const double cw = std::min(opts.cut_w, 1.0 - cx0);
    const double ch = std::min(opts.cut_h, 1.0 - cy0);

    const uint32_t px0 = uint32_t(std::floor(cx0 * frame.width));
    const uint32_t py0 = uint32_t(std::floor(cy0 * frame.height));
    const uint32_t nw = std::max<uint32_t>(1, std::min<uint32_t>(frame.width - px0, uint32_t(std::lround(cw * frame.width))));
    const uint32_t nh = std::max<uint32_t>(1, std::min<uint32_t>(frame.height - py0, uint32_t(std::lround(ch * frame.height))));
    if (px0 == 0 && py0 == 0 && nw == frame.width && nh == frame.height) return;

    std::vector<float> cropped(size_t(nw) * nh * frame.channels);
    for (uint32_t y = 0; y < nh; ++y) {
        std::memcpy(
            cropped.data() + size_t(y) * nw * frame.channels,
            frame.data.data() + (size_t(py0 + y) * frame.width + px0) * frame.channels,
            size_t(nw) * frame.channels * sizeof(float));
    }
    frame.width = nw;
    frame.height = nh;
    frame.data = std::move(cropped);
}

// --- Repair pass (port of RepairPass.swift: Poisson/SOR membrane fill) ---

constexpr float kRepairFloor = 1e-4f;
constexpr float kRepairTol = 1e-5f;

inline float enc_log(float v) { return std::log(std::max(v, 0.0f) + kRepairFloor); }
inline float dec_exp(float e) { return std::max(std::exp(e) - kRepairFloor, 0.0f); }

struct RepairPlaced {
    std::vector<std::array<double, 2>> pts;
    double radius = 0;
    double min_x = 0, min_y = 0, max_x = 0, max_y = 0;
    bool is_spot = true;

    double distance(double x, double y) const {
        if (is_spot || pts.size() < 2) {
            return std::hypot(x - pts[0][0], y - pts[0][1]);
        }
        double best = 1e18;
        for (size_t s = 0; s + 1 < pts.size(); ++s) {
            const double ax = pts[s][0], ay = pts[s][1];
            const double bx = pts[s + 1][0], by = pts[s + 1][1];
            const double abx = bx - ax, aby = by - ay;
            const double d2 = abx * abx + aby * aby;
            const double t = d2 > 1e-12 ? std::clamp(((x - ax) * abx + (y - ay) * aby) / d2, 0.0, 1.0) : 0.0;
            best = std::min(best, std::hypot(x - (ax + t * abx), y - (ay + t * aby)));
        }
        return best;
    }
};

void heal_single_repair(const spkwin_repair_spot& r, spkwin_float_frame& frame) {
    const uint32_t w = frame.width, h = frame.height, ch = frame.channels;
    const double dim = double(std::min(w, h));
    const double R = double(r.radius) * dim;
    if (!(R > 0.05)) return;

    RepairPlaced shape;
    shape.radius = R;
    const double p0x = double(r.x0) * w, p0y = double(r.y0) * h;
    const double p1x = double(r.x1) * w, p1y = double(r.y1) * h;
    shape.pts.push_back({p0x, p0y});
    if (std::hypot(p1x - p0x, p1y - p0y) > 0.25) {
        shape.pts.push_back({p1x, p1y});
        shape.is_spot = false;
    }
    shape.min_x = std::min(p0x, p1x) - R;
    shape.max_x = std::max(p0x, p1x) + R;
    shape.min_y = std::min(p0y, p1y) - R;
    shape.max_y = std::max(p0y, p1y) + R;

    const int x0 = std::max(0, int(std::floor(shape.min_x - 2.0)));
    const int y0 = std::max(0, int(std::floor(shape.min_y - 2.0)));
    const int x1 = std::min(int(w), int(std::ceil(shape.max_x + 2.0)) + 1);
    const int y1 = std::min(int(h), int(std::ceil(shape.max_y + 2.0)) + 1);
    if (x1 <= x0 || y1 <= y0) return;

    const int bw = x1 - x0, bh = y1 - y0;
    std::vector<uint8_t> state(size_t(bw) * bh, 0);
    std::vector<float> alpha(size_t(bw) * bh, 0.0f);
    bool any = false;
    for (int j = 0; j < bh; ++j) {
        for (int i = 0; i < bw; ++i) {
            const double cx = double(x0 + i) + 0.5, cy = double(y0 + j) + 0.5;
            const float a = float(std::clamp(R + 0.5 - shape.distance(cx, cy), 0.0, 1.0));
            if (a > 0.0f) {
                state[size_t(j) * bw + i] = 1;
                alpha[size_t(j) * bw + i] = a;
                any = true;
            }
        }
    }
    if (!any) return;

    std::vector<int> boundary;
    for (int j = 0; j < bh; ++j) {
        for (int i = 0; i < bw; ++i) {
            if (state[size_t(j) * bw + i] != 0) continue;
            const bool n = (i > 0 && state[size_t(j) * bw + i - 1] == 1) ||
                           (i + 1 < bw && state[size_t(j) * bw + i + 1] == 1) ||
                           (j > 0 && state[size_t(j - 1) * bw + i] == 1) ||
                           (j + 1 < bh && state[size_t(j + 1) * bw + i] == 1);
            if (n) {
                state[size_t(j) * bw + i] = 2;
                boundary.push_back(j * bw + i);
            }
        }
    }
    if (boundary.empty()) return;

    bool use_shift = r.has_shift != 0;
    const double dx = double(r.shift_x) * w, dy = double(r.shift_y) * h;
    if (use_shift) {
        for (int k = 0; k < bw * bh; ++k) {
            if (state[k] == 0) continue;
            const double sx = double(x0 + (k % bw)) + 0.5 + dx;
            const double sy = double(y0 + (k / bw)) + 0.5 + dy;
            if (sx < 0.5 || sy < 0.5 || sx > double(w) - 0.5 || sy > double(h) - 0.5) {
                use_shift = false;
                break;
            }
        }
    }

    const std::vector<float> src = frame.data;
    std::vector<std::array<float, 3>> g(size_t(bw) * bh, {0.0f, 0.0f, 0.0f});
    std::vector<std::array<float, 3>> hh(size_t(bw) * bh, {0.0f, 0.0f, 0.0f});

    for (int k = 0; k < bw * bh; ++k) {
        if (state[k] == 0) continue;
        const int i = k % bw, j = k / bw;
        if (use_shift) {
            float srgb[3];
            sample_bilinear_clamped(src.data(), w, h, ch, double(x0 + i) + 0.5 + dx, double(y0 + j) + 0.5 + dy, srgb);
            g[k] = {enc_log(srgb[0]), enc_log(srgb[1]), enc_log(srgb[2])};
        }
        if (state[k] == 2) {
            const float* p = src.data() + (size_t(y0 + j) * w + (x0 + i)) * ch;
            hh[k] = {enc_log(p[0]) - g[k][0], enc_log(p[1]) - g[k][1], enc_log(p[2]) - g[k][2]};
        }
    }

    std::array<float, 3> mean{0.0f, 0.0f, 0.0f};
    for (int k : boundary) {
        for (int c = 0; c < 3; ++c) mean[c] += hh[k][c];
    }
    for (int c = 0; c < 3; ++c) mean[c] /= float(boundary.size());

    std::vector<int> domain;
    domain.reserve(size_t(bw) * bh);
    for (int k = 0; k < bw * bh; ++k) {
        if (state[k] != 1) continue;
        domain.push_back(k);
        const int i = k % bw, j = k / bw;
        std::array<float, 3> sum{0.0f, 0.0f, 0.0f};
        float wsum = 0.0f;
        const int dirs[4][2] = {{1, 0}, {-1, 0}, {0, 1}, {0, -1}};
        for (const auto& d : dirs) {
            int ii = i + d[0], jj = j + d[1];
            float steps = 1.0f;
            while (ii >= 0 && jj >= 0 && ii < bw && jj < bh) {
                const uint8_t st = state[size_t(jj) * bw + ii];
                if (st == 2) {
                    const auto& bhv = hh[size_t(jj) * bw + ii];
                    for (int c = 0; c < 3; ++c) sum[c] += bhv[c] / steps;
                    wsum += 1.0f / steps;
                    break;
                }
                if (st == 0) break;
                ii += d[0]; jj += d[1]; steps += 1.0f;
            }
        }
        for (int c = 0; c < 3; ++c) hh[k][c] = wsum > 0.0f ? sum[c] / wsum : mean[c];
    }

    const double width2 = 2.0 * R + 2.0;
    const float omega = float(2.0 / (1.0 + std::sin(3.14159265358979323846 / (width2 + 1.0))));
    const int max_iter = std::min(4 * int(std::ceil(width2)) + 64, 4000);
    for (int it = 0; it < max_iter; ++it) {
        float change = 0.0f;
        for (int k : domain) {
            const int i = k % bw, j = k / bw;
            std::array<float, 3> sum{0.0f, 0.0f, 0.0f};
            float n = 0.0f;
            auto add = [&](int nk) {
                for (int c = 0; c < 3; ++c) sum[c] += hh[nk][c];
                n += 1.0f;
            };
            if (i > 0 && state[k - 1] != 0) add(k - 1);
            if (i + 1 < bw && state[k + 1] != 0) add(k + 1);
            if (j > 0 && state[k - bw] != 0) add(k - bw);
            if (j + 1 < bh && state[k + bw] != 0) add(k + bw);
            if (n <= 0.0f) continue;
            for (int c = 0; c < 3; ++c) {
                const float next = hh[k][c] + omega * (sum[c] / n - hh[k][c]);
                change = std::max(change, std::fabs(next - hh[k][c]));
                hh[k][c] = next;
            }
        }
        if (change < kRepairTol) break;
    }

    for (int k : domain) {
        const int i = k % bw, j = k / bw;
        float* p = frame.data.data() + (size_t(y0 + j) * w + (x0 + i)) * ch;
        const float a = alpha[k];
        for (int c = 0; c < 3; ++c) {
            p[c] = a * dec_exp(g[k][c] + hh[k][c]) + (1.0f - a) * p[c];
        }
    }
}

}  // namespace

extern "C" {

SPKWIN_API spkwin_status spkwin_probe_file(const char* path_utf8, spkwin_probe_info* out_info, char** out_error) noexcept {
    try {
        if (!path_utf8 || !out_info) return SPKWIN_ERR_USER;
        const auto p = spkhost::utf8_path(path_utf8);
        spkhost::Probe probe;
        std::string err;
        if (spkhost::probe_file(p, probe, err)) {
            fill_probe_info(probe, out_info);
            return SPKWIN_OK;
        }
        // Fallback to WIC (HEIC, WebP, BMP, etc.)
        std::vector<uint8_t> dummy_rgba;
        std::vector<float> dummy_f;
        uint32_t w = 0, h = 0;
        std::string wic_err;
        if (wic_probe_and_decode(p, 64, true, dummy_rgba, dummy_f, w, h, wic_err)) {
            std::memset(out_info, 0, sizeof(*out_info));
            // Re-query full dimensions from WIC directly
            ComScope com;
            ComPtr<IWICImagingFactory> factory;
            ComPtr<IWICBitmapDecoder> dec;
            ComPtr<IWICBitmapFrameDecode> fr;
            if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(factory.put()))) &&
                SUCCEEDED(factory->CreateDecoderFromFilename(p.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnLoad, dec.put())) &&
                SUCCEEDED(dec->GetFrame(0, fr.put()))) {
                UINT fw = 0, fh = 0;
                fr->GetSize(&fw, &fh);
                out_info->orientation = wic_orientation(fr.ptr);
                if (out_info->orientation >= 5) std::swap(fw, fh);
                out_info->width = fw;
                out_info->height = fh;
            } else {
                out_info->width = w;
                out_info->height = h;
                out_info->orientation = 1;
            }
            std::snprintf(out_info->kind, sizeof(out_info->kind), "wic");
            return SPKWIN_OK;
        }
        spkwin::set_err(out_error, err.empty() ? wic_err : err);
        return SPKWIN_ERR_FILE;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_thumbnail_rgba8(const char* path_utf8, uint32_t max_long_edge,
                                                uint8_t** out_rgba8, uint32_t* out_w, uint32_t* out_h,
                                                char** out_source, char** out_error) noexcept {
    try {
        if (!path_utf8 || !out_rgba8 || !out_w || !out_h) return SPKWIN_ERR_USER;
        *out_rgba8 = nullptr;
        *out_w = 0;
        *out_h = 0;
        const auto p = spkhost::utf8_path(path_utf8);
        spkhost::Rgba8 img;
        std::string source, err;
        const uint32_t edge = max_long_edge == 0 ? 512u : max_long_edge;
        if (!spkhost::thumbnail(p, edge, img, source, err)) {
            std::vector<uint8_t> wic_rgba;
            std::vector<float> dummy_f;
            uint32_t w = 0, h = 0;
            std::string wic_err;
            if (!wic_probe_and_decode(p, edge, true, wic_rgba, dummy_f, w, h, wic_err)) {
                spkwin::set_err(out_error, err.empty() ? wic_err : err);
                return SPKWIN_ERR_FILE;
            }
            img.width = w;
            img.height = h;
            img.rgba = std::move(wic_rgba);
            source = "wic";
        }
        uint8_t* buf = static_cast<uint8_t*>(std::malloc(img.rgba.size()));
        if (!buf) {
            spkwin::set_err(out_error, "out of memory for thumbnail");
            return SPKWIN_ERR_INTERNAL;
        }
        std::memcpy(buf, img.rgba.data(), img.rgba.size());
        *out_rgba8 = buf;
        *out_w = img.width;
        *out_h = img.height;
        if (out_source) *out_source = spkwin::dup_cstr(source);
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_float_frame_resample(
    spkwin_float_frame* frame, uint32_t width, uint32_t height,
    const float output_to_source[9], char** out_error) noexcept {
    try {
        if (!frame || !output_to_source || width == 0 || height == 0 || !frame->width || !frame->height ||
            std::max(width, height) > std::max(frame->width, frame->height) ||
            std::min(width, height) > std::min(frame->width, frame->height)) return SPKWIN_ERR_USER;
        for (int i = 0; i < 9; ++i)
            if (!std::isfinite(output_to_source[i])) return SPKWIN_ERR_USER;

        const auto* m = output_to_source;
        const uint32_t sw = frame->width, sh = frame->height, channels = frame->channels;
        std::vector<float> pixels(size_t(width) * height * channels);
        for (uint32_t y = 0; y < height; ++y) {
            const double v = (y + 0.5) / height;
            for (uint32_t x = 0; x < width; ++x) {
                const double u = (x + 0.5) / width;
                const double z = m[6] * u + m[7] * v + m[8];
                if (std::abs(z) < 1e-12) return SPKWIN_ERR_USER;
                const double sx = std::clamp(((m[0] * u + m[1] * v + m[2]) / z) * sw - 0.5, 0.0, double(sw - 1));
                const double sy = std::clamp(((m[3] * u + m[4] * v + m[5]) / z) * sh - 0.5, 0.0, double(sh - 1));
                const uint32_t x0 = uint32_t(sx), y0 = uint32_t(sy);
                const uint32_t x1 = std::min(x0 + 1, sw - 1), y1 = std::min(y0 + 1, sh - 1);
                const float fx = float(sx - x0), fy = float(sy - y0);
                const float* a = frame->data.data() + (size_t(y0) * sw + x0) * channels;
                const float* b = frame->data.data() + (size_t(y0) * sw + x1) * channels;
                const float* c = frame->data.data() + (size_t(y1) * sw + x0) * channels;
                const float* d = frame->data.data() + (size_t(y1) * sw + x1) * channels;
                float* out = pixels.data() + (size_t(y) * width + x) * channels;
                for (uint32_t channel = 0; channel < channels; ++channel)
                    out[channel] = std::lerp(std::lerp(a[channel], b[channel], fx), std::lerp(c[channel], d[channel], fx), fy);
            }
        }
        frame->data = std::move(pixels);
        frame->width = width;
        frame->height = height;
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_decode_frame(const char* path_utf8, const spkwin_decode_options* opts,
                                             spkwin_float_frame** out_frame, spkwin_probe_info* out_info,
                                             char** out_error) noexcept {
    try {
        if (!path_utf8 || !out_frame) return SPKWIN_ERR_USER;
        *out_frame = nullptr;
        const auto p = spkhost::utf8_path(path_utf8);
        spkhost::DecodeOptions dopt;
        if (opts) {
            dopt.raw_mode = opts->raw_headroom ? "headroom" : "compatible16";
            if (opts->has_custom_wb) {
                dopt.temperature_k = opts->temperature_k;
                dopt.tint = opts->tint;
            }
        }
        spkhost::FloatImage decoded;
        spkhost::Probe probe;
        std::string err;
        if (!spkhost::decode_linear_prophoto(p, dopt, decoded, probe, err)) {
            std::vector<uint8_t> dummy_rgba;
            std::string wic_err;
            if (!wic_probe_and_decode(p, 0, false, dummy_rgba, decoded.rgb, decoded.width, decoded.height, wic_err)) {
                spkwin::set_err(out_error, err.empty() ? wic_err : err);
                return SPKWIN_ERR_FILE;
            }
            probe.width = decoded.width;
            probe.height = decoded.height;
            probe.kind = spkhost::FileKind::Unknown;
            probe.metadata.orientation = 1;
        }

        if (opts && opts->has_cut &&
            (!std::isfinite(opts->cut_x) || !std::isfinite(opts->cut_y) ||
             !std::isfinite(opts->cut_w) || !std::isfinite(opts->cut_h) ||
             opts->cut_x < 0 || opts->cut_x >= 1 || opts->cut_y < 0 || opts->cut_y >= 1 ||
             opts->cut_w <= 0 || opts->cut_h <= 0)) {
            spkwin::set_err(out_error, "invalid host cut rectangle");
            return SPKWIN_ERR_USER;
        }

        auto fr = std::make_unique<spkwin_float_frame>();
        fr->width = decoded.width;
        fr->height = decoded.height;
        fr->channels = 3;
        fr->data = std::move(decoded.rgb);

        if (opts && opts->apply_lens_custom) apply_custom_lens(*fr, *opts);
        if (opts && opts->has_cut) apply_host_cut(*fr, *opts);

        if (out_info) fill_probe_info(probe, out_info);
        *out_frame = fr.release();
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_create_float_frame(uint32_t width, uint32_t height, uint32_t channels,
                                                   const float* rgb_data, spkwin_float_frame** out_frame) noexcept {
    try {
        if (!out_frame || width == 0 || height == 0 || (channels != 3 && channels != 4) || !rgb_data) {
            return SPKWIN_ERR_USER;
        }
        auto* fr = new spkwin_float_frame();
        fr->width = width;
        fr->height = height;
        fr->channels = channels;
        fr->data.assign(rgb_data, rgb_data + size_t(width) * height * channels);
        *out_frame = fr;
        return SPKWIN_OK;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API void spkwin_float_frame_info(const spkwin_float_frame* frame, uint32_t* out_w, uint32_t* out_h,
                                        uint32_t* out_channels) noexcept {
    if (!frame) return;
    if (out_w) *out_w = frame->width;
    if (out_h) *out_h = frame->height;
    if (out_channels) *out_channels = frame->channels;
}

SPKWIN_API const float* spkwin_float_frame_data(const spkwin_float_frame* frame) noexcept {
    return frame ? frame->data.data() : nullptr;
}

SPKWIN_API void spkwin_float_frame_free(spkwin_float_frame* frame) noexcept {
    delete frame;
}

SPKWIN_API spkwin_status spkwin_compose_half_frame(const spkwin_float_frame* a, const spkwin_float_frame* b,
                                                   const spkwin_half_frame_options* opts,
                                                   spkwin_float_frame** out_frame, char** out_error) noexcept {
    try {
        if (!a || !b || !out_frame) {
            spkwin::set_err(out_error, "invalid half-frame input");
            return SPKWIN_ERR_USER;
        }
        const spkwin_half_frame_options o = opts ? *opts : spkwin_half_frame_options{};
        const bool vert = o.vertical != 0;
        const float gap_ratio = std::clamp(o.gap_ratio, 0.0f, 0.25f);
        const float ga = std::pow(2.0f, o.exposure_a_ev);
        const float gb = std::pow(2.0f, o.exposure_b_ev);

        // Fit both halves into a unified cell dimension so the film-strip pair forms a single clean aspect.
        const uint32_t cell_w = std::max(a->width, b->width);
        const uint32_t cell_h = std::max(a->height, b->height);
        const uint32_t gap = uint32_t(std::lround(gap_ratio * float(std::max(cell_w, cell_h))));
        const uint32_t out_w = vert ? cell_w : (cell_w * 2 + gap);
        const uint32_t out_h = vert ? (cell_h * 2 + gap) : cell_h;

        auto* fr = new spkwin_float_frame();
        fr->width = out_w;
        fr->height = out_h;
        fr->channels = 3;
        fr->data.assign(size_t(out_w) * out_h * 3, o.septum_level);

        auto blit_half = [&](const spkwin_float_frame* src, uint32_t ox, uint32_t oy, float gain) {
            const double scale = std::min(double(cell_w) / src->width, double(cell_h) / src->height);
            const uint32_t dw = std::max<uint32_t>(1, uint32_t(std::lround(src->width * scale)));
            const uint32_t dh = std::max<uint32_t>(1, uint32_t(std::lround(src->height * scale)));
            const uint32_t px = ox + (cell_w - dw) / 2;
            const uint32_t py = oy + (cell_h - dh) / 2;
            for (uint32_t y = 0; y < dh; ++y) {
                const double sy = (double(y) + 0.5) / double(dh) * double(src->height);
                for (uint32_t x = 0; x < dw; ++x) {
                    const double sx = (double(x) + 0.5) / double(dw) * double(src->width);
                    float rgb[3];
                    sample_bilinear_clamped(src->data.data(), src->width, src->height, src->channels, sx, sy, rgb);
                    float* d = fr->data.data() + (size_t(py + y) * out_w + (px + x)) * 3;
                    d[0] = rgb[0] * gain;
                    d[1] = rgb[1] * gain;
                    d[2] = rgb[2] * gain;
                }
            }
        };

        blit_half(a, 0, 0, ga);
        blit_half(b, vert ? 0 : (cell_w + gap), vert ? (cell_h + gap) : 0, gb);
        *out_frame = fr;
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_compose_double_exposure(const spkwin_float_frame* a, const spkwin_float_frame* b,
                                                        const spkwin_double_exposure_options* opts,
                                                        spkwin_float_frame** out_frame, char** out_error) noexcept {
    try {
        if (!a || !b || !out_frame) {
            spkwin::set_err(out_error, "invalid double-exposure input");
            return SPKWIN_ERR_USER;
        }
        const spkwin_double_exposure_options o = opts ? *opts : spkwin_double_exposure_options{SPKWIN_DOUBLE_ADDITIVE, 0.5f, 0.0f, 0.0f, 1.0f};
        const float bal = std::clamp(o.balance, 0.0f, 1.0f);
        const float wa = 2.0f * (1.0f - bal);
        const float wb = 2.0f * bal;
        const float scale_b = o.scale_b > 0.05f ? o.scale_b : 1.0f;

        const uint32_t w = a->width, h = a->height;
        auto* fr = new spkwin_float_frame();
        fr->width = w;
        fr->height = h;
        fr->channels = 3;
        fr->data.resize(size_t(w) * h * 3);

        for (uint32_t y = 0; y < h; ++y) {
            const double sy = ((double(y) + 0.5) / double(h) - 0.5 - double(o.offset_y)) / double(scale_b) + 0.5;
            for (uint32_t x = 0; x < w; ++x) {
                const double sx = ((double(x) + 0.5) / double(w) - 0.5 - double(o.offset_x)) / double(scale_b) + 0.5;
                const float* pa = a->data.data() + (size_t(y) * w + x) * a->channels;
                float pb[3] = {0.0f, 0.0f, 0.0f};
                if (sx >= 0.0 && sx <= 1.0 && sy >= 0.0 && sy <= 1.0) {
                    sample_bilinear_clamped(b->data.data(), b->width, b->height, b->channels,
                                            sx * b->width, sy * b->height, pb);
                }
                float* d = fr->data.data() + (size_t(y) * w + x) * 3;
                for (int c = 0; c < 3; ++c) {
                    const float va = std::max(0.0f, pa[c]);
                    const float vb = std::max(0.0f, pb[c]);
                    switch (o.blend_mode) {
                        case SPKWIN_DOUBLE_WEIGHTED:
                            d[c] = (1.0f - bal) * va + bal * vb;
                            break;
                        case SPKWIN_DOUBLE_SCREEN: {
                            const float ta = va / (1.0f + va);
                            const float tb = vb / (1.0f + vb);
                            const float s = 1.0f - (1.0f - ta * (1.0f - bal + 0.5f)) * (1.0f - tb * (bal + 0.5f));
                            d[c] = s / std::max(1.0f - s, 1e-4f);
                            break;
                        }
                        case SPKWIN_DOUBLE_MULTIPLY: {
                            const float mixed = va * vb * (1.0f / 0.18f);
                            d[c] = (1.0f - bal) * va + bal * mixed;
                            break;
                        }
                        case SPKWIN_DOUBLE_ADDITIVE:
                        default:
                            d[c] = 0.5f * (wa * va + wb * vb);
                            break;
                    }
                }
            }
        }
        *out_frame = fr;
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_apply_spot_repairs(spkwin_float_frame* frame,
                                                   const spkwin_repair_spot* spots, uint32_t count,
                                                   char** out_error) noexcept {
    try {
        if (!frame || frame->data.empty()) {
            spkwin::set_err(out_error, "invalid frame for repair");
            return SPKWIN_ERR_USER;
        }
        if (!spots || count == 0) return SPKWIN_OK;
        for (uint32_t i = 0; i < count; ++i) {
            heal_single_repair(spots[i], *frame);
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

}  // extern "C"
