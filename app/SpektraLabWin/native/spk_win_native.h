#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef _WIN32
#  ifndef NOMINMAX
#    define NOMINMAX
#  endif
#  include <windows.h>
#  ifdef SPK_WIN_NATIVE_EXPORTS
#    define SPKWIN_API __declspec(dllexport)
#  else
#    define SPKWIN_API __declspec(dllimport)
#  endif
#else
#  define SPKWIN_API
typedef void* HWND;
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct spkwin_engine spkwin_engine;
typedef struct spkwin_session spkwin_session;
typedef struct spkwin_float_frame spkwin_float_frame;
typedef struct spkwin_rgba16_frame spkwin_rgba16_frame;
typedef struct spkwin_viewport spkwin_viewport;

typedef enum spkwin_status {
    SPKWIN_OK = 0,
    SPKWIN_ERR_USER = -1,
    SPKWIN_ERR_FILE = -2,
    SPKWIN_ERR_ENGINE = -3,
    SPKWIN_ERR_GPU = -4,
    SPKWIN_ERR_CANCELLED = -5,
    SPKWIN_ERR_UNSUPPORTED = -6,
    SPKWIN_ERR_INTERNAL = -7
} spkwin_status;

/* --- File probing & metadata -------------------------------------------- */

typedef struct spkwin_probe_info {
    uint32_t width;
    uint32_t height;
    int32_t  orientation;       /* EXIF 1..8 */
    int32_t  is_raw;
    int32_t  has_as_shot_wb;
    double   as_shot_temp_k;
    double   as_shot_tint;
    double   iso;               /* 0 if absent */
    double   shutter_s;         /* 0 if absent */
    double   aperture;          /* 0 if absent */
    double   focal_mm;          /* 0 if absent */
    char     make[128];
    char     model[128];
    char     lens[256];
    char     datetime_original[64];
    char     kind[32];          /* "raw", "tiff", "jpeg", "png", "wic" */
} spkwin_probe_info;

typedef struct spkwin_decode_options {
    int32_t  raw_headroom;      /* 0 = compatible16, 1 = headroom */
    int32_t  has_custom_wb;     /* 1 = override temperature_k & tint on RAW compatible16 */
    double   temperature_k;
    double   tint;
    /* Optional custom lens correction applied on CPU before engine open (0 = off) */
    int32_t  apply_lens_custom;
    double   lens_distortion_k1;
    double   lens_vignetting_k1;
    double   lens_tca_r;
    double   lens_tca_b;
    /* Optional host aspect/gate cut (0 = off) */
    int32_t  has_cut;
    double   cut_x;             /* normalized [0..1] */
    double   cut_y;
    double   cut_w;
    double   cut_h;
} spkwin_decode_options;

/* --- Spot repair & double exposure & half-frame specs ------------------- */

typedef struct spkwin_repair_spot {
    float x0;       /* normalized [0..1] center/start */
    float y0;
    float x1;       /* normalized end (same as x0,y0 for spot) */
    float y1;
    float radius;   /* normalized to min(w,h) */
    int32_t has_shift;
    float shift_x;  /* normalized offset */
    float shift_y;
} spkwin_repair_spot;

typedef enum spkwin_double_blend_mode {
    SPKWIN_DOUBLE_ADDITIVE = 0,
    SPKWIN_DOUBLE_WEIGHTED = 1,
    SPKWIN_DOUBLE_SCREEN = 2,
    SPKWIN_DOUBLE_MULTIPLY = 3
} spkwin_double_blend_mode;

typedef struct spkwin_double_exposure_options {
    int32_t blend_mode;
    float   balance;        /* 0.0 = 100% frame A, 0.5 = equal, 1.0 = 100% frame B */
    float   offset_x;       /* normalized shift of frame B relative to A */
    float   offset_y;
    float   scale_b;        /* default 1.0 */
} spkwin_double_exposure_options;

typedef struct spkwin_half_frame_options {
    int32_t vertical;       /* 0 = side-by-side left|right, 1 = top|bottom */
    float   gap_ratio;      /* septum width as fraction of single frame long edge, e.g. 0.04 */
    float   exposure_a_ev;  /* linear exposure multiplier 2^ev before pairing */
    float   exposure_b_ev;
    float   septum_level;   /* scene linear value in divider gap (default 0.0f) */
} spkwin_half_frame_options;

/* --- Layer 2 adjustments (matches Mac Layer2Kernel / Layer2Local / LUT) - */

typedef struct spkwin_layer2_params {
    int32_t enabled;

    /* Tone & Basic */
    float temperature;          /* -100..100 */
    float tint;                 /* -100..100 */
    float exposure;             /* -3..3 EV */
    float contrast;             /* -50..50 */
    float brightness;           /* -50..50 */
    float highlights;           /* -100..100 */
    float shadows;              /* -100..100 */
    float whites;               /* -50..50 */
    float blacks;               /* -50..50 (negated into blackPoint inside Layer 2) */
    float saturation;           /* -100..100 */
    float vibrance;             /* -100..100 */
    float vignette_amount;      /* -100..100 */
    float vignette_midpoint;    /* 0..100 (default 50) */

    /* Color Balance (Master, Shadows, Midtones, Highlights): [hue_deg, sat_0_1, lum_-1_1, pad] */
    float cb_master[4];
    float cb_shadows[4];
    float cb_midtones[4];
    float cb_highlights[4];

    /* Channel Mixer rows (-100..100 offsets from identity; applied when mixer_active != 0) */
    int32_t mixer_active;
    float   mix_r[3];           /* defaults: 1, 0, 0 when direct weights */
    float   mix_g[3];
    float   mix_b[3];

    /* 8-Band HSL: red, orange, yellow, green, aqua, blue, purple, magenta (-100..100) */
    int32_t hsl_active;
    float   hsl_hue[8];
    float   hsl_sat[8];
    float   hsl_lum[8];

    /* Curves: 5 x 256 tables [row 0 = RGB, 1 = Luma, 2 = R, 3 = G, 4 = B] */
    int32_t curves_active;
    float   curves[5 * 256];

    /* Optional LUT step (applied after Layer 2 + local masks) */
    int32_t  lut_enabled;
    float    lut_intensity;     /* 0..1 */
    uint32_t lut_size;          /* N (e.g. 17, 33, 65) */
    uint32_t lut_encoding;      /* 0 = Display P3, 1 = sRGB, 2 = Rec.709 (BT.1886) */
    float    lut_dmin[3];
    float    lut_dmax[3];
    const float* lut_table;     /* (N*N*N*3) tightly packed float32, red fastest */

    /* Optional export sharpen (0 = off) */
    float sharpen_amount;       /* 0..2.0 */
    float sharpen_radius;       /* 0.5..3.0 */
} spkwin_layer2_params;

/* Local Print / Edit mask layer matching Layer2Local.swift (max 8) */
typedef struct spkwin_local_layer {
    int32_t enabled;
    float   coverage;           /* on * opacity, 0..1 */
    uint32_t width;
    uint32_t height;
    const uint16_t* mask_u16;   /* width * height 16-bit unorm */
    /* 11 deltas matching Layer2LocalBlock:
     * 0:exposure, 1:contrast, 2:brightness, 3:highlights, 4:shadows,
     * 5:blacks(blackPoint), 6:whites(whitePoint), 7:saturation, 8:vibrance,
     * 9:temperature, 10:tint */
    float delta[11];
} spkwin_local_layer;

typedef struct spkwin_scene_layer_desc {
    const uint16_t* mask_u16;   /* width * height 16-bit unorm */
    uint32_t width;
    uint32_t height;
    float    log_gain[3];       /* natural log of CAT16 cone gains */
    float    coverage;          /* on * opacity [0..1] */
} spkwin_scene_layer_desc;

typedef struct spkwin_view_state {
    float   zoom;               /* 0 or <= 0 => fit to canvas, > 0 => zoom multiplier */
    float   pan_x;              /* normalized canvas offset (-1..1) */
    float   pan_y;
    float   crop_x;             /* normalized crop rect [0..1] (default 0,0,1,1) */
    float   crop_y;
    float   crop_w;
    float   crop_h;
    float   straighten_deg;     /* -45..45 */
    int32_t rotate_steps;       /* 0..3 quarter turns clockwise */
    int32_t flip_h;
    int32_t flip_v;
    int32_t compare_mode;       /* 0=off, 1=split_wipe, 2=side_by_side, 3=hold_original */
    float   split_pos;          /* 0..1 */
    int32_t show_crop_grid;     /* 0=off, 1=rule_of_thirds */
    int32_t mask_overlay;       /* 0=off, 1=ruby_lith */
    float   bg_r;               /* canvas background linear/sRGB 0..1 */
    float   bg_g;
    float   bg_b;
} spkwin_view_state;

typedef struct spkwin_export_options {
    const char* output_path_utf8;
    const char* format;         /* "jpeg", "png8", "png16", "tiff16", "heif", "dpx10", "tiff_di" */
    const char* target_space;   /* "srgb", "display-p3", "adobe-rgb", "prophoto" */
    int32_t jpeg_quality;       /* 1..100 */
    uint32_t max_long_edge;     /* 0 = original size */
    uint32_t dpi;               /* default 300 (or 72) */
    int32_t overwrite;          /* 1 = allow overwrite */
    int32_t include_metadata;   /* 1 = embed EXIF */
    int32_t has_exif;
    spkwin_probe_info exif;
    /* Geometry & Layer 2 */
    float   crop_x, crop_y, crop_w, crop_h;
    float   straighten_deg;
    int32_t rotate_steps;
    int32_t flip_h, flip_v;
    /* Optional pre-rasterized RGBA8 watermark overlay in output/normalized space */
    const uint8_t* watermark_rgba8;
    uint32_t watermark_w;
    uint32_t watermark_h;
} spkwin_export_options;

typedef struct spkwin_sheet_item {
    spkwin_rgba16_frame* frame;
    spkwin_layer2_params layer2;
    const spkwin_local_layer* local_layers;
    uint32_t local_layer_count;
    float   crop_x, crop_y, crop_w, crop_h;
    int32_t rotate_steps;
    int32_t flip_h, flip_v;
    const char* caption_utf8;   /* optional text caption below frame */
} spkwin_sheet_item;

typedef struct spkwin_sheet_options {
    const char* output_path_utf8;
    const char* format;         /* "jpeg", "png8", "tiff16" */
    const char* target_space;   /* "srgb", "display-p3", "adobe-rgb", "prophoto" */
    uint32_t page_w;
    uint32_t page_h;
    uint32_t cols;
    uint32_t rows;
    uint32_t margin_px;
    uint32_t gap_px;
    uint32_t dpi;
    int32_t  jpeg_quality;
    int32_t  crop_marks;
    uint8_t  bg_rgb[3];
    uint8_t  text_rgb[3];
    int32_t  overwrite;
    const char* header_utf8;
} spkwin_sheet_options;

/* Print layout rectangles use pixel edges. Placed coordinates may extend
   outside the printable area for Fill. */
typedef struct spkwin_print_sheet_placement {
    int32_t area_x0, area_y0, area_x1, area_y1;
    int32_t placed_x0, placed_y0, placed_x1, placed_y1;
    float straighten_deg;
} spkwin_print_sheet_placement;

/* --- Engine lifecycle & queries ----------------------------------------- */

SPKWIN_API spkwin_engine* spkwin_engine_create(const char* resources_dir_utf8) noexcept;
SPKWIN_API void spkwin_engine_destroy(spkwin_engine* engine) noexcept;
SPKWIN_API const char* spkwin_last_error(spkwin_engine* engine) noexcept;
SPKWIN_API void spkwin_free_string(char* str) noexcept;
SPKWIN_API void spkwin_free_bytes(uint8_t* bytes) noexcept;

SPKWIN_API const char* spkwin_capabilities(spkwin_engine* engine) noexcept;
SPKWIN_API const char* spkwin_params_schema(spkwin_engine* engine) noexcept;
SPKWIN_API const char* spkwin_memory_report(spkwin_engine* engine) noexcept;
SPKWIN_API size_t spkwin_trim_pool(spkwin_engine* engine, size_t keep_bytes) noexcept;
SPKWIN_API spkwin_status spkwin_overscan_formats(char** out_json) noexcept;
SPKWIN_API const char* spkwin_print_lut_catalog(spkwin_engine* engine) noexcept;
SPKWIN_API spkwin_status spkwin_print_lut_table(spkwin_engine* engine, const char* print_stock,
                                               const float** out_table, uint32_t* out_size) noexcept;
SPKWIN_API spkwin_status spkwin_output_transform_json(spkwin_engine* engine,
                                                      const char* src_cs, const char* dst_cs,
                                                      char** out_json) noexcept;

/* --- Decode & CPU composition helpers ----------------------------------- */

SPKWIN_API spkwin_status spkwin_probe_file(const char* path_utf8, spkwin_probe_info* out_info, char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_thumbnail_rgba8(const char* path_utf8, uint32_t max_long_edge,
                                                uint8_t** out_rgba8, uint32_t* out_w, uint32_t* out_h,
                                                char** out_source, char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_decode_frame(const char* path_utf8, const spkwin_decode_options* opts,
                                             spkwin_float_frame** out_frame, spkwin_probe_info* out_info,
                                             char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_create_float_frame(uint32_t width, uint32_t height, uint32_t channels,
                                                   const float* rgb_data, spkwin_float_frame** out_frame) noexcept;
/* Resample a scene-linear frame in place. Mapping is normalized output -> source. */
SPKWIN_API spkwin_status spkwin_float_frame_resample(
    spkwin_float_frame* frame, uint32_t width, uint32_t height,
    const float output_to_source[9], char** out_error) noexcept;

SPKWIN_API void spkwin_float_frame_info(const spkwin_float_frame* frame, uint32_t* out_w, uint32_t* out_h,
                                        uint32_t* out_channels) noexcept;
SPKWIN_API const float* spkwin_float_frame_data(const spkwin_float_frame* frame) noexcept;
SPKWIN_API void spkwin_float_frame_free(spkwin_float_frame* frame) noexcept;

SPKWIN_API spkwin_status spkwin_compose_half_frame(const spkwin_float_frame* a, const spkwin_float_frame* b,
                                                   const spkwin_half_frame_options* opts,
                                                   spkwin_float_frame** out_frame, char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_compose_double_exposure(const spkwin_float_frame* a, const spkwin_float_frame* b,
                                                        const spkwin_double_exposure_options* opts,
                                                        spkwin_float_frame** out_frame, char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_apply_spot_repairs(spkwin_float_frame* frame,
                                                   const spkwin_repair_spot* spots, uint32_t count,
                                                   char** out_error) noexcept;

/* --- Develop Session ---------------------------------------------------- */

SPKWIN_API spkwin_session* spkwin_session_open(spkwin_engine* engine, const spkwin_float_frame* input,
                                               const char* params_delta_json, char** out_json) noexcept;
SPKWIN_API void spkwin_session_close(spkwin_session* session) noexcept;
SPKWIN_API spkwin_status spkwin_session_set_params(spkwin_session* session, const char* params_delta_json,
                                                   char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_get_params(spkwin_session* session, char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_solve(spkwin_session* session, const char* target,
                                              char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_set_scene_layers(spkwin_session* session,
                                                         const spkwin_scene_layer_desc* layers, uint32_t count,
                                                         const float frame_to_source[9], const char* stamp,
                                                         char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_scene_latitude(spkwin_session* session, const char* request_json,
                                                       char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_hdr_curve(spkwin_session* session, const char* request_json,
                                                  char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_overscan_geometry(spkwin_session* session, char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_render(spkwin_session* session, const char* tier, int32_t reprint,
                                               spkwin_rgba16_frame** out_frame, double* out_elapsed_ms,
                                               int32_t* out_reprint, char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_session_render_di(spkwin_session* session, spkwin_rgba16_frame** out_frame,
                                                  char** out_json) noexcept;
SPKWIN_API spkwin_status spkwin_session_preview_stock_lut(spkwin_session* session, const char* print_stock,
                                                          const char* tier, spkwin_rgba16_frame** out_frame,
                                                          char** out_json) noexcept;

SPKWIN_API void spkwin_rgba16_frame_info(const spkwin_rgba16_frame* frame, uint32_t* out_w, uint32_t* out_h) noexcept;
SPKWIN_API const uint16_t* spkwin_rgba16_frame_data(const spkwin_rgba16_frame* frame) noexcept;
SPKWIN_API void spkwin_rgba16_frame_free(spkwin_rgba16_frame* frame) noexcept;

/* --- Layer 2 & Analysis ------------------------------------------------- */

SPKWIN_API void spkwin_layer2_default_params(spkwin_layer2_params* out) noexcept;
SPKWIN_API void spkwin_view_default_state(spkwin_view_state* out) noexcept;

/* Applies Display P3 conversion + Layer 2 (+ optional local layers) into a tightly packed Display P3 RGBA16 frame. */
SPKWIN_API spkwin_status spkwin_layer2_apply(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             spkwin_rgba16_frame** out_p3_frame, char** out_error) noexcept;

/* Computes 4x256 Display P3 histogram after Layer 2: bins[0..255]=R, [256..511]=G, [512..767]=B, [768..1023]=L. */
SPKWIN_API spkwin_status spkwin_compute_histogram(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                                  const spkwin_layer2_params* layer2,
                                                  const spkwin_local_layer* local_layers, uint32_t local_count,
                                                  uint32_t out_bins_1024[1024], char** out_error) noexcept;

SPKWIN_API spkwin_status spkwin_compute_view_histogram(
    spkwin_engine* engine, spkwin_rgba16_frame* frame, const spkwin_layer2_params* layer2,
    const spkwin_local_layer* layers, uint32_t count, const spkwin_view_state* view,
    uint32_t bins[1024], char** out_error) noexcept;

SPKWIN_API spkwin_status spkwin_sample_pixel(spkwin_engine* engine, spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             float norm_u, float norm_v,
                                             float out_rgb_0_1[3], char** out_error) noexcept;

/* Generates a foreground saliency 16-bit mask from a Display P3 or ProPhoto RGBA16 frame (Subject mask starter). */
SPKWIN_API spkwin_status spkwin_compute_saliency_mask(const spkwin_rgba16_frame* frame,
                                                      uint32_t mask_w, uint32_t mask_h,
                                                      uint16_t* out_mask_u16) noexcept;

/* --- Hardware D3D11 Viewport (WPF HwndHost child HWND) ------------------ */

SPKWIN_API spkwin_viewport* spkwin_viewport_create(HWND parent_hwnd, spkwin_engine* engine,
                                                   int32_t width, int32_t height,
                                                   char** out_error) noexcept;
SPKWIN_API void spkwin_viewport_destroy(spkwin_viewport* vp) noexcept;
SPKWIN_API HWND spkwin_viewport_hwnd(const spkwin_viewport* vp) noexcept;
SPKWIN_API spkwin_status spkwin_viewport_resize(spkwin_viewport* vp, int32_t width, int32_t height) noexcept;
SPKWIN_API spkwin_status spkwin_viewport_set_source(spkwin_viewport* vp,
                                                    spkwin_rgba16_frame* developed_prophoto,
                                                    const spkwin_rgba16_frame* original_srgb_opt,
                                                    const spkwin_local_layer* local_layers,
                                                    uint32_t local_count,
                                                    int32_t active_overlay_layer_idx,
                                                    char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_viewport_set_layer2(spkwin_viewport* vp,
                                                    const spkwin_layer2_params* layer2,
                                                    char** out_error) noexcept;
SPKWIN_API spkwin_status spkwin_viewport_set_view_state(spkwin_viewport* vp,
                                                        const spkwin_view_state* state) noexcept;
SPKWIN_API spkwin_status spkwin_viewport_render(spkwin_viewport* vp, char** out_error) noexcept;

/* Renders current shader state to an offscreen RGBA8 buffer (exact agreement test & capture). */
SPKWIN_API spkwin_status spkwin_viewport_readback_rgba8(spkwin_viewport* vp, int32_t width, int32_t height,
                                                        uint8_t** out_rgba8, char** out_error) noexcept;

/* --- Export & Sheet Compositor ------------------------------------------ */

SPKWIN_API spkwin_status spkwin_export_image(spkwin_engine* engine,
                                             spkwin_rgba16_frame* prophoto_frame,
                                             const spkwin_layer2_params* layer2,
                                             const spkwin_local_layer* local_layers, uint32_t local_count,
                                             const spkwin_export_options* opts,
                                             char** out_error) noexcept;

SPKWIN_API spkwin_status spkwin_export_cube_lut(spkwin_engine* engine, const char* print_stock,
                                                const char* title, const char* output_path_utf8,
                                                int32_t overwrite, char** out_error) noexcept;

SPKWIN_API spkwin_status spkwin_export_sheet(spkwin_engine* engine,
                                             const spkwin_sheet_item* items, uint32_t item_count,
                                             const spkwin_sheet_options* opts,
                                             char** out_error) noexcept;

/* Encode a decoded linear ProPhoto frame without applying film simulation.
   Geometry is in the input frame; a null geometry leaves it intact. */
SPKWIN_API spkwin_status spkwin_render_source(
    spkwin_engine* engine, const spkwin_float_frame* source, const spkwin_view_state* geometry,
    uint32_t long_edge, int32_t output_srgb, spkwin_rgba16_frame** out_frame, char** out_error) noexcept;

SPKWIN_API spkwin_status spkwin_export_print_sheet(
    spkwin_engine* engine, const spkwin_sheet_item* item, const spkwin_sheet_options* opts,
    const spkwin_print_sheet_placement* placement, char** out_error) noexcept;

#ifdef __cplusplus
}
#endif
