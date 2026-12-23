// tfportable: the thin C ABI TabForge's non-Windows (and opt-in dev) audio and MIDI backends call.
// Audio: miniaudio (public domain / MIT-0). MIDI: RtMidi (MIT-style). Everything here is a plain C function with
// simple types so the managed side needs no struct layouts: it loads the library with NativeLibrary and calls through
// function pointers. Not shipped in the Windows build.
#ifndef TFPORTABLE_H
#define TFPORTABLE_H

#ifdef _WIN32
#define TF_API __declspec(dllexport)
#else
#define TF_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define TF_ABI_VERSION 1

TF_API int tf_abi_version(void);

/* ---- Audio (miniaudio) ---- */

/* Called on the device's real-time thread. Playback: fill output (frames x channels, f32 interleaved). Capture: read input. */
typedef void (*tf_audio_data_cb)(void* user, float* output, const float* input, unsigned int frames);
/* reason: 1 stopped, 2 rerouted (default device changed), 3 interruption began, 4 interruption ended. */
typedef void (*tf_audio_event_cb)(void* user, int reason);

/* useNullBackend != 0: only miniaudio's null backend (no hardware; used by tests). NULL on failure. */
TF_API void* tf_audio_context_create(int useNullBackend);
TF_API void tf_audio_context_destroy(void* context);
TF_API int tf_audio_backend_name(void* context, char* name, int capacity);
TF_API int tf_audio_device_count(void* context, int isCapture);
/* Fills the UTF-8 name; maxChannels is 0 when the device does not say. Returns 0 on success. */
TF_API int tf_audio_device_info(void* context, int isCapture, int index, char* name, int capacity, int* isDefault, int* maxChannels, int* nativeRate);

/* deviceName NULL or empty: the default device. channels/sampleRate 0: the device's own. Returns a stream or NULL (error code in *error). */
TF_API void* tf_audio_stream_open(void* context, int isCapture, const char* deviceName, int channels, int sampleRate, int periodFrames,
                                  tf_audio_data_cb data, tf_audio_event_cb event, void* user,
                                  int* actualChannels, int* actualRate, int* latencyFrames, int* error);
TF_API int tf_audio_stream_start(void* stream);
TF_API int tf_audio_stream_stop(void* stream);
TF_API void tf_audio_stream_close(void* stream);

/* ---- MIDI (RtMidi) ---- */

/* Called on the MIDI driver thread with one complete message (sysex, clock and active sensing are ignored). */
typedef void (*tf_midi_message_cb)(void* user, const unsigned char* message, int length, double deltaSeconds);

TF_API int tf_midi_in_count(void);
TF_API int tf_midi_in_name(int index, char* name, int capacity);
TF_API void* tf_midi_in_open(int index, tf_midi_message_cb callback, void* user);
TF_API void tf_midi_in_close(void* port);

TF_API int tf_midi_out_count(void);
TF_API int tf_midi_out_name(int index, char* name, int capacity);
TF_API void* tf_midi_out_open(int index);
TF_API int tf_midi_out_send(void* port, const unsigned char* message, int length);
TF_API void tf_midi_out_close(void* port);

/* ---- Plug-in editor windows (macOS only: the other builds do not export these) ---- */

/* Main thread only. Starts the Cocoa application object of this process (no Dock icon); 1 when windows can be opened. */
TF_API int tf_window_begin(void);
/* A hidden window with a content area of width x height points, or NULL. x, y: its place from the top left of the main screen, used when hasPlace != 0 and a screen shows it. */
TF_API void* tf_window_open(const char* title, int width, int height, int dark, int onTop, int hasPlace, int x, int y);
/* The NSView a plug-in attaches its own view to. */
TF_API void* tf_window_view(void* window);
TF_API void tf_window_show(void* window);
TF_API void tf_window_size(void* window, int width, int height);
/* Fills the content size and the place; 1 when the user pressed the close button (the window stays until tf_window_close). */
TF_API int tf_window_state(void* window, int* width, int* height, int* x, int* y);
/* As the close button does (tests). */
TF_API void tf_window_ask_close(void* window);
TF_API void tf_window_close(void* window);
/* Handles the events that wait, then returns; waits up to waitMilliseconds for the first one. Works without any window: plug-ins need the main run loop. */
TF_API void tf_window_pump(int waitMilliseconds);

#ifdef __cplusplus
}
#endif
#endif
