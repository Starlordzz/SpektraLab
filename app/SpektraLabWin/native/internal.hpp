#pragma once

#include "spk_win_native.h"

#include <array>
#include <cstdint>
#include <filesystem>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "spektralab/spk_engine.h"
#include "image_io.hpp"
#include "output.hpp"

struct spkwin_float_frame {
    uint32_t width = 0;
    uint32_t height = 0;
    uint32_t channels = 3;
    std::vector<float> data;
};

enum class spkwin_frame_space { prophoto, display_p3, srgb };

struct spkwin_rgba16_frame {
    spkwin_frame_space space = spkwin_frame_space::prophoto;
    uint32_t width = 0;
    uint32_t height = 0;
    std::vector<uint16_t> rgba16;      // tightly packed in the declared colour space
    // Lazily cached Display P3 16-bit conversion (`ProPhoto RGB -> Display P3`) when source is ProPhoto.
    std::mutex cache_mu;
    std::vector<uint16_t> p3_rgba16;
    bool has_p3_cache = false;
};

struct spkwin_engine {
    spk_engine* raw = nullptr;
    std::filesystem::path resources_dir;
    std::mutex api_mu;
    std::string last_error;
    // Cached output transforms keyed by "src->dst".
    std::mutex xform_mu;
    struct CachedTransform {
        spkhost::OutputTransform xform;
        std::array<float, 9> matrix{};
        uint32_t src_mode = 0;
        uint32_t dst_mode = 0;
        bool cam16 = false;
        bool lightness = false;
        std::array<float, 9> m2x{};
        std::array<float, 9> m2r{};
        std::array<float, 22> k{};
        uint32_t nl = 0;
        uint32_t nh = 0;
        const float* cmax = nullptr;
    };
    std::vector<std::pair<std::string, std::shared_ptr<const CachedTransform>>> xforms;
};

struct spkwin_session {
    spkwin_engine* engine = nullptr;
    spk_session* raw = nullptr;
    // Retained host copies of scene layer planes (Vulkan reads host uint16_t* memory).
    std::vector<std::vector<uint16_t>> retained_scene_planes;
};

namespace spkwin {

inline char* dup_cstr(const std::string& s) {
    char* p = static_cast<char*>(std::malloc(s.size() + 1));
    if (!p) return nullptr;
    std::memcpy(p, s.data(), s.size());
    p[s.size()] = '\0';
    return p;
}

inline void set_err(char** out_error, const std::string& msg) {
    if (out_error) *out_error = dup_cstr(msg);
}

std::shared_ptr<const spkwin_engine::CachedTransform> get_transform(
    spkwin_engine* engine, const std::string& src_cs, const std::string& dst_cs, std::string& error);

// Ensures `frame->p3_rgba16` holds ProPhoto -> Display P3 converted RGBA16 pixels.
bool ensure_display_p3(spkwin_engine* engine, spkwin_rgba16_frame* frame, std::string& error);

// CPU Layer 2 + Local + LUT pass (exact port of Layer2Kernel / Layer2Local / Layer2LUT).
struct OwnedLocalLayer {
    bool enabled = false;
    float coverage = 0.0f;
    uint32_t width = 0;
    uint32_t height = 0;
    std::vector<uint16_t> mask_u16;
    std::array<float, 11> delta{};
};

void layer2_eval_p3_row_major(
    const uint16_t* p3_rgba16, uint32_t width, uint32_t height,
    const spkwin_layer2_params& params,
    const spkwin_local_layer* local_layers, uint32_t local_count,
    uint16_t* out_p3_rgba16);

void layer2_eval_p3_float_row_major(
    const uint16_t* p3_rgba16, uint32_t width, uint32_t height,
    const spkwin_layer2_params& params,
    const spkwin_local_layer* local_layers, uint32_t local_count,
    std::vector<float>& out_rgb_float3);

void apply_sharpen_unsharp_p3(
    std::vector<uint16_t>& p3_rgba16, uint32_t width, uint32_t height,
    float amount, float radius);

// Converts Display P3 linear/encoded RGB (float3, 0..1) via CachedTransform into encoded target float3.
void apply_cached_transform_float(
    const spkwin_engine::CachedTransform& xf,
    std::vector<float>& rgb);

}  // namespace spkwin
