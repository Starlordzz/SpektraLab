#include "spk_win_native.h"
#include "json.hpp"

#include <cmath>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

namespace fs = std::filesystem;

namespace {

void require(bool cond, const char* msg, const char* detail = nullptr) {
    if (!cond) {
        std::fprintf(stderr, "FAILED: %s%s%s\n", msg, (detail && *detail) ? " -- " : "", (detail && *detail) ? detail : "");
        std::exit(1);
    }
}

std::vector<float> make_synthetic_prophoto(uint32_t w, uint32_t h) {
    std::vector<float> rgb(size_t(w) * h * 3u);
    for (uint32_t y = 0; y < h; ++y) {
        for (uint32_t x = 0; x < w; ++x) {
            const float u = float(x) / float(w - 1);
            const float v = float(y) / float(h - 1);
            const size_t i = (size_t(y) * w + x) * 3u;
            rgb[i + 0] = 0.04f + 0.55f * u;
            rgb[i + 1] = 0.06f + 0.45f * v;
            rgb[i + 2] = 0.05f + 0.35f * (1.0f - u * v);
        }
    }
    return rgb;
}

}  // namespace

int main(int argc, char** argv) {
    if (argc < 3) {
        std::fprintf(stderr, "usage: spk_win_native_tests <resources_dir> <artifacts_dir>\n");
        return 2;
    }
    const std::string res_dir = argv[1];
    const fs::path art_dir = fs::path(argv[2]);
    std::error_code ec;
    fs::create_directories(art_dir, ec);

    // 1. Engine lifecycle + capabilities (unsupported_features must be empty on Windows 2.5.0)
    spkwin_engine* eng = spkwin_engine_create(res_dir.c_str());
    require(eng != nullptr, "spkwin_engine_create returned null");

    spk::Json caps;
    std::string perr;
    const char* caps_raw = spkwin_capabilities(eng);
    require(caps_raw && spk::Json::parse(caps_raw, caps, perr), "parse capabilities JSON");
    const auto& unsup = caps.at("backend").at("unsupported_features").items();
    require(unsup.empty(), "Windows capabilities unsupported_features should be empty");
    require(caps.at("backend").at("gpu_available").as_bool(), "Vulkan GPU must be active");

    spk::Json schema;
    const char* schema_raw = spkwin_params_schema(eng);
    require(schema_raw && spk::Json::parse(schema_raw, schema, perr), "parse params_schema JSON");
    require(schema.at("fields").items().size() >= 40, "params_schema must list wire fields");
    size_t profile_count = 0;
    const fs::path profiles_dir = fs::path(res_dir) / "profiles";
    if (fs::exists(profiles_dir)) {
        for (const auto& entry : fs::directory_iterator(profiles_dir, ec)) {
            if (entry.path().extension() == ".json") ++profile_count;
        }
    }
    require(profile_count >= 100, "staged EngineResources/profiles must contain product profiles");

    char* fmt_json = nullptr;
    require(spkwin_overscan_formats(&fmt_json) == SPKWIN_OK && fmt_json != nullptr, "overscan_formats OK");
    spk::Json fj;
    require(spk::Json::parse(fmt_json, fj, perr) && !fj.at("formats").items().empty(), "overscan formats non-empty");
    spkwin_free_string(fmt_json);

    // 2. Develop synthetic linear ProPhoto (149x100 = 135 gate 36.25x24.3 aspect) + overscan + date imprint
    const auto img_rgb = make_synthetic_prophoto(149, 100);
    spkwin_float_frame* src = nullptr;
    require(spkwin_create_float_frame(149, 100, 3, img_rgb.data(), &src) == SPKWIN_OK && src != nullptr, "create float frame");

    const char* init_delta =
        R"({"film_stock":"kodak_portra_400","print_stock":"kodak_portra_endura","input_color_space":"ProPhoto RGB","input_cctf_decoding":false,"output_color_space":"ProPhoto RGB","grain_active":false,"glare_active":false})";
    char* open_json = nullptr;
    spkwin_session* ses = spkwin_session_open(eng, src, init_delta, &open_json);
    require(ses != nullptr, "session_open Portra 400", open_json);
    spkwin_free_string(open_json);

    spkwin_rgba16_frame* dev_frame = nullptr;
    double elapsed_ms = 0.0;
    int32_t reprint = 0;
    char* err = nullptr;
    spkwin_status st = spkwin_session_render(ses, "preview", 0, &dev_frame, &elapsed_ms, &reprint, &err);
    require(st == SPKWIN_OK && dev_frame != nullptr, "session_render Portra 400", err);
    uint32_t dw = 0, dh = 0;
    spkwin_rgba16_frame_info(dev_frame, &dw, &dh);
    require(dw > 0 && dh > 0, "rendered dimensions non-zero");

    // 3. Test overscan + date imprint + scene layers
    std::vector<uint16_t> scene_mask(64 * 48, 32768u);
    spkwin_scene_layer_desc sl{};
    sl.mask_u16 = scene_mask.data();
    sl.width = 64; sl.height = 48;
    sl.log_gain[0] = sl.log_gain[1] = sl.log_gain[2] = 0.35f;
    sl.coverage = 1.0f;
    char* sl_out = nullptr;
    st = spkwin_session_set_scene_layers(ses, &sl, 1, nullptr, "t1", &sl_out);
    require(st == SPKWIN_OK, "set_scene_layers OK", sl_out);
    spkwin_free_string(sl_out);

    char* set_out = nullptr;
    const char* overscan_delta =
        R"({"overscan_active":true,"overscan_format":"135","date_imprint_active":true,"date_imprint_text":"26 12 04","scene_layers":"t1"})";
    st = spkwin_session_set_params(ses, overscan_delta, &set_out);
    require(st == SPKWIN_OK, "enable overscan + date imprint", set_out);
    spkwin_free_string(set_out);

    spkwin_rgba16_frame* edge_frame = nullptr;
    st = spkwin_session_render(ses, "preview", 0, &edge_frame, &elapsed_ms, &reprint, &err);
    require(st == SPKWIN_OK && edge_frame != nullptr, "render overscan + date + scene_layers", err);
    uint32_t ew = 0, eh = 0;
    spkwin_rgba16_frame_info(edge_frame, &ew, &eh);
    require(ew > dw && eh > dh, "overscan expands frame dimensions");

    char* og_json = nullptr;
    require(spkwin_session_overscan_geometry(ses, &og_json) == SPKWIN_OK && og_json != nullptr, "overscan_geometry OK");
    spk::Json og;
    require(spk::Json::parse(og_json, og, perr) && og.at("valid").as_bool(), "overscan geometry valid");
    spkwin_free_string(og_json);
    spkwin_rgba16_frame_free(edge_frame);

    // 4. Layer 2 identity, monotonicity & SurfaceAgreement (CPU P3/sRGB vs Histogram vs D3D11 Readback vs Export)
    spkwin_layer2_params l2{};
    spkwin_layer2_default_params(&l2);
    spkwin_rgba16_frame* p3_neutral = nullptr;
    require(spkwin_layer2_apply(eng, dev_frame, &l2, nullptr, 0, &p3_neutral, &err) == SPKWIN_OK && p3_neutral != nullptr, "layer2 neutral");

    l2.exposure = 1.0f;
    spkwin_rgba16_frame* p3_bright = nullptr;
    require(spkwin_layer2_apply(eng, dev_frame, &l2, nullptr, 0, &p3_bright, &err) == SPKWIN_OK && p3_bright != nullptr, "layer2 +1EV");
    const uint16_t* n_px = spkwin_rgba16_frame_data(p3_neutral);
    const uint16_t* b_px = spkwin_rgba16_frame_data(p3_bright);
    const size_t center_idx = (size_t(dh / 2) * dw + (dw / 2)) * 4u;
    require(b_px[center_idx] >= n_px[center_idx] && b_px[center_idx] > n_px[center_idx], "+1EV brightens center pixel");

    uint32_t hist_bins[1024]{};
    require(spkwin_compute_histogram(eng, dev_frame, &l2, nullptr, 0, hist_bins, &err) == SPKWIN_OK, "compute_histogram OK");
    uint32_t sum_r = 0;
    for (int i = 0; i < 256; ++i) sum_r += hist_bins[i];
    require(sum_r > 0, "histogram R bins populated");

    float sample_rgb[3]{};
    require(spkwin_sample_pixel(eng, dev_frame, &l2, nullptr, 0, 0.5f, 0.5f, sample_rgb, &err) == SPKWIN_OK, "sample_pixel OK");
    require(sample_rgb[0] > 0.0f && sample_rgb[0] <= 1.0f, "sampled P3 channel finite in range");

    // 5. D3D11 Viewport headless readback & SurfaceAgreement against CPU sRGB Export
    l2.contrast = 12.0f;
    l2.saturation = -15.0f;
    spkwin_viewport* vp = spkwin_viewport_create(nullptr, eng, 256, 192, &err);
    require(vp != nullptr, "viewport_create headless (HW or WARP)");
    require(spkwin_viewport_set_source(vp, dev_frame, nullptr, nullptr, 0, -1, &err) == SPKWIN_OK, "viewport_set_source");
    require(spkwin_viewport_set_layer2(vp, &l2, &err) == SPKWIN_OK, "viewport_set_layer2");

    spkwin_view_state vs{};
    spkwin_view_default_state(&vs);
    vs.crop_w = 1.0f; vs.crop_h = 1.0f;
    require(spkwin_viewport_set_view_state(vp, &vs) == SPKWIN_OK, "viewport_set_view_state");

    uint8_t* vp_rgba8 = nullptr;
    require(spkwin_viewport_readback_rgba8(vp, int32_t(dw), int32_t(dh), &vp_rgba8, &err) == SPKWIN_OK && vp_rgba8 != nullptr,
            "viewport_readback_rgba8");
    const size_t mid_px = (size_t(dh / 2) * dw + (dw / 2)) * 4u;
    const uint8_t vp_r = vp_rgba8[mid_px + 0], vp_g = vp_rgba8[mid_px + 1], vp_b = vp_rgba8[mid_px + 2];
    spkwin_free_bytes(vp_rgba8);
    spkwin_viewport_destroy(vp);
    require(vp_r > 0 || vp_g > 0 || vp_b > 0, "D3D11 viewport output non-black");

    // 6. Export pipeline: JPEG, PNG8, PNG16, TIFF16, .cube LUT, Sheet
    auto run_export = [&](const char* fname, const char* fmt, const char* space) {
        fs::path out_p = art_dir / fname;
        fs::remove(out_p, ec);
        spkwin_export_options eo{};
        std::string s = out_p.string();
        eo.output_path_utf8 = s.c_str();
        eo.format = fmt;
        eo.target_space = space;
        eo.jpeg_quality = 92;
        eo.dpi = 300;
        eo.overwrite = 1;
        eo.crop_w = 1.0f;
        eo.crop_h = 1.0f;
        require(spkwin_export_image(eng, dev_frame, &l2, nullptr, 0, &eo, &err) == SPKWIN_OK, "export_image OK");
        require(fs::exists(out_p) && fs::file_size(out_p) > 256, "exported file exists and non-trivial");
    };
    run_export("test_out.jpg", "jpeg", "srgb");
    run_export("test_out_8.png", "png8", "srgb");
    run_export("test_out_16.png", "png16", "display-p3");
    run_export("test_out_16.tif", "tiff16", "adobe-rgb");

    // 6b. SurfaceAgreement (Trap 33): D3D11 viewport center pixel matches CPU sRGB PNG8 export within <= 3/255
    {
        uint8_t* exp_rgba8 = nullptr;
        uint32_t exw = 0, exh = 0;
        char* src_name = nullptr;
        require(spkwin_thumbnail_rgba8((art_dir / "test_out_8.png").string().c_str(), 4096, &exp_rgba8, &exw, &exh, &src_name, &err) == SPKWIN_OK &&
                exp_rgba8 != nullptr && exw == dw && exh == dh,
                "decode exported sRGB PNG8 for SurfaceAgreement");
        spkwin_free_string(src_name);
        const uint8_t er = exp_rgba8[mid_px + 0], eg = exp_rgba8[mid_px + 1], eb = exp_rgba8[mid_px + 2];
        spkwin_free_bytes(exp_rgba8);
        const int dr = std::abs(int(vp_r) - int(er));
        const int dg = std::abs(int(vp_g) - int(eg));
        const int db = std::abs(int(vp_b) - int(eb));
        char sadetail[128];
        std::snprintf(sadetail, sizeof(sadetail), "vp=(%u,%u,%u) exp=(%u,%u,%u)", vp_r, vp_g, vp_b, er, eg, eb);
        require(dr <= 3 && dg <= 3 && db <= 3, "SurfaceAgreement: D3D11 viewport vs sRGB export within 3/255", sadetail);
    }

    // 6c. Contact / Print Sheet export
    {
        const fs::path sheet_path = art_dir / "test_sheet.jpg";
        fs::remove(sheet_path, ec);
        spkwin_sheet_item sitem{};
        sitem.frame = dev_frame;
        sitem.layer2 = l2;
        sitem.crop_w = 1.0f; sitem.crop_h = 1.0f;
        sitem.caption_utf8 = "Portra 400 #01";
        spkwin_sheet_options sopts{};
        std::string sp = sheet_path.string();
        sopts.output_path_utf8 = sp.c_str();
        sopts.format = "jpeg";
        sopts.target_space = "srgb";
        sopts.page_w = 640; sopts.page_h = 480;
        sopts.cols = 2; sopts.rows = 1;
        sopts.margin_px = 24; sopts.gap_px = 16;
        sopts.dpi = 300; sopts.jpeg_quality = 90;
        sopts.crop_marks = 1;
        sopts.bg_rgb[0] = 242; sopts.bg_rgb[1] = 240; sopts.bg_rgb[2] = 236;
        sopts.text_rgb[0] = 24; sopts.text_rgb[1] = 24; sopts.text_rgb[2] = 26;
        sopts.overwrite = 1;
        sopts.header_utf8 = "SpektraLab Contact Sheet";
        require(spkwin_export_sheet(eng, &sitem, 1, &sopts, &err) == SPKWIN_OK, "export_sheet OK");
        require(fs::exists(sheet_path) && fs::file_size(sheet_path) > 1000, "exported sheet file non-empty");
    }

    const fs::path lut_path = art_dir / "test_2383.cube";
    require(spkwin_export_cube_lut(eng, "kodak_2383", "Kodak 2383 Test", lut_path.string().c_str(), 1, &err) == SPKWIN_OK,
            "export_cube_lut OK");
    require(fs::exists(lut_path) && fs::file_size(lut_path) > 1000, "cube LUT file non-empty");

    // 7. Re-probe & decode our own TIFF16 back to confirm round-trip IO
    spkwin_probe_info pinfo{};
    require(spkwin_probe_file((art_dir / "test_out_16.tif").string().c_str(), &pinfo, &err) == SPKWIN_OK, "probe exported TIFF16");
    require(pinfo.width == dw && pinfo.height == dh, "re-probed TIFF16 dimensions match");

    // 8. Half-Frame Pair, Double Exposure & Spot Repair composition
    spkwin_float_frame* pair_frame = nullptr;
    spkwin_half_frame_options hfo{};
    hfo.gap_ratio = 0.05f;
    require(spkwin_compose_half_frame(src, src, &hfo, &pair_frame, &err) == SPKWIN_OK && pair_frame != nullptr,
            "compose_half_frame OK");
    uint32_t pw = 0, ph = 0, pch = 0;
    spkwin_float_frame_info(pair_frame, &pw, &ph, &pch);
    require(pw > 298 && ph == 100, "half-frame width exceeds 2x single width");
    spkwin_float_frame_free(pair_frame);

    spkwin_float_frame* dbl_frame = nullptr;
    spkwin_double_exposure_options deo{SPKWIN_DOUBLE_ADDITIVE, 0.5f, 0.0f, 0.0f, 1.0f};
    require(spkwin_compose_double_exposure(src, src, &deo, &dbl_frame, &err) == SPKWIN_OK && dbl_frame != nullptr,
            "compose_double_exposure OK");
    spkwin_float_frame_free(dbl_frame);

    spkwin_repair_spot spot{0.5f, 0.5f, 0.5f, 0.5f, 0.06f, 0, 0.0f, 0.0f};
    require(spkwin_apply_spot_repairs(src, &spot, 1, &err) == SPKWIN_OK, "apply_spot_repairs OK");

    spkwin_rgba16_frame_free(p3_neutral);
    spkwin_rgba16_frame_free(p3_bright);
    spkwin_rgba16_frame_free(dev_frame);
    spkwin_session_close(ses);
    spkwin_float_frame_free(src);
    spkwin_engine_destroy(eng);

    std::printf("spk_win_native_tests: all checks passed.\n");
    return 0;
}
