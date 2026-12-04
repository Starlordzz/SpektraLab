#include "internal.hpp"

#include <wincodec.h>
#include <objbase.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstring>
#include <exception>
#include <vector>

#include "platform.hpp"

extern "C" unsigned char* stbi_zlib_compress(unsigned char* data, int data_len, int* out_len, int quality);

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

constexpr double kPiD = 3.14159265358979323846;

inline uint16_t clamp16(float v) {
    if (std::isnan(v)) return 0u;
    return uint16_t(std::clamp(v, 0.0f, 1.0f) * 65535.0f + 0.5f);
}

inline void sample_rgba16_bilinear(const uint16_t* src, uint32_t w, uint32_t h, double u, double v, uint16_t out[4]) {
    const double fx = u * double(w) - 0.5;
    const double fy = v * double(h) - 0.5;
    const int64_t x0 = static_cast<int64_t>(std::floor(fx));
    const int64_t y0 = static_cast<int64_t>(std::floor(fy));
    const double tx = fx - double(x0), ty = fy - double(y0);
    auto at = [&](int64_t ix, int64_t iy) -> const uint16_t* {
        const uint32_t cx = uint32_t(std::clamp<int64_t>(ix, 0, int64_t(w) - 1));
        const uint32_t cy = uint32_t(std::clamp<int64_t>(iy, 0, int64_t(h) - 1));
        return src + (size_t(cy) * w + cx) * 4u;
    };
    const uint16_t* p00 = at(x0, y0);
    const uint16_t* p10 = at(x0 + 1, y0);
    const uint16_t* p01 = at(x0, y0 + 1);
    const uint16_t* p11 = at(x0 + 1, y0 + 1);
    for (int c = 0; c < 3; ++c) {
        const double top = double(p00[c]) * (1.0 - tx) + double(p10[c]) * tx;
        const double bot = double(p01[c]) * (1.0 - tx) + double(p11[c]) * tx;
        out[c] = uint16_t(std::clamp(top * (1.0 - ty) + bot * ty, 0.0, 65535.0) + 0.5);
    }
    out[3] = 65535u;
}

void apply_geometry_and_resize_p3(
    std::vector<uint16_t>& p3_rgba16, uint32_t& w, uint32_t& h,
    float crop_x, float crop_y, float crop_w, float crop_h,
    float straighten_deg, int32_t rotate_steps, int32_t flip_h, int32_t flip_v,
    uint32_t max_long_edge) {
    const float cx = std::clamp(crop_x, 0.0f, 0.999f);
    const float cy = std::clamp(crop_y, 0.0f, 0.999f);
    const float cw = std::min(std::max(crop_w, 0.001f), 1.0f - cx);
    const float ch = std::min(std::max(crop_h, 0.001f), 1.0f - cy);
    const int rot = ((rotate_steps % 4) + 4) % 4;
    const bool identity_geom = (cx == 0.0f && cy == 0.0f && cw == 1.0f && ch == 1.0f &&
                                std::fabs(straighten_deg) < 1e-4f && rot == 0 && flip_h == 0 && flip_v == 0);

    const uint32_t ori_w = (rot & 1) ? h : w;
    const uint32_t ori_h = (rot & 1) ? w : h;
    uint32_t out_w = std::max<uint32_t>(1u, uint32_t(std::lround(double(ori_w) * cw)));
    uint32_t out_h = std::max<uint32_t>(1u, uint32_t(std::lround(double(ori_h) * ch)));

    if (max_long_edge > 0 && std::max(out_w, out_h) > max_long_edge) {
        const double scale = double(max_long_edge) / double(std::max(out_w, out_h));
        out_w = std::max<uint32_t>(1u, uint32_t(std::lround(out_w * scale)));
        out_h = std::max<uint32_t>(1u, uint32_t(std::lround(out_h * scale)));
    }
    if (identity_geom && out_w == w && out_h == h) return;

    const std::vector<uint16_t> src = std::move(p3_rgba16);
    p3_rgba16.resize(size_t(out_w) * out_h * 4u);
    const double rad = double(straighten_deg) * (kPiD / 180.0);
    const double cs = std::cos(-rad), sn = std::sin(-rad);

    for (uint32_t y = 0; y < out_h; ++y) {
        const double ny = (double(y) + 0.5) / double(out_h);
        for (uint32_t x = 0; x < out_w; ++x) {
            const double nx = (double(x) + 0.5) / double(out_w);
            double u = cx + nx * cw;
            double v = cy + ny * ch;
            if (std::fabs(rad) > 1e-6) {
                const double px = (u - 0.5) * double(ori_w);
                const double py = (v - 0.5) * double(ori_h);
                u = (cs * px - sn * py) / double(ori_w) + 0.5;
                v = (sn * px + cs * py) / double(ori_h) + 0.5;
            }
            if (flip_h) u = 1.0 - u;
            if (flip_v) v = 1.0 - v;
            double su = u, sv = v;
            if (rot == 1) { su = v; sv = 1.0 - u; }
            else if (rot == 2) { su = 1.0 - u; sv = 1.0 - v; }
            else if (rot == 3) { su = 1.0 - v; sv = u; }

            uint16_t* d = p3_rgba16.data() + (size_t(y) * out_w + x) * 4u;
            if (su < 0.0 || su > 1.0 || sv < 0.0 || sv > 1.0) {
                d[0] = d[1] = d[2] = 0u;
                d[3] = 65535u;
            } else {
                sample_rgba16_bilinear(src.data(), w, h, su, sv, d);
            }
        }
    }
    w = out_w;
    h = out_h;
}

void blend_watermark_p3(std::vector<uint16_t>& p3_rgba16, uint32_t w, uint32_t h,
                        const uint8_t* wm_rgba8, uint32_t wm_w, uint32_t wm_h) {
    if (!wm_rgba8 || wm_w == 0 || wm_h == 0 || w == 0 || h == 0) return;
    for (uint32_t y = 0; y < h; ++y) {
        const double sy = ((double(y) + 0.5) / double(h)) * double(wm_h) - 0.5;
        const uint32_t iy0 = uint32_t(std::clamp<int64_t>(int64_t(std::floor(sy)), 0, int64_t(wm_h) - 1));
        const uint32_t iy1 = std::min(wm_h - 1, iy0 + 1);
        const float fy = float(sy - std::floor(sy));
        for (uint32_t x = 0; x < w; ++x) {
            const double sx = ((double(x) + 0.5) / double(w)) * double(wm_w) - 0.5;
            const uint32_t ix0 = uint32_t(std::clamp<int64_t>(int64_t(std::floor(sx)), 0, int64_t(wm_w) - 1));
            const uint32_t ix1 = std::min(wm_w - 1, ix0 + 1);
            const float fx = float(sx - std::floor(sx));

            auto sample_wm = [&](int c) -> float {
                const float c00 = float(wm_rgba8[(size_t(iy0) * wm_w + ix0) * 4u + c]) / 255.0f;
                const float c10 = float(wm_rgba8[(size_t(iy0) * wm_w + ix1) * 4u + c]) / 255.0f;
                const float c01 = float(wm_rgba8[(size_t(iy1) * wm_w + ix0) * 4u + c]) / 255.0f;
                const float c11 = float(wm_rgba8[(size_t(iy1) * wm_w + ix1) * 4u + c]) / 255.0f;
                return (c00 * (1.0f - fx) + c10 * fx) * (1.0f - fy) + (c01 * (1.0f - fx) + c11 * fx) * fy;
            };
            const float a = sample_wm(3);
            if (a <= 0.001f) continue;
            uint16_t* dst = p3_rgba16.data() + (size_t(y) * w + x) * 4u;
            for (int c = 0; c < 3; ++c) {
                const float bg = float(dst[c]) / 65535.0f;
                const float fg = sample_wm(c);
                dst[c] = clamp16(fg * a + bg * (1.0f - a));
            }
        }
    }
}

void put_be32(std::vector<uint8_t>& out, uint32_t v) {
    out.push_back(uint8_t(v >> 24));
    out.push_back(uint8_t(v >> 16));
    out.push_back(uint8_t(v >> 8));
    out.push_back(uint8_t(v));
}

uint32_t png_crc32(const uint8_t* d, size_t n) {
    static const auto table = [] {
        std::array<uint32_t, 256> values{};
        for (uint32_t i = 0; i < values.size(); ++i) {
            uint32_t c = i;
            for (int k = 0; k < 8; ++k) c = (c & 1u) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            values[i] = c;
        }
        return values;
    }();
    uint32_t crc = 0xFFFFFFFFu;
    for (size_t i = 0; i < n; ++i) crc = table[(crc ^ d[i]) & 0xFFu] ^ (crc >> 8);
    return ~crc;
}

void set_png_resolution(std::vector<uint8_t>& png, uint32_t dpi) {
    if (dpi == 0 || png.size() < 33) return;
    const auto pixels_per_metre = uint32_t(std::lround(std::min(dpi, 65535u) / 0.0254));
    std::vector<uint8_t> body{'p', 'H', 'Y', 's'};
    put_be32(body, pixels_per_metre);
    put_be32(body, pixels_per_metre);
    body.push_back(1); // metres
    std::vector<uint8_t> chunk;
    put_be32(chunk, 9);
    chunk.insert(chunk.end(), body.begin(), body.end());
    put_be32(chunk, png_crc32(body.data(), body.size()));

    for (size_t pos = 33; pos + 12 <= png.size();) {
        const auto* start = png.data() + pos;
        const size_t length = (uint32_t(start[0]) << 24) | (uint32_t(start[1]) << 16) |
                              (uint32_t(start[2]) << 8) | start[3];
        if (length > png.size() - pos - 12 || std::memcmp(start + 4, "IDAT", 4) == 0) break;
        if (std::memcmp(start + 4, "pHYs", 4) == 0) {
            png.erase(png.begin() + pos, png.begin() + pos + length + 12);
            break;
        }
        pos += length + 12;
    }
    png.insert(png.begin() + 33, chunk.begin(), chunk.end());
}

void set_jpeg_resolution(std::vector<uint8_t>& jpg, uint32_t dpi) {
    if (dpi == 0) return;
    const uint16_t density = uint16_t(std::min(dpi, 65535u));
    for (size_t pos = 2; pos + 4 <= jpg.size() && jpg[pos] == 0xff;) {
        if (jpg[pos + 1] == 0xda) break;
        const size_t length = (uint16_t(jpg[pos + 2]) << 8) | jpg[pos + 3];
        if (length < 2 || length > jpg.size() - pos - 2) break;
        if (jpg[pos + 1] == 0xe0 && length >= 16 && std::memcmp(jpg.data() + pos + 4, "JFIF", 5) == 0) {
            jpg[pos + 11] = 1; // dots per inch
            jpg[pos + 12] = jpg[pos + 14] = uint8_t(density >> 8);
            jpg[pos + 13] = jpg[pos + 15] = uint8_t(density);
            return;
        }
        pos += length + 2;
    }
}

bool encode_png16_with_icc(const uint16_t* rgb16, uint32_t w, uint32_t h,
                           const std::vector<uint8_t>& icc,
                           const spkhost::Exif* exif,
                           std::vector<uint8_t>& out, std::string& error) {
    ComScope com;
    ComPtr<IWICImagingFactory> factory;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(factory.put())))) {
        error = "WIC factory unavailable for PNG16";
        return false;
    }
    ComPtr<IStream> stream;
    if (FAILED(CreateStreamOnHGlobal(nullptr, TRUE, stream.put()))) {
        error = "CreateStreamOnHGlobal failed";
        return false;
    }
    ComPtr<IWICBitmapEncoder> enc;
    if (FAILED(factory->CreateEncoder(GUID_ContainerFormatPng, nullptr, enc.put())) ||
        FAILED(enc->Initialize(stream.ptr, WICBitmapEncoderNoCache))) {
        error = "WIC PNG16 encoder initialization failed";
        return false;
    }
    ComPtr<IWICBitmapFrameEncode> frame;
    if (FAILED(enc->CreateNewFrame(frame.put(), nullptr)) ||
        FAILED(frame->Initialize(nullptr)) ||
        FAILED(frame->SetSize(w, h))) {
        error = "WIC PNG16 frame setup failed";
        return false;
    }
    WICPixelFormatGUID pf = GUID_WICPixelFormat48bppRGB;
    frame->SetPixelFormat(&pf);
    const UINT stride = w * 6u;
    if (FAILED(frame->WritePixels(h, stride, stride * h, reinterpret_cast<BYTE*>(const_cast<uint16_t*>(rgb16)))) ||
        FAILED(frame->Commit()) ||
        FAILED(enc->Commit())) {
        error = "WIC PNG16 pixel write failed";
        return false;
    }

    HGLOBAL hg = nullptr;
    if (FAILED(GetHGlobalFromStream(stream.ptr, &hg)) || !hg) {
        error = "GetHGlobalFromStream failed";
        return false;
    }
    const SIZE_T sz = GlobalSize(hg);
    const uint8_t* raw = static_cast<const uint8_t*>(GlobalLock(hg));
    if (!raw || sz < 33) {
        if (raw) GlobalUnlock(hg);
        error = "WIC PNG16 stream empty";
        return false;
    }
    std::vector<uint8_t> png(raw, raw + sz);
    GlobalUnlock(hg);

    out.assign(png.begin(), png.begin() + 33);   // PNG sig + IHDR
    if (!icc.empty()) {
        int zlen = 0;
        unsigned char* z = stbi_zlib_compress(const_cast<unsigned char*>(icc.data()), int(icc.size()), &zlen, 8);
        if (!z) { error = "PNG16 ICC zlib compress failed"; return false; }
        std::vector<uint8_t> chunk = {'i', 'C', 'C', 'P'};
        const char* name = "ICC Profile";
        chunk.insert(chunk.end(), name, name + std::strlen(name));
        chunk.push_back(0);
        chunk.push_back(0);
        chunk.insert(chunk.end(), z, z + zlen);
        std::free(z);
        put_be32(out, uint32_t(chunk.size() - 4));
        out.insert(out.end(), chunk.begin(), chunk.end());
        put_be32(out, png_crc32(chunk.data(), chunk.size()));
    }
    if (exif) {
        std::vector<uint8_t> chunk = {'e', 'X', 'I', 'f'};
        const auto blk = spkhost::exif_block(*exif, w, h);
        chunk.insert(chunk.end(), blk.begin(), blk.end());
        put_be32(out, uint32_t(chunk.size() - 4));
        out.insert(out.end(), chunk.begin(), chunk.end());
        put_be32(out, png_crc32(chunk.data(), chunk.size()));
    }
    out.insert(out.end(), png.begin() + 33, png.end());
    return true;
}

bool encode_heif_wic(const uint8_t* rgb8, uint32_t w, uint32_t h, int quality,
                     std::vector<uint8_t>& out, std::string& error) {
    ComScope com;
    ComPtr<IWICImagingFactory> factory;
    if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(factory.put())))) {
        error = "WIC factory unavailable for HEIF";
        return false;
    }
    ComPtr<IWICBitmapEncoder> enc;
    HRESULT hr = factory->CreateEncoder(GUID_ContainerFormatHeif, nullptr, enc.put());
    if (FAILED(hr)) {
        error = "HEIF Image Extension encoder is not installed on this Windows system";
        return false;
    }
    ComPtr<IStream> stream;
    if (FAILED(CreateStreamOnHGlobal(nullptr, TRUE, stream.put())) ||
        FAILED(enc->Initialize(stream.ptr, WICBitmapEncoderNoCache))) {
        error = "WIC HEIF stream initialize failed";
        return false;
    }
    // WIC expects BGR24 for 8-bit HEIF
    std::vector<uint8_t> bgr(size_t(w) * h * 3u);
    for (size_t i = 0; i < size_t(w) * h; ++i) {
        bgr[i * 3 + 0] = rgb8[i * 3 + 2];
        bgr[i * 3 + 1] = rgb8[i * 3 + 1];
        bgr[i * 3 + 2] = rgb8[i * 3 + 0];
    }
    ComPtr<IWICBitmapFrameEncode> frame;
    ComPtr<IPropertyBag2> props;
    if (FAILED(enc->CreateNewFrame(frame.put(), props.put()))) {
        error = "WIC HEIF CreateNewFrame failed";
        return false;
    }
    if (props) {
        PROPBAG2 pb{};
        VARIANT v;
        VariantInit(&v);
        v.vt = VT_R4;
        v.fltVal = std::clamp(float(quality) / 100.0f, 0.1f, 1.0f);
        pb.pstrName = const_cast<LPOLESTR>(L"ImageQuality");
        props->Write(1, &pb, &v);
    }
    if (FAILED(frame->Initialize(props.ptr)) || FAILED(frame->SetSize(w, h))) {
        error = "WIC HEIF frame initialize failed";
        return false;
    }
    WICPixelFormatGUID pf = GUID_WICPixelFormat24bppBGR;
    frame->SetPixelFormat(&pf);
    if (FAILED(frame->WritePixels(h, w * 3u, UINT(bgr.size()), bgr.data())) ||
        FAILED(frame->Commit()) ||
        FAILED(enc->Commit())) {
        error = "WIC HEIF pixel commit failed (check Windows HEIF/HEVC extension)";
        return false;
    }
    HGLOBAL hg = nullptr;
    if (FAILED(GetHGlobalFromStream(stream.ptr, &hg)) || !hg) return false;
    const SIZE_T sz = GlobalSize(hg);
    const uint8_t* raw = static_cast<const uint8_t*>(GlobalLock(hg));
    out.assign(raw, raw + sz);
    GlobalUnlock(hg);
    return true;
}

void patch_tiff_dpi(std::vector<uint8_t>& tiff, uint32_t dpi) {
    if (dpi == 0 || tiff.size() < 32) return;
    // spkhost::encode_tiff writes IFD at offset 8, sorted tags, rational XResolution(282) & YResolution(283) pointing to 8-byte rationals {72, 1}.
    const uint16_t count = uint16_t(tiff[8]) | (uint16_t(tiff[9]) << 8);
    for (uint16_t i = 0; i < count; ++i) {
        const size_t at = 10 + size_t(i) * 12;
        if (at + 12 > tiff.size()) break;
        const uint16_t tag = uint16_t(tiff[at]) | (uint16_t(tiff[at + 1]) << 8);
        if (tag == 282 || tag == 283) {
            const uint32_t val_off = uint32_t(tiff[at + 8]) | (uint32_t(tiff[at + 9]) << 8) |
                                     (uint32_t(tiff[at + 10]) << 16) | (uint32_t(tiff[at + 11]) << 24);
            if (val_off + 8 <= tiff.size()) {
                tiff[val_off + 0] = uint8_t(dpi);
                tiff[val_off + 1] = uint8_t(dpi >> 8);
                tiff[val_off + 2] = uint8_t(dpi >> 16);
                tiff[val_off + 3] = uint8_t(dpi >> 24);
                tiff[val_off + 4] = 1; tiff[val_off + 5] = 0; tiff[val_off + 6] = 0; tiff[val_off + 7] = 0;
            }
        }
    }
}

bool encode_dpx10_be(const uint16_t* rgba16, uint32_t w, uint32_t h, std::vector<uint8_t>& out) {
    // Standard SMPTE 268M big-endian 10-bit DPX (2048-byte header + 4-byte padded RGB words).
    const size_t pixels = size_t(w) * h;
    const size_t data_offset = 2048u;
    const size_t total = data_offset + pixels * 4u;
    out.assign(total, 0u);
    auto wbe32 = [&](size_t off, uint32_t v) {
        out[off + 0] = uint8_t(v >> 24); out[off + 1] = uint8_t(v >> 16);
        out[off + 2] = uint8_t(v >> 8);  out[off + 3] = uint8_t(v);
    };
    auto wbe16 = [&](size_t off, uint16_t v) {
        out[off + 0] = uint8_t(v >> 8); out[off + 1] = uint8_t(v);
    };
    std::memcpy(out.data(), "SDPX", 4);
    wbe32(4, uint32_t(data_offset));
    std::memcpy(out.data() + 8, "V2.0", 4);
    wbe32(16, uint32_t(total));
    wbe32(20, 1);
    wbe32(24, 1664);
    wbe32(28, 384);
    std::memcpy(out.data() + 160, "SpektraLab", 10);
    wbe16(768, 0);        // Top to bottom, left to right
    wbe16(770, 1);        // 1 image element
    wbe32(772, w);
    wbe32(776, h);
    out[800] = 50;        // Descriptor: RGB
    out[801] = 2;         // Transfer: Logarithmic (Cineon/DPX)
    out[802] = 2;         // Colorimetric: Logarithmic
    out[803] = 10;        // 10-bit
    wbe16(804, 1);        // Packing: Method A (filled to 32-bit word)
    wbe32(812, uint32_t(data_offset));

    for (size_t i = 0; i < pixels; ++i) {
        const uint32_t r = std::min(1023u, uint32_t(rgba16[i * 4u + 0]) >> 6);
        const uint32_t g = std::min(1023u, uint32_t(rgba16[i * 4u + 1]) >> 6);
        const uint32_t b = std::min(1023u, uint32_t(rgba16[i * 4u + 2]) >> 6);
        const uint32_t word = (r << 22) | (g << 12) | (b << 2);
        wbe32(data_offset + i * 4u, word);
    }
    return true;
}

void draw_text_into_rgb8(std::vector<uint8_t>& rgb8, uint32_t page_w, uint32_t page_h,
                         int x, int y, int max_w, int max_h,
                         const std::string& utf8_text, const uint8_t color[3], const uint8_t bg[3],
                         int font_px) {
    if (utf8_text.empty() || max_w <= 4 || max_h <= 4) return;
    int wlen = MultiByteToWideChar(CP_UTF8, 0, utf8_text.data(), int(utf8_text.size()), nullptr, 0);
    if (wlen <= 0) return;
    std::wstring wtext(wlen, 0);
    MultiByteToWideChar(CP_UTF8, 0, utf8_text.data(), int(utf8_text.size()), wtext.data(), wlen);

    HDC hdc = CreateCompatibleDC(nullptr);
    BITMAPINFO bmi{};
    bmi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bmi.bmiHeader.biWidth = max_w;
    bmi.bmiHeader.biHeight = -max_h;   // top-down
    bmi.bmiHeader.biPlanes = 1;
    bmi.bmiHeader.biBitCount = 32;
    bmi.bmiHeader.biCompression = BI_RGB;
    void* bits = nullptr;
    HBITMAP dib = CreateDIBSection(hdc, &bmi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!dib || !bits) {
        if (dib) DeleteObject(dib);
        DeleteDC(hdc);
        return;
    }
    HGDIOBJ oldBmp = SelectObject(hdc, dib);
    HFONT font = CreateFontW(-font_px, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
                             DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                             CLEARTYPE_QUALITY, DEFAULT_PITCH | FF_SWISS, L"Segoe UI");
    HGDIOBJ oldFont = SelectObject(hdc, font);
    RECT rc{0, 0, max_w, max_h};
    HBRUSH br = CreateSolidBrush(RGB(bg[0], bg[1], bg[2]));
    FillRect(hdc, &rc, br);
    DeleteObject(br);
    SetBkMode(hdc, TRANSPARENT);
    SetTextColor(hdc, RGB(color[0], color[1], color[2]));
    DrawTextW(hdc, wtext.c_str(), int(wtext.size()), &rc, DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);

    const uint8_t* p = static_cast<const uint8_t*>(bits);
    for (int row = 0; row < max_h; ++row) {
        const int py = y + row;
        if (py < 0 || py >= int(page_h)) continue;
        for (int col = 0; col < max_w; ++col) {
            const int px = x + col;
            if (px < 0 || px >= int(page_w)) continue;
            const size_t si = (size_t(row) * max_w + col) * 4u;
            const size_t di = (size_t(py) * page_w + px) * 3u;
            rgb8[di + 0] = p[si + 2];
            rgb8[di + 1] = p[si + 1];
            rgb8[di + 2] = p[si + 0];
        }
    }

    SelectObject(hdc, oldFont);
    DeleteObject(font);
    SelectObject(hdc, oldBmp);
    DeleteObject(dib);
    DeleteDC(hdc);
}

bool write_encoded_space_file(
    spkwin_engine* engine,
    const std::vector<float>& p3_rgb_float3,
    uint32_t w, uint32_t h,
    const std::string& format_str,
    const std::string& space_wire,
    int32_t jpeg_quality,
    uint32_t dpi,
    bool overwrite,
    const spkhost::Exif* exif_ptr,
    const std::filesystem::path& dst_path,
    std::string& error, const uint8_t* picture_mask = nullptr) {
    std::string fmt;
    for (char c : format_str) fmt.push_back(char(std::tolower(static_cast<unsigned char>(c))));
    const std::string target_space = spkhost::engine_space_name(space_wire);
    if (target_space.empty()) {
        error = "unknown target color space: " + space_wire;
        return false;
    }

    std::vector<float> dst_encoded = p3_rgb_float3;
    if (target_space != "Display P3") {
        auto xf = spkwin::get_transform(engine, "Display P3", target_space, error);
        if (!xf) return false;
        spkwin::apply_cached_transform_float(*xf, dst_encoded);
        if (picture_mask) {
            for (size_t i = 0; i < dst_encoded.size() / 3; ++i)
                if (!picture_mask[i])
                    std::copy_n(p3_rgb_float3.data() + i * 3, 3, dst_encoded.data() + i * 3);
        }
    }

    std::vector<uint8_t> icc;
    if (!spkhost::icc_for(target_space, engine->resources_dir, icc, error)) return false;

    std::vector<uint8_t> file_bytes;
    if (fmt == "tiff16" || fmt == "tiff") {
        std::vector<uint16_t> rgb16(dst_encoded.size());
        for (size_t i = 0; i < dst_encoded.size(); ++i) rgb16[i] = clamp16(dst_encoded[i]);
        if (!spkhost::encode_tiff(rgb16.data(), w, h, 16u, icc, file_bytes, error, exif_ptr)) return false;
        if (dpi > 0 && dpi != 72u) patch_tiff_dpi(file_bytes, dpi);
    } else if (fmt == "png16") {
        std::vector<uint16_t> rgb16(dst_encoded.size());
        for (size_t i = 0; i < dst_encoded.size(); ++i) rgb16[i] = clamp16(dst_encoded[i]);
        if (!encode_png16_with_icc(rgb16.data(), w, h, icc, exif_ptr, file_bytes, error)) return false;
        set_png_resolution(file_bytes, dpi);
    } else {
        std::vector<uint8_t> rgb8(dst_encoded.size());
        for (size_t i = 0; i < dst_encoded.size(); ++i) {
            rgb8[i] = uint8_t(std::clamp(dst_encoded[i], 0.0f, 1.0f) * 255.0f + 0.5f);
        }
        if (fmt == "png8" || fmt == "png") {
            if (!spkhost::encode_png8(rgb8.data(), w, h, icc, file_bytes, error, exif_ptr)) return false;
            set_png_resolution(file_bytes, dpi);
        } else if (fmt == "heif" || fmt == "heic") {
            if (!encode_heif_wic(rgb8.data(), w, h, jpeg_quality, file_bytes, error)) return false;
        } else {
            if (!spkhost::encode_jpeg(rgb8.data(), w, h, jpeg_quality <= 0 ? 94 : jpeg_quality, icc, file_bytes, error, exif_ptr)) return false;
            set_jpeg_resolution(file_bytes, dpi);
        }
    }
    return spkhost::write_file_atomic(dst_path, file_bytes, overwrite, error);
}

}  // namespace

extern "C" {

SPKWIN_API spkwin_status spkwin_export_image(spkwin_engine* engine,
                                             spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             const spkwin_export_options* opts,
                                             char** out_error) noexcept {
    try {
        if (!engine || !prophoto_frame || !opts || !opts->output_path_utf8) {
            spkwin::set_err(out_error, "invalid export arguments");
            return SPKWIN_ERR_USER;
        }
        const std::string fmt = opts->format ? opts->format : "jpeg";
        const auto dst_path = spkhost::utf8_path(opts->output_path_utf8);
        std::string err;

        // Special Digital Intermediate path: ProPhoto / Cineon Log direct without Display P3 or Layer 2.
        if (fmt == "dpx10" || fmt == "tiff_di") {
            std::vector<uint8_t> bytes;
            if (fmt == "dpx10") {
                encode_dpx10_be(prophoto_frame->rgba16.data(), prophoto_frame->width, prophoto_frame->height, bytes);
            } else {
                const size_t px = size_t(prophoto_frame->width) * prophoto_frame->height;
                std::vector<uint16_t> rgb16(px * 3u);
                for (size_t i = 0; i < px; ++i) {
                    rgb16[i * 3u + 0] = prophoto_frame->rgba16[i * 4u + 0];
                    rgb16[i * 3u + 1] = prophoto_frame->rgba16[i * 4u + 1];
                    rgb16[i * 3u + 2] = prophoto_frame->rgba16[i * 4u + 2];
                }
                if (!spkhost::encode_tiff(rgb16.data(), prophoto_frame->width, prophoto_frame->height, 16u, {}, bytes, err, nullptr)) {
                    spkwin::set_err(out_error, err);
                    return SPKWIN_ERR_FILE;
                }
            }
            if (!spkhost::write_file_atomic(dst_path, bytes, opts->overwrite != 0, err)) {
                spkwin::set_err(out_error, err);
                return SPKWIN_ERR_FILE;
            }
            return SPKWIN_OK;
        }

        if (!spkwin::ensure_display_p3(engine, prophoto_frame, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_ENGINE;
        }
        spkwin_layer2_params l2{};
        if (layer2) l2 = *layer2;
        else spkwin_layer2_default_params(&l2);

        uint32_t w = prophoto_frame->width, h = prophoto_frame->height;
        std::vector<uint16_t> p3(prophoto_frame->p3_rgba16.size());
        spkwin::layer2_eval_p3_row_major(
            prophoto_frame->p3_rgba16.data(), w, h, l2, local_layers, local_count, p3.data());

        if (l2.sharpen_amount > 0.0f) {
            spkwin::apply_sharpen_unsharp_p3(p3, w, h, l2.sharpen_amount, l2.sharpen_radius);
        }

        apply_geometry_and_resize_p3(
            p3, w, h,
            opts->crop_x, opts->crop_y, opts->crop_w, opts->crop_h,
            opts->straighten_deg, opts->rotate_steps, opts->flip_h, opts->flip_v,
            opts->max_long_edge);

        if (opts->watermark_rgba8 && opts->watermark_w > 0 && opts->watermark_h > 0) {
            blend_watermark_p3(p3, w, h, opts->watermark_rgba8, opts->watermark_w, opts->watermark_h);
        }

        std::vector<float> p3_float(size_t(w) * h * 3u);
        for (size_t i = 0; i < size_t(w) * h; ++i) {
            p3_float[i * 3u + 0] = float(p3[i * 4u + 0]) / 65535.0f;
            p3_float[i * 3u + 1] = float(p3[i * 4u + 1]) / 65535.0f;
            p3_float[i * 3u + 2] = float(p3[i * 4u + 2]) / 65535.0f;
        }

        spkhost::Exif exif;
        const spkhost::Exif* exif_ptr = nullptr;
        if (opts->include_metadata && opts->has_exif) {
            exif.make = opts->exif.make;
            exif.model = opts->exif.model;
            exif.lens = opts->exif.lens;
            exif.datetime_original = opts->exif.datetime_original;
            exif.iso = opts->exif.iso;
            exif.shutter_s = opts->exif.shutter_s;
            exif.aperture = opts->exif.aperture;
            exif.focal_mm = opts->exif.focal_mm;
            exif_ptr = &exif;
        }

        const std::string space_wire = opts->target_space ? opts->target_space : "srgb";
        if (!write_encoded_space_file(
                engine, p3_float, w, h, fmt, space_wire,
                opts->jpeg_quality, opts->dpi, opts->overwrite != 0,
                exif_ptr, dst_path, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_FILE;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_export_cube_lut(spkwin_engine* engine, const char* print_stock,
                                                const char* title, const char* output_path_utf8,
                                                int32_t overwrite, char** out_error) noexcept {
    try {
        if (!engine || !engine->raw || !print_stock || !output_path_utf8) return SPKWIN_ERR_USER;
        const float* table = nullptr;
        uint32_t size = 0;
        if (spk_print_lut_table(engine->raw, print_stock, &table, &size) != SPK_OK || !table || size < 2) {
            spkwin::set_err(out_error, spk_last_error(engine->raw));
            return SPKWIN_ERR_ENGINE;
        }
        const std::string txt = spkhost::cube_text(table, size, title ? title : print_stock);
        std::vector<uint8_t> bytes(txt.begin(), txt.end());
        std::string err;
        if (!spkhost::write_file_atomic(spkhost::utf8_path(output_path_utf8), bytes, overwrite != 0, err)) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_FILE;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

static spkwin_status export_sheet(spkwin_engine* engine,
                                  const spkwin_sheet_item* items, uint32_t item_count,
                                  const spkwin_sheet_options* opts,
                                  const spkwin_print_sheet_placement* placement,
                                  char** out_error) noexcept {
    try {
        if (!engine || !items || item_count == 0 || !opts || !opts->output_path_utf8 ||
            opts->page_w == 0 || opts->page_h == 0 || uint64_t(opts->page_w) * opts->page_h > 120000000 ||
            opts->cols == 0 || opts->rows == 0 ||
            uint64_t(opts->cols) * opts->rows > 120000000 ||
            uint64_t(opts->margin_px) * 2 >= std::min(opts->page_w, opts->page_h) ||
            (placement && (item_count != 1 || opts->cols != 1 || opts->rows != 1))) {
            spkwin::set_err(out_error, "invalid sheet options");
            return SPKWIN_ERR_USER;
        }
        const uint32_t pw = opts->page_w, ph = opts->page_h;
        if (placement && (placement->area_x0 < 0 || placement->area_y0 < 0 ||
            placement->area_x1 <= placement->area_x0 || placement->area_y1 <= placement->area_y0 ||
            placement->area_x1 > int32_t(pw) || placement->area_y1 > int32_t(ph) ||
            std::min(placement->area_x1, placement->placed_x1) <= std::max(placement->area_x0, placement->placed_x0) ||
            std::min(placement->area_y1, placement->placed_y1) <= std::max(placement->area_y0, placement->placed_y0) ||
            !std::isfinite(placement->straighten_deg))) {
            spkwin::set_err(out_error, "invalid print sheet placement");
            return SPKWIN_ERR_USER;
        }
        std::vector<uint8_t> page_rgb8(size_t(pw) * ph * 3u);
        for (size_t i = 0; i < size_t(pw) * ph; ++i) {
            page_rgb8[i * 3u + 0] = opts->bg_rgb[0];
            page_rgb8[i * 3u + 1] = opts->bg_rgb[1];
            page_rgb8[i * 3u + 2] = opts->bg_rgb[2];
        }

        const uint32_t header_h = (opts->header_utf8 && *opts->header_utf8) ? std::max<uint32_t>(36u, ph / 28u) : 0u;
        if (header_h > 0) {
            draw_text_into_rgb8(page_rgb8, pw, ph, int(opts->margin_px), int(opts->margin_px / 2),
                                int(pw - 2 * opts->margin_px), int(header_h),
                                opts->header_utf8, opts->text_rgb, opts->bg_rgb, std::max(14, int(header_h * 0.6)));
        }

        const uint32_t top0 = opts->margin_px + header_h;
        const uint32_t avail_w = pw > 2 * opts->margin_px + (opts->cols - 1) * opts->gap_px
                                     ? (pw - 2 * opts->margin_px - (opts->cols - 1) * opts->gap_px)
                                     : pw;
        const uint32_t avail_h = ph > top0 + opts->margin_px + (opts->rows - 1) * opts->gap_px
                                     ? (ph - top0 - opts->margin_px - (opts->rows - 1) * opts->gap_px)
                                     : ph;
        const uint32_t cell_w = std::max<uint32_t>(16u, avail_w / opts->cols);
        const uint32_t cell_h = std::max<uint32_t>(16u, avail_h / opts->rows);

        const uint32_t count = std::min(item_count, opts->cols * opts->rows);
        std::vector<float> page_f(size_t(pw) * ph * 3u);
        // Paper, crop marks and captions are already specified as output colors.
        std::vector<uint8_t> picture_mask(size_t(pw) * ph, 0);
        for (size_t i = 0; i < page_f.size(); ++i) page_f[i] = float(page_rgb8[i]) / 255.0f;

        struct Caption { int x, y, w, h; std::string text; };
        std::vector<Caption> captions;

        for (uint32_t idx = 0; idx < count; ++idx) {
            const auto& it = items[idx];
            if (!it.frame) continue;
            std::string err;
            if (!spkwin::ensure_display_p3(engine, it.frame, err)) {
                spkwin::set_err(out_error, err);
                return SPKWIN_ERR_ENGINE;
            }
            uint32_t fw = it.frame->width, fh = it.frame->height;
            std::vector<uint16_t> p3(it.frame->p3_rgba16.size());
            spkwin::layer2_eval_p3_row_major(it.frame->p3_rgba16.data(), fw, fh, it.layer2,
                                             it.local_layers, it.local_layer_count, p3.data());
            if (it.layer2.sharpen_amount > 0.0f) {
                spkwin::apply_sharpen_unsharp_p3(p3, fw, fh, it.layer2.sharpen_amount, it.layer2.sharpen_radius);
            }
            apply_geometry_and_resize_p3(p3, fw, fh, it.crop_x, it.crop_y, it.crop_w, it.crop_h,
                                         placement ? placement->straighten_deg : 0.0f,
                                         it.rotate_steps, it.flip_h, it.flip_v, 0u);

            const uint32_t col = idx % opts->cols;
            const uint32_t row = idx / opts->cols;
            const uint32_t x0 = opts->margin_px + col * (cell_w + opts->gap_px);
            const uint32_t y0 = top0 + row * (cell_h + opts->gap_px);
            const uint32_t cap_h = (it.caption_utf8 && *it.caption_utf8) ? std::max<uint32_t>(22u, cell_h / 10u) : 0u;
            const uint32_t img_box_h = cell_h > cap_h ? cell_h - cap_h : cell_h;

            const double scale = std::min(double(cell_w) / fw, double(img_box_h) / fh);
            const int64_t dw = placement ? int64_t(placement->placed_x1) - placement->placed_x0
                : std::max<int64_t>(1, std::lround(fw * scale));
            const int64_t dh = placement ? int64_t(placement->placed_y1) - placement->placed_y0
                : std::max<int64_t>(1, std::lround(fh * scale));
            const int64_t ox = placement ? placement->placed_x0 : int64_t(x0) + (cell_w - dw) / 2;
            const int64_t oy = placement ? placement->placed_y0 : int64_t(y0) + (img_box_h - dh) / 2;

            const int64_t left = std::max<int64_t>(ox, placement ? placement->area_x0 : 0);
            const int64_t top = std::max<int64_t>(oy, placement ? placement->area_y0 : 0);
            const int64_t right = std::min<int64_t>(ox + dw, placement ? placement->area_x1 : pw);
            const int64_t bottom = std::min<int64_t>(oy + dh, placement ? placement->area_y1 : ph);
            for (int64_t py = top; py < bottom; ++py) {
                const double sv = (double(py - oy) + 0.5) / double(dh);
                for (int64_t px = left; px < right; ++px) {
                    uint16_t s16[4];
                    sample_rgba16_bilinear(p3.data(), fw, fh, (double(px - ox) + 0.5) / double(dw), sv, s16);
                    const size_t pixel = size_t(py) * pw + size_t(px);
                    float* dst = page_f.data() + pixel * 3u;
                    picture_mask[pixel] = 1;
                    dst[0] = float(s16[0]) / 65535.0f;
                    dst[1] = float(s16[1]) / 65535.0f;
                    dst[2] = float(s16[2]) / 65535.0f;
                }
            }
            if (opts->crop_marks) {
                auto mark_px = [&](int64_t mx, int64_t my) {
                    if (mx >= 0 && mx < pw && my >= 0 && my < ph) {
                        float* dst = page_f.data() + (size_t(my) * pw + mx) * 3u;
                        dst[0] = float(opts->text_rgb[0]) / 255.0f;
                        dst[1] = float(opts->text_rgb[1]) / 255.0f;
                        dst[2] = float(opts->text_rgb[2]) / 255.0f;
                    }
                };
                const int64_t len = placement
                    ? std::max<int64_t>(3, std::lround(3.0 * opts->dpi / 25.4))
                    : std::max<int64_t>(6, cell_w / 40u);
                for (int64_t t = 2; t < len; ++t) {
                    mark_px(left - t, top); mark_px(left - t, bottom - 1);
                    mark_px(right - 1 + t, top); mark_px(right - 1 + t, bottom - 1);
                    mark_px(left, top - t); mark_px(right - 1, top - t);
                    mark_px(left, bottom - 1 + t); mark_px(right - 1, bottom - 1 + t);
                }
            }
            if (cap_h > 0) {
                captions.push_back({int(x0), int(y0 + img_box_h + 2), int(cell_w), int(cap_h - 2), it.caption_utf8});
            }
        }

        // Composite GDI text captions if present
        if (!captions.empty()) {
            std::vector<uint8_t> overlay = page_rgb8;
            for (const auto& cap : captions) {
                draw_text_into_rgb8(overlay, pw, ph, cap.x, cap.y, cap.w, cap.h,
                                    cap.text, opts->text_rgb, opts->bg_rgb, std::clamp(cap.h - 6, 10, 22));
            }
            for (size_t i = 0; i < page_f.size(); i += 3) {
                if (overlay[i] != page_rgb8[i] || overlay[i + 1] != page_rgb8[i + 1] || overlay[i + 2] != page_rgb8[i + 2]) {
                    page_f[i + 0] = float(overlay[i + 0]) / 255.0f;
                    page_f[i + 1] = float(overlay[i + 1]) / 255.0f;
                    page_f[i + 2] = float(overlay[i + 2]) / 255.0f;
                }
            }
        }

        std::string err;
        const std::string fmt = opts->format ? opts->format : "jpeg";
        const std::string space_wire = opts->target_space ? opts->target_space : "srgb";
        if (!write_encoded_space_file(
                engine, page_f, pw, ph, fmt, space_wire,
                opts->jpeg_quality, opts->dpi, opts->overwrite != 0,
                nullptr, spkhost::utf8_path(opts->output_path_utf8), err, picture_mask.data())) {
            spkwin::set_err(out_error, err);
            return SPKWIN_ERR_FILE;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_export_sheet(spkwin_engine* engine,
                                             const spkwin_sheet_item* items, uint32_t item_count,
                                             const spkwin_sheet_options* opts,
                                             char** out_error) noexcept {
    return export_sheet(engine, items, item_count, opts, nullptr, out_error);
}

SPKWIN_API spkwin_status spkwin_render_source(
    spkwin_engine* engine, const spkwin_float_frame* source, const spkwin_view_state* geometry,
    uint32_t long_edge, int32_t output_srgb, spkwin_rgba16_frame** out_frame, char** out_error) noexcept {
    try {
        if (!engine || !source || !out_frame || source->channels < 3 || !source->width || !source->height)
            return SPKWIN_ERR_USER;
        *out_frame = nullptr;
        std::string error;
        auto encoding = spkwin::get_transform(engine, "ProPhoto RGB", "ProPhoto RGB", error);
        if (!encoding) {
            spkwin::set_err(out_error, error);
            return SPKWIN_ERR_ENGINE;
        }

        auto frame = std::make_unique<spkwin_rgba16_frame>();
        frame->width = source->width;
        frame->height = source->height;
        if (source->channels == 3) {
            encoding->xform.encode_rgba16(source->data, frame->rgba16);
        } else {
            std::vector<float> rgb(size_t(frame->width) * frame->height * 3);
            for (size_t i = 0; i < rgb.size() / 3; ++i)
                std::copy_n(source->data.data() + i * source->channels, 3, rgb.data() + i * 3);
            encoding->xform.encode_rgba16(rgb, frame->rgba16);
        }

        spkwin_view_state defaults{};
        if (!geometry) {
            spkwin_view_default_state(&defaults);
            geometry = &defaults;
        }
        apply_geometry_and_resize_p3(frame->rgba16, frame->width, frame->height,
            geometry->crop_x, geometry->crop_y, geometry->crop_w, geometry->crop_h,
            geometry->straighten_deg, geometry->rotate_steps, geometry->flip_h, geometry->flip_v, long_edge);
        if (output_srgb) {
            auto transform = spkwin::get_transform(engine, "ProPhoto RGB", "sRGB", error);
            if (!transform) {
                spkwin::set_err(out_error, error);
                return SPKWIN_ERR_ENGINE;
            }
            std::vector<float> linear;
            transform->xform.to_linear(frame->rgba16.data(), frame->width, frame->height, frame->width, linear);
            transform->xform.encode_rgba16(linear, frame->rgba16);
            frame->space = spkwin_frame_space::srgb;
        }
        *out_frame = frame.release();
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_export_print_sheet(
    spkwin_engine* engine, const spkwin_sheet_item* item, const spkwin_sheet_options* opts,
    const spkwin_print_sheet_placement* placement, char** out_error) noexcept {
    if (!placement) return SPKWIN_ERR_USER;
    return export_sheet(engine, item, 1, opts, placement, out_error);
}

}  // extern "C"
