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
enum { YUZU_FACE = 1, YUZU_POSE = 2, YUZU_PALM = 3 };
typedef struct yz_engine yz_engine;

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

// Status = 0 for success (including absence); nonzero for error. All text UTF-8.
// The caller owns all buffers. A handle is single-threaded, including destruction.
// face path is a directory containing the 3 models; pose path is one ONNX file.
// Palm accepts a single pinned TFLite. Only CPU or NPU, no fallback.
YUZU_API uint32_t yz_abi(void);
YUZU_API int yz_probe(char* message, uint32_t capacity);
YUZU_API int yz_create(uint32_t abi, int kind, const char* device, const char* path,
                       yz_engine** handle, char* message, uint32_t capacity);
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
YUZU_API void yz_destroy(yz_engine* handle);

#ifdef __cplusplus
}
#endif
