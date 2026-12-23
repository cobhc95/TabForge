/* tfvst3 — minimal C interface to host VST3 plug-ins (built on the Steinberg VST3 SDK, MIT licence).
   Used only by TabForge's audio engine process (C# P/Invoke). All functions are called from the engine:
   tfv3_process on the audio thread, everything else on the engine's main (UI) thread.
   Every function returns 0 / a null handle on failure and never throws across the C boundary. */
#pragma once
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
#define TFV3_API __declspec(dllexport)

typedef struct tfv3_plugin tfv3_plugin; /* one plug-in instance (component + controller) */

typedef struct {
    int32_t sample_offset;  /* frame within the block */
    uint8_t status, data1, data2, pad;
} tfv3_midi;

/* Describes the audio-processor classes in a .vst3 bundle or file (instruments and effects).
   Writes up to max entries into names (each 128 bytes UTF-8) and is_instrument; returns the count. */
TFV3_API int32_t tfv3_list_classes(const wchar_t* path, char (*names)[128], int32_t* is_instrument, int32_t max);

/* Loads class `class_index` of the module, sets up stereo out (and stereo in for effects), activates it and
   starts processing. Returns null on failure (error text in error_out, 512 bytes UTF-8). */
TFV3_API tfv3_plugin* tfv3_create(const wchar_t* path, int32_t class_index, double sample_rate, int32_t max_block,
                                  char* error_out);

/* Processes one block: in/out are arrays of channel pointers (non-interleaved float); inputs may be null for
   instruments. Midi events: note on/off become VST3 note events, CC / pitch bend / program go through the
   IMidiMapping parameters when the plug-in offers them. Returns 1 on success. */
TFV3_API int32_t tfv3_process(tfv3_plugin* p, float** in, int32_t in_channels, float** out, int32_t out_channels,
                             int32_t frames, const tfv3_midi* events, int32_t event_count, double tempo, double ppq_pos,
                             int32_t playing);
/* tfv3_process plus the musical position: time signature (both > 0 to be valid) and the ppq position of the current
   bar's start (>= 0 to be valid); invalid values leave the matching ProcessContext flag clear. */
TFV3_API int32_t tfv3_process_ex(tfv3_plugin* p, float** in, int32_t in_channels, float** out, int32_t out_channels,
                                int32_t frames, const tfv3_midi* events, int32_t event_count, double tempo,
                                double ppq_pos, int32_t playing, int32_t time_sig_num, int32_t time_sig_den,
                                double bar_pos_ppq);

/* Saved state (component state + controller state in one blob). Preferred: tfv3_state_begin serialises once and
   returns the size (0 = no state / failure), tfv3_state_copy copies that blob into buffer (returns the size, or 0 when
   capacity is too small / nothing is pending) and always frees it; pass a null buffer to just free it.
   Legacy: tfv3_get_state returns the size needed when buffer is null (serialises on every call).
   tfv3_set_state returns 0 when the blob is malformed or the plug-in's component rejects it. */
TFV3_API int32_t tfv3_state_begin(tfv3_plugin* p);
TFV3_API int32_t tfv3_state_copy(tfv3_plugin* p, uint8_t* buffer, int32_t capacity);
TFV3_API int32_t tfv3_get_state(tfv3_plugin* p, uint8_t* buffer, int32_t capacity);
TFV3_API int32_t tfv3_set_state(tfv3_plugin* p, const uint8_t* data, int32_t size);

/* Editor: Windows attaches the view (kPlatformTypeHWND) to parent_hwnd; Linux attaches it (kPlatformTypeX11EmbedWindowID)
   to the X11 window id and macOS (kPlatformTypeNSView) to the NSView passed as parent_hwnd. Returns 1 and the preferred size. */
TFV3_API int32_t tfv3_has_editor(tfv3_plugin* p);
TFV3_API int32_t tfv3_open_editor(tfv3_plugin* p, void* parent_hwnd, int32_t* width, int32_t* height);
TFV3_API void    tfv3_close_editor(tfv3_plugin* p);
/* Editor size handshake. tfv3_editor_set_scale: the monitor scale (1.0 = 96 dpi) given to the view when the next editor
   opens, if it supports content scale. tfv3_editor_poll_resize: 1 and the size when the view asked to resize since the
   last call (the host sizes its window; nothing is resized here). tfv3_editor_set_size: tells a resizable view the size
   its window now has (checkSizeConstraint, then onSize). */
TFV3_API void    tfv3_editor_set_scale(tfv3_plugin* p, float scale);
TFV3_API int32_t tfv3_editor_poll_resize(tfv3_plugin* p, int32_t* width, int32_t* height);
TFV3_API void    tfv3_editor_set_size(tfv3_plugin* p, int32_t width, int32_t height);

/* Editor thread, about 30 times a second while the editor is open: applies the parameter values the processor reported
   (outputParameterChanges: meters, gain reduction, read-only displays) to the controller, delivers the processor <-> controller
   messages queued from other threads, and returns the plug-in's restart requests since the last call as a bit mask:
   1 latency changed (read tfv3_latency again), 2 bus layout changed, 4 reload requested, 8 parameter values changed (already
   re-read and sent to the processor). 0 for a null handle. */
TFV3_API int32_t tfv3_editor_idle(tfv3_plugin* p);
/* Runs the shim's internal checks (output-parameter ring, message copy, queued message delivery); 0 = all passed. */
TFV3_API int32_t tfv3_selftest(void);

/* Latency the plug-in reports, in samples. */
TFV3_API int32_t tfv3_latency(tfv3_plugin* p);

/* Offline (kOffline) or realtime processing mode; main thread only, while not processing. Returns 1 on success. */
TFV3_API int32_t tfv3_set_offline(tfv3_plugin* p, int32_t offline);
/* New sample rate / max block on a live instance (deactivate, setupProcessing, reactivate; state kept); main thread
   only, while not processing. Returns 1 on success; on 0 the old setup is restored when the plug-in allows it. */
TFV3_API int32_t tfv3_set_processing(tfv3_plugin* p, double sample_rate, int32_t max_block);
/* Tail the plug-in reports, in samples (0 = none, unknown or infinite). */
TFV3_API int32_t tfv3_tail(tfv3_plugin* p);

/* Parameters (generic plug-in controls panel; main thread only; values are VST3 normalized 0..1). tfv3_param_info: name 256 bytes and
   units 64 bytes UTF-8; step_count 0 = continuous; flags 1 read-only, 2 hidden, 4 program change, 8 bypass; any out pointer may be null.
   tfv3_param_text: the plug-in's own text for a value. tfv3_param_set: sets it on the controller and queues it for the processor. 1 = success. */
TFV3_API int32_t tfv3_param_count(tfv3_plugin* p);
TFV3_API int32_t tfv3_param_info(tfv3_plugin* p, int32_t index, uint32_t* id, char* name, char* units, int32_t* step_count,
                                 int32_t* flags, double* default_normalized, double* value_normalized);
TFV3_API int32_t tfv3_param_text(tfv3_plugin* p, uint32_t id, double normalized, char* out, int32_t capacity);
TFV3_API int32_t tfv3_param_set(tfv3_plugin* p, uint32_t id, double normalized);

/* Stops processing, deactivates, terminates and frees everything (safe with null). */
TFV3_API void tfv3_destroy(tfv3_plugin* p);

#ifdef __cplusplus
}
#endif
