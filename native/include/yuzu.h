#pragma once
#include <stdint.h>

#if defined(_WIN32)
# if defined(YUZU_BUILD)
#  define YUZU_API __declspec(dllexport)
# else
#  define YUZU_API __declspec(dllimport)
# endif
#else
# define YUZU_API __attribute__((visibility("default")))
#endif
#ifdef __cplusplus
extern "C" {
#endif

#define YUZU_ABI 1u
enum { YUZU_FACE = 1, YUZU_POSE = 2, YUZU_PALM = 3, YUZU_TONGUE = 4, YUZU_HAND = 5 };
typedef struct yz_engine yz_engine;
typedef struct yz_amd yz_amd;

// Positions in original, unmirrored image pixels. Right = +X, down = +Y.
// Pose and face name the subject's anatomical side. Scores range from 0 to 1.
// YUZU_PALM only: wrist_l / wrist_r are up to two unordered candidates
// (descending score; no handedness label), other joint fields are zero.
typedef struct yz_point { float x, y, score; } yz_point;
typedef struct yz_result {
    uint32_t present;
    float confidence;
    // Degrees, +yaw looks image-right, +pitch down, +roll clockwise.
    float yaw, pitch, roll, blink_left, blink_right, jaw, smile;
    yz_point nose, shoulder_l, shoulder_r, elbow_l, elbow_r, wrist_l, wrist_r;
} yz_result;

// Extended observation. The original yz_run and 120-byte yz_result remain
// unchanged. Width and inner-lip gap are normalized by outer eye corner span.
typedef struct yz_lips {
    float funnel, pucker, stretch_left, stretch_right, close, press, width, gap;
} yz_lips;
typedef struct yz_sample { yz_result tracking; yz_lips lips; } yz_sample;

// Additional geometry in the original image's pixels. Face and palms occupy
// separate lanes. Shapes follow the unordered wrist slots, never handedness.
// middle is palm landmark 2 (middle finger base), size is detector box side.
typedef struct yz_palm_shape { yz_point middle; float size; } yz_palm_shape;
typedef struct yz_features { yz_point chin; float face_width; yz_palm_shape first, second; } yz_features;
typedef struct yz_motion_sample { yz_sample input; yz_features geometry; } yz_motion_sample;

// v1 additive extension. The optional detector consumes the exact same image
// through the face or palm ROI; old application entry points stay byte-identical.
// Direction uses the subject's axes. +horizontal = anatomical left (image
// right); +vertical = up. Extension is projected visibility, not distance.
// Root/tip are model estimates in original pixels. Zero score = no observation.
typedef struct yz_tongue {
    float score, extension, horizontal, vertical, root_x, root_y, tip_x, tip_y;
} yz_tongue;
typedef struct yz_xyz { float x, y, z; } yz_xyz;
typedef struct yz_hand {
    float score, subject_left;
    yz_xyz image[21];   // pixels, relative z, negative toward camera
    yz_xyz world[21];   // estimated metres around palm, aligned to image axes
} yz_hand;
// The three inner-lip gaps use interocular units. The v1 tracking.jaw
// remains the original combined signal. Diagnostics are transient.
typedef struct yz_diagnostics {
    float raw_jaw, left_gap, right_gap, eye_span_pixels;
    float detail_ms;        // wall time of child inference only
    uint32_t detail_count;  // actual ROI executions, not a detector flag
    float inner_band, band_quality; // local luminance support for weak openings
} yz_diagnostics;
typedef struct yz_live_sample {
    yz_motion_sample motion;
    yz_tongue tongue;
    yz_hand first, second;  // same unordered slots as palm detector
    yz_diagnostics diagnostics;
} yz_live_sample;

// Status = 0 for success (including absence); nonzero for error. All text UTF-8.
// The caller owns all buffers. A handle is single-threaded, including destruction.
// face path is a directory containing the 3 models; pose path is one ONNX file.
// Palm accepts a single pinned TFLite. Only CPU or NPU, no fallback.
YUZU_API uint32_t yz_abi(void);
YUZU_API int yz_probe(char* message, uint32_t capacity);
YUZU_API int yz_create(uint32_t abi, int kind, const char* device, const char* path,
                       yz_engine** handle, char* message, uint32_t capacity);
// Optional Windows ML path. The calling host validates and pins the ORT
// module, passes its OrtGetApiBase export and the certified catalog DLL.
// The graph directory contains verified ONNX equivalents for this backend.
// The engine holds a strong reference to its provider.
YUZU_API int yz_amd_open(uint32_t abi, void* get_api_base, const char* provider,
                        yz_amd** result, char* message, uint32_t capacity);
YUZU_API int yz_amd_create(uint32_t abi, yz_amd* provider, int kind, const char* path,
                          yz_engine** handle, char* message, uint32_t capacity);
YUZU_API void yz_amd_close(yz_amd* provider);
YUZU_API int yz_run(yz_engine* handle, const uint8_t* bgra, uint32_t bytes,
                    int width, int height, int stride, yz_result* result,
                    uint32_t result_bytes, char* message, uint32_t capacity);
YUZU_API uint32_t yz_sample_bytes(void);
YUZU_API int yz_run_with_lips(yz_engine* handle, const uint8_t* bgra, uint32_t bytes,
                              int width, int height, int stride, yz_sample* result,
                              uint32_t result_bytes, char* message, uint32_t capacity);
YUZU_API uint32_t yz_motion_bytes(void);
YUZU_API int yz_run_motion(yz_engine* handle, const uint8_t* bgra, uint32_t bytes,
                           int width, int height, int stride, yz_motion_sample* result,
                           uint32_t result_bytes, char* message, uint32_t capacity);
YUZU_API uint32_t yz_live_bytes(void);
// Optional "detail" must be a distinct, single-threaded handle. Valid pairs
// are FACE+TONGUE and PALM+HAND. No pointer to caller pixels is retained.
// A standalone TONGUE/HAND here accepts an already aligned square for tests.
YUZU_API int yz_run_live(yz_engine* handle, yz_engine* detail, const uint8_t* bgra, uint32_t bytes,
                         int width, int height, int stride, yz_live_sample* result,
                         uint32_t result_bytes, char* message, uint32_t capacity);
YUZU_API void yz_destroy(yz_engine* handle);

#ifdef __cplusplus
}
#endif
