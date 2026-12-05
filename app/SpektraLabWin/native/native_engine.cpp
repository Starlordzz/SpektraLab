#include "internal.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <exception>
#include <new>
#include <thread>

#include "json.hpp"
#include "platform.hpp"

namespace {

spkwin_status map_spk_status(spk_status s) {
    switch (s) {
        case SPK_OK: return SPKWIN_OK;
        case SPK_ERR_INVALID_ARG:
        case SPK_ERR_USER: return SPKWIN_ERR_USER;
        case SPK_ERR_RESOURCE: return SPKWIN_ERR_ENGINE;
        case SPK_ERR_IO: return SPKWIN_ERR_FILE;
        case SPK_ERR_GPU: return SPKWIN_ERR_GPU;
        case SPK_ERR_CANCELLED: return SPKWIN_ERR_CANCELLED;
        case SPK_ERR_UNSUPPORTED: return SPKWIN_ERR_UNSUPPORTED;
        case SPK_ERR_INTERNAL:
        default: return SPKWIN_ERR_ENGINE;
    }
}

spkwin_rgba16_frame* make_tight_rgba16_from_result(spk_result& r) {
    auto* f = new (std::nothrow) spkwin_rgba16_frame();
    if (!f) return nullptr;
    f->width = r.width;
    f->height = r.height;
    f->rgba16.resize(size_t(r.width) * r.height * 4);
    const uint32_t stride = std::max(r.row_stride_px, r.width);
    for (uint32_t y = 0; y < r.height; ++y) {
        std::memcpy(
            f->rgba16.data() + size_t(y) * r.width * 4,
            r.rgba16 + size_t(y) * stride * 4,
            size_t(r.width) * 4 * sizeof(uint16_t));
    }
    return f;
}

}  // namespace

namespace spkwin {

std::shared_ptr<const spkwin_engine::CachedTransform> get_transform(
    spkwin_engine* engine, const std::string& src_cs, const std::string& dst_cs, std::string& error) {
    if (!engine || !engine->raw) {
        error = "engine is null";
        return nullptr;
    }
    const std::string key = src_cs + "->" + dst_cs;
    {
        std::lock_guard<std::mutex> lock(engine->xform_mu);
        for (const auto& kv : engine->xforms) {
            if (kv.first == key) return kv.second;
        }
    }

    auto cached = std::make_shared<spkwin_engine::CachedTransform>();
    if (!cached->xform.fetch(engine->raw, src_cs, dst_cs, error)) {
        return nullptr;
    }
    char* json = nullptr;
    const float* cmax = nullptr;
    uint32_t count = 0;
    if (spk_output_transform(engine->raw, src_cs.c_str(), dst_cs.c_str(), nullptr, &json, &cmax, &count) != SPK_OK) {
        error = spk_last_error(engine->raw);
        return nullptr;
    }
    spk::Json reply;
    const bool parsed = spk::Json::parse(json, reply, error);
    spk_string_free(json);
    if (!parsed) return nullptr;

    cached->src_mode = uint32_t(reply.at("source_cctf_mode").as_int());
    cached->dst_mode = uint32_t(reply.at("target_cctf_mode").as_int());
    const auto& m = reply.at("matrix").items();
    for (size_t i = 0; i < 9 && i < m.size(); ++i) cached->matrix[i] = float(m[i].as_double());
    const spk::Json& g = reply.at("gamut_compress");
    cached->cam16 = g.at("algorithm").as_string() == "cam16ucs";
    cached->lightness = g.at("lightness_compression_active").as_bool();
    const auto& mx = g.at("m_to_xyz").items();
    const auto& mr = g.at("m_to_rgb").items();
    for (size_t i = 0; i < 9 && i < mx.size() && i < mr.size(); ++i) {
        cached->m2x[i] = float(mx[i].as_double());
        cached->m2r[i] = float(mr[i].as_double());
    }
    const auto& kv = g.at("k").items();
    for (size_t i = 0; i < 22 && i < kv.size(); ++i) cached->k[i] = float(kv[i].as_double());
    cached->nl = uint32_t(g.at("cmax_rows").as_int());
    cached->nh = uint32_t(g.at("cmax_cols").as_int());
    cached->cmax = cmax;

    std::lock_guard<std::mutex> lock(engine->xform_mu);
    for (const auto& entry : engine->xforms) {
        if (entry.first == key) return entry.second;
    }
    engine->xforms.emplace_back(key, cached);
    return cached;
}

bool ensure_display_p3(spkwin_engine* engine, spkwin_rgba16_frame* frame, std::string& error) {
    if (!engine || !frame) {
        error = "invalid engine or frame";
        return false;
    }
    std::lock_guard<std::mutex> lock(frame->cache_mu);
    if (frame->has_p3_cache) return true;
    if (frame->space == spkwin_frame_space::display_p3) {
        frame->p3_rgba16 = frame->rgba16;
        frame->has_p3_cache = true;
        return true;
    }
    const char* source = frame->space == spkwin_frame_space::srgb ? "sRGB" : "ProPhoto RGB";
    auto xf = get_transform(engine, source, "Display P3", error);
    if (!xf) return false;
    std::vector<float> lin;
    xf->xform.to_linear(frame->rgba16.data(), frame->width, frame->height, frame->width, lin);
    if (xf->dst_mode == 0u) {
        static const std::array<float, 4097> srgb_lut = [] {
            std::array<float, 4097> t{};
            for (size_t i = 0; i <= 4096; ++i) {
                const float v = float(i) / 4096.0f;
                t[i] = (v <= 0.0031308f) ? (12.92f * v) : (1.055f * std::pow(v, 1.0f / 2.4f) - 0.055f);
            }
            return t;
        }();
        auto encode_srgb16 = [&](float v) -> uint16_t {
            if (!(v > 0.0f)) return 0u;
            if (v >= 1.0f) return 65535u;
            float e;
            if (v <= 0.0031308f) {
                e = 12.92f * v;
            } else {
                const float x = v * 4096.0f;
                const size_t idx = std::min<size_t>(size_t(x), 4095u);
                const float f = x - float(idx);
                e = srgb_lut[idx] + (srgb_lut[idx + 1u] - srgb_lut[idx]) * f;
            }
            return uint16_t(std::lround(std::clamp(e, 0.0f, 1.0f) * 65535.0f));
        };
        const size_t pixels = lin.size() / 3u;
        frame->p3_rgba16.resize(pixels * 4u);
        const uint32_t blocks = uint32_t((pixels + 4095u) / 4096u);
        const unsigned threads = std::min<unsigned>(spkhost::hardware_threads(), std::max<uint32_t>(1u, blocks / 4u));
        auto worker = [&](uint32_t b0, uint32_t b1) {
            const size_t p0 = size_t(b0) * 4096u;
            const size_t p1 = std::min(pixels, size_t(b1) * 4096u);
            for (size_t p = p0; p < p1; ++p) {
                frame->p3_rgba16[p * 4u + 0] = encode_srgb16(lin[p * 3u + 0]);
                frame->p3_rgba16[p * 4u + 1] = encode_srgb16(lin[p * 3u + 1]);
                frame->p3_rgba16[p * 4u + 2] = encode_srgb16(lin[p * 3u + 2]);
                frame->p3_rgba16[p * 4u + 3] = 65535u;
            }
        };
        if (threads <= 1u) {
            worker(0u, blocks);
        } else {
            std::vector<std::thread> pool;
            pool.reserve(threads);
            const uint32_t step = (blocks + threads - 1u) / threads;
            for (unsigned t = 0; t < threads; ++t) {
                const uint32_t b0 = t * step;
                const uint32_t b1 = std::min(blocks, b0 + step);
                if (b0 < b1) pool.emplace_back([&, b0, b1] { worker(b0, b1); });
            }
            for (auto& th : pool) th.join();
        }
    } else {
        xf->xform.encode_rgba16(lin, frame->p3_rgba16);
    }
    frame->has_p3_cache = true;
    return true;
}

}  // namespace spkwin

extern "C" {

SPKWIN_API spkwin_engine* spkwin_engine_create(const char* resources_dir_utf8) noexcept {
    try {
        if (!resources_dir_utf8 || !*resources_dir_utf8) return nullptr;
        auto* eng = new spkwin_engine();
        eng->resources_dir = spkhost::utf8_path(resources_dir_utf8);
        eng->raw = spk_engine_create(resources_dir_utf8, nullptr);
        if (!eng->raw) {
            delete eng;
            return nullptr;
        }
        return eng;
    } catch (...) {
        return nullptr;
    }
}

SPKWIN_API void spkwin_engine_destroy(spkwin_engine* engine) noexcept {
    try {
        if (!engine) return;
        if (engine->raw) spk_engine_destroy(engine->raw);
        delete engine;
    } catch (...) {}
}

SPKWIN_API const char* spkwin_last_error(spkwin_engine* engine) noexcept {
    try {
        if (!engine) return "engine is null";
        if (engine->raw) {
            const char* raw_err = spk_last_error(engine->raw);
            if (raw_err && *raw_err) return raw_err;
        }
        return engine->last_error.c_str();
    } catch (...) {
        return "internal error";
    }
}

SPKWIN_API void spkwin_free_string(char* str) noexcept {
    std::free(str);
}

SPKWIN_API void spkwin_free_bytes(uint8_t* bytes) noexcept {
    std::free(bytes);
}

SPKWIN_API const char* spkwin_capabilities(spkwin_engine* engine) noexcept {
    if (!engine || !engine->raw) return "{}";
    return spk_capabilities(engine->raw);
}

SPKWIN_API const char* spkwin_params_schema(spkwin_engine* engine) noexcept {
    if (!engine || !engine->raw) return "{}";
    return spk_params_schema(engine->raw);
}

SPKWIN_API const char* spkwin_memory_report(spkwin_engine* engine) noexcept {
    if (!engine || !engine->raw) return "{}";
    return spk_memory_report(engine->raw);
}

SPKWIN_API size_t spkwin_trim_pool(spkwin_engine* engine, size_t keep_bytes) noexcept {
    if (!engine || !engine->raw) return 0;
    return spk_trim_pool(engine->raw, keep_bytes);
}

SPKWIN_API spkwin_status spkwin_overscan_formats(char** out_json) noexcept {
    try {
        char* tmp = nullptr;
        const spk_status s = spk_overscan_formats(&tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr("{\"formats\":[]}");
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API const char* spkwin_print_lut_catalog(spkwin_engine* engine) noexcept {
    if (!engine || !engine->raw) return "{}";
    return spk_print_lut_catalog(engine->raw);
}

SPKWIN_API spkwin_status spkwin_print_lut_table(spkwin_engine* engine, const char* print_stock,
                                               const float** out_table, uint32_t* out_size) noexcept {
    if (!engine || !engine->raw || !print_stock) return SPKWIN_ERR_USER;
    return map_spk_status(spk_print_lut_table(engine->raw, print_stock, out_table, out_size));
}

SPKWIN_API spkwin_status spkwin_output_transform_json(spkwin_engine* engine,
                                                      const char* src_cs, const char* dst_cs,
                                                      char** out_json) noexcept {
    try {
        if (!engine || !engine->raw || !src_cs || !dst_cs) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        const float* cmax = nullptr;
        uint32_t count = 0;
        const spk_status s = spk_output_transform(engine->raw, src_cs, dst_cs, nullptr, &tmp, &cmax, &count);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : nullptr;
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_session* spkwin_session_open(spkwin_engine* engine, const spkwin_float_frame* input,
                                               const char* params_delta_json, char** out_json) noexcept {
    try {
        if (!engine || !engine->raw || !input || input->data.empty()) {
            spkwin::set_err(out_json, "invalid session input");
            return nullptr;
        }
        spk_image img{};
        img.data = input->data.data();
        img.width = input->width;
        img.height = input->height;
        img.channels = input->channels;
        char* raw_json = nullptr;
        std::lock_guard<std::mutex> lock(engine->api_mu);
        spk_session* raw_ses = spk_open(engine->raw, &img, params_delta_json, out_json ? &raw_json : nullptr);
        if (out_json) {
            if (raw_json) {
                *out_json = spkwin::dup_cstr(raw_json);
                spk_string_free(raw_json);
            } else {
                *out_json = spkwin::dup_cstr(spk_last_error(engine->raw));
            }
        }
        if (!raw_ses) return nullptr;
        auto* ses = new spkwin_session();
        ses->engine = engine;
        ses->raw = raw_ses;
        return ses;
    } catch (const std::exception& e) {
        spkwin::set_err(out_json, e.what());
        return nullptr;
    } catch (...) {
        spkwin::set_err(out_json, "session open failed");
        return nullptr;
    }
}

SPKWIN_API void spkwin_session_close(spkwin_session* session) noexcept {
    try {
        if (!session) return;
        if (session->raw) spk_session_release(session->raw);
        delete session;
    } catch (...) {}
}

SPKWIN_API spkwin_status spkwin_session_set_params(spkwin_session* session, const char* params_delta_json,
                                                   char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_set_params(session->raw, params_delta_json, out_json ? &tmp : nullptr);
        if (out_json) {
            if (tmp) {
                *out_json = spkwin::dup_cstr(tmp);
                spk_string_free(tmp);
            } else if (s != SPK_OK) {
                *out_json = spkwin::dup_cstr(spk_last_error(session->engine->raw));
            }
        }
        return map_spk_status(s);
    } catch (const std::exception& e) {
        spkwin::set_err(out_json, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_get_params(spkwin_session* session, char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_get_params(session->raw, &tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : nullptr;
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_solve(spkwin_session* session, const char* target,
                                              char** out_json) noexcept {
    try {
        if (!session || !session->raw || !target) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_solve(session->raw, target, &tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_set_scene_layers(spkwin_session* session,
                                                         const spkwin_scene_layer_desc* layers, uint32_t count,
                                                         const float frame_to_source[9], const char* stamp,
                                                         char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        if (count > 8) {
            spkwin::set_err(out_json, "scene layers count exceeds 8");
            return SPKWIN_ERR_USER;
        }
        std::vector<std::vector<uint16_t>> next_planes(count);
        std::vector<spk_scene_layer> raw_layers(count);
        for (uint32_t i = 0; i < count; ++i) {
            const auto& src = layers[i];
            if (!src.mask_u16 || src.width == 0 || src.height == 0) {
                spkwin::set_err(out_json, "scene layer mask is empty");
                return SPKWIN_ERR_USER;
            }
            const size_t n = size_t(src.width) * src.height;
            next_planes[i].assign(src.mask_u16, src.mask_u16 + n);
            raw_layers[i].plane = next_planes[i].data();
            raw_layers[i].width = src.width;
            raw_layers[i].height = src.height;
            raw_layers[i].log_gain[0] = src.log_gain[0];
            raw_layers[i].log_gain[1] = src.log_gain[1];
            raw_layers[i].log_gain[2] = src.log_gain[2];
            raw_layers[i].coverage = src.coverage;
        }
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_set_scene_layers(
            session->raw,
            count > 0 ? raw_layers.data() : nullptr,
            count,
            frame_to_source,
            stamp ? stamp : "",
            &tmp);
        if (s == SPK_OK) {
            session->retained_scene_planes = std::move(next_planes);
        }
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (const std::exception& e) {
        spkwin::set_err(out_json, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_scene_latitude(spkwin_session* session, const char* request_json,
                                                       char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_scene_latitude(session->raw, request_json, &tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_hdr_curve(spkwin_session* session, const char* request_json,
                                                  char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_session_hdr_curve(session->raw, request_json, &tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_overscan_geometry(spkwin_session* session, char** out_json) noexcept {
    try {
        if (!session || !session->raw) return SPKWIN_ERR_USER;
        char* tmp = nullptr;
        std::lock_guard<std::mutex> lock(session->engine->api_mu);
        const spk_status s = spk_overscan_geometry(session->raw, &tmp);
        if (out_json) {
            *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
        }
        if (tmp) spk_string_free(tmp);
        return map_spk_status(s);
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_render(spkwin_session* session, const char* tier, int32_t reprint,
                                               spkwin_rgba16_frame** out_frame, double* out_elapsed_ms,
                                               int32_t* out_reprint, char** out_error) noexcept {
    try {
        if (!session || !session->raw || !tier || !out_frame) {
            spkwin::set_err(out_error, "invalid render arguments");
            return SPKWIN_ERR_USER;
        }
        *out_frame = nullptr;
        spk_result r{};
        spk_status s;
        {
            std::lock_guard<std::mutex> lock(session->engine->api_mu);
            s = reprint ? spk_reprint(session->raw, tier, &r) : spk_render(session->raw, tier, &r);
            if (s != SPK_OK) {
                spkwin::set_err(out_error, spk_last_error(session->engine->raw));
                return map_spk_status(s);
            }
        }
        if (out_elapsed_ms) *out_elapsed_ms = r.elapsed_ms;
        if (out_reprint) *out_reprint = r.reprint;
        *out_frame = make_tight_rgba16_from_result(r);
        spk_result_free(&r);
        if (!*out_frame) {
            spkwin::set_err(out_error, "out of memory allocating rgba16 frame");
            return SPKWIN_ERR_INTERNAL;
        }
        return SPKWIN_OK;
    } catch (const std::exception& e) {
        spkwin::set_err(out_error, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        spkwin::set_err(out_error, "render failed");
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_render_di(spkwin_session* session, spkwin_rgba16_frame** out_frame,
                                                  char** out_json) noexcept {
    try {
        if (!session || !session->raw || !out_frame) return SPKWIN_ERR_USER;
        *out_frame = nullptr;
        spk_result r{};
        char* tmp = nullptr;
        spk_status s;
        {
            std::lock_guard<std::mutex> lock(session->engine->api_mu);
            s = spk_render_digital_intermediate(session->raw, &r, &tmp);
            if (out_json) {
                *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
            }
            if (tmp) spk_string_free(tmp);
            if (s != SPK_OK) return map_spk_status(s);
        }
        *out_frame = make_tight_rgba16_from_result(r);
        spk_result_free(&r);
        return *out_frame ? SPKWIN_OK : SPKWIN_ERR_INTERNAL;
    } catch (const std::exception& e) {
        spkwin::set_err(out_json, e.what());
        return SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API spkwin_status spkwin_session_preview_stock_lut(spkwin_session* session, const char* print_stock,
                                                          const char* tier, spkwin_rgba16_frame** out_frame,
                                                          char** out_json) noexcept {
    try {
        if (!session || !session->raw || !print_stock || !tier || !out_frame) return SPKWIN_ERR_USER;
        *out_frame = nullptr;
        spk_result r{};
        char* tmp = nullptr;
        spk_status s;
        {
            std::lock_guard<std::mutex> lock(session->engine->api_mu);
            s = spk_preview_stock_lut(session->raw, print_stock, tier, &r, &tmp);
            if (out_json) {
                *out_json = tmp ? spkwin::dup_cstr(tmp) : spkwin::dup_cstr(spk_last_error(session->engine->raw));
            }
            if (tmp) spk_string_free(tmp);
            if (s != SPK_OK) return map_spk_status(s);
        }
        *out_frame = make_tight_rgba16_from_result(r);
        spk_result_free(&r);
        return *out_frame ? SPKWIN_OK : SPKWIN_ERR_INTERNAL;
    } catch (...) {
        return SPKWIN_ERR_INTERNAL;
    }
}

SPKWIN_API void spkwin_rgba16_frame_info(const spkwin_rgba16_frame* frame, uint32_t* out_w, uint32_t* out_h) noexcept {
    if (!frame) return;
    if (out_w) *out_w = frame->width;
    if (out_h) *out_h = frame->height;
}

SPKWIN_API const uint16_t* spkwin_rgba16_frame_data(const spkwin_rgba16_frame* frame) noexcept {
    return frame ? frame->rgba16.data() : nullptr;
}

SPKWIN_API void spkwin_rgba16_frame_free(spkwin_rgba16_frame* frame) noexcept {
    delete frame;
}

}  // extern "C"
