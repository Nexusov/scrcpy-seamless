#include "ipc/machine.h"

#include <stdlib.h>
#include <string.h>
#include <SDL3/SDL.h>

#include "ipc/ipc_frame.h"
#include "ipc/ipc_json.h"
#include "ipc/machine_platform.h"
#include "ipc/machine_stream.h"

#define SC_MACHINE_QUEUE_ITEMS 64
#define SC_MACHINE_QUEUE_BYTES (2u * 1024u * 1024u)
#define SC_MACHINE_HANDSHAKE_MS 8000u
#define SC_MACHINE_WRITE_MS 5000u
#define SC_MACHINE_PARENT_STOP_MS 3000u
#define SC_MACHINE_FOCUS_MS 1000u

enum sc_machine_stop_cause {
    SC_MACHINE_STOP_NONE,
    SC_MACHINE_STOP_COMMAND,
    SC_MACHINE_STOP_PROTOCOL,
    SC_MACHINE_STOP_PARENT,
};

struct sc_machine_frame {
    uint8_t *data;
    size_t length;
};

struct sc_machine_state {
    sc_machine_thread reader_thread;
    sc_machine_thread writer_thread;
    sc_machine_thread guard_thread;
    SDL_Mutex *mutex;
    SDL_Mutex *stop_publication_mutex;
    SDL_Condition *queue_changed;
    struct sc_machine_frame queue[SC_MACHINE_QUEUE_ITEMS];
    size_t queue_head;
    size_t queue_count;
    size_t queue_bytes;
    size_t in_flight_bytes;
    size_t focus_pending;
    uint64_t max_request_id;
    uint64_t sequence;
    uint64_t handshake_deadline;
    atomic_uint_fast64_t write_deadline;
    _Atomic enum sc_machine_stop_cause stop_cause;
    atomic_bool terminal;
    bool closing;
    bool commands_closing;
    bool initialized;
    bool generation_metrics_negotiated;
    bool audio_mute_negotiated;
    bool audio_playback;
    atomic_bool muted;
    bool handshake_written;
    atomic_bool handshake_complete;
    char session_id[37];
    char attempt_id[37];
    struct sc_machine_stream stream;
    SDL_Window *window; // SDL main thread only
    void (*request_stop)(void *);
    void *stop_userdata;
};

static struct sc_machine_state machine;

/** The first cause survives subsequent EOF, Stop or parent loss. */
static void
sc_machine_request_stop(enum sc_machine_stop_cause cause) {
    enum sc_machine_stop_cause expected = SC_MACHINE_STOP_NONE;
    atomic_compare_exchange_strong(&machine.stop_cause, &expected, cause);

    SDL_LockMutex(machine.mutex);
    void (*callback)(void *) = machine.request_stop;
    void *userdata = machine.stop_userdata;
    SDL_UnlockMutex(machine.mutex);

    if (callback) {
        callback(userdata);
    }
}

static void
sc_machine_fail(void) {
    if (atomic_exchange(&machine.terminal, true)) {
        return;
    }

    sc_machine_request_stop(SC_MACHINE_STOP_PROTOCOL);
    SDL_LockMutex(machine.mutex);
    SDL_BroadcastCondition(machine.queue_changed);
    SDL_UnlockMutex(machine.mutex);
}

/** Read a complete bounded frame without reading bytes of the next frame. */
static bool
sc_machine_read_exact(void *buffer, size_t length) {
    uint8_t *cursor = buffer;
    while (length) {
        SDL_LockMutex(machine.mutex);
        bool closing = machine.commands_closing;
        SDL_UnlockMutex(machine.mutex);
        if (closing) {
            return false;
        }

        size_t count = sc_machine_read(cursor, length);

        if (!count) {
            return false;
        }
        cursor += count;
        length -= count;
    }
    return true;
}

/** Decode a single frame, abandoning this channel on every partial failure. */
static bool
sc_machine_read_message(struct sc_ipc_message *message) {
    uint8_t header[4];
    if (!sc_machine_read_exact(header, sizeof(header))) {
        return false;
    }
    uint32_t length = (uint32_t) header[0] |
        ((uint32_t) header[1] << 8) |
        ((uint32_t) header[2] << 16) |
        ((uint32_t) header[3] << 24);
    if (!length || length > SC_IPC_MAX_PAYLOAD) {
        return false;
    }
    uint8_t *payload = malloc(length);
    if (!payload) {
        return false;
    }
    bool ok = sc_machine_read_exact(payload, length) &&
              sc_ipc_json_decode(payload, length, message) == SC_IPC_JSON_OK;
    free(payload);
    return ok;
}

static bool
sc_machine_encode(const struct sc_ipc_message *message,
                  struct sc_machine_frame *frame) {
    uint8_t *payload = NULL;
    size_t length = 0;

    if (sc_ipc_json_encode(message, &payload, &length) != SC_IPC_JSON_OK) {
        return false;
    }

    enum sc_ipc_frame_status status =
        sc_ipc_frame_encode(payload, length, &frame->data, &frame->length);
    free(payload);
    return status == SC_IPC_FRAME_READY;
}

/** Assign lifecycle sequence and admit the complete frame under one lock. */
static bool
sc_machine_queue_message(struct sc_ipc_message *message, bool optional) {
    SDL_LockMutex(machine.mutex);

    // Metrics never compete for a queued slot or wait for a busy writer.
    if (optional && (machine.queue_count || machine.in_flight_bytes)) {
        SDL_UnlockMutex(machine.mutex);
        return false;
    }

    bool lifecycle = message->type == SC_IPC_LIFECYCLE;

    if (lifecycle) {
        message->sequence = machine.sequence + 1;
    }

    struct sc_machine_frame frame = {0};
    size_t available = SC_MACHINE_QUEUE_BYTES - machine.queue_bytes -
                       machine.in_flight_bytes;
    bool accepted = !machine.closing && !machine.terminal &&
                    machine.queue_count < SC_MACHINE_QUEUE_ITEMS &&
                    sc_machine_encode(message, &frame) &&
                    frame.length <= available;

    if (accepted) {
        if (lifecycle) {
            machine.sequence = message->sequence;
        }

        size_t tail = (machine.queue_head + machine.queue_count) %
                      SC_MACHINE_QUEUE_ITEMS;
        machine.queue[tail] = frame;
        machine.queue_count++;
        machine.queue_bytes += frame.length;
        SDL_SignalCondition(machine.queue_changed);
    }
    SDL_UnlockMutex(machine.mutex);

    if (!accepted) {
        free(frame.data);

        if (!optional) {
            sc_machine_fail();
        }
    }

    return accepted;
}

/** Only this thread writes framed bytes to the saved protocol stdout. */
static SC_MACHINE_WORKER
sc_machine_writer(void *userdata) {
    (void) userdata;
    for (;;) {
        SDL_LockMutex(machine.mutex);
        while (!machine.queue_count && !machine.closing && !machine.terminal) {
            SDL_WaitCondition(machine.queue_changed, machine.mutex);
        }
        if (!machine.queue_count || machine.terminal) {
            SDL_UnlockMutex(machine.mutex);
            return 0;
        }
        struct sc_machine_frame frame = machine.queue[machine.queue_head];
        machine.queue_head = (machine.queue_head + 1) % SC_MACHINE_QUEUE_ITEMS;
        machine.queue_count--;
        machine.queue_bytes -= frame.length;
        machine.in_flight_bytes = frame.length;
        machine.write_deadline = SDL_GetTicks() + SC_MACHINE_WRITE_MS;
        SDL_UnlockMutex(machine.mutex);

        size_t written = 0;
        while (written < frame.length) {
            size_t count = sc_machine_write(frame.data + written,
                                            frame.length - written);

            if (!count) {
                free(frame.data);
                sc_machine_fail();
                return 1;
            }
            written += count;
        }
        free(frame.data);
        SDL_LockMutex(machine.mutex);
        machine.write_deadline = 0;
        machine.in_flight_bytes = 0;
        if (!machine.handshake_written) {
            machine.handshake_written = true;
            SDL_BroadcastCondition(machine.queue_changed);
        }
        SDL_UnlockMutex(machine.mutex);
    }
}

/** An independent guard survives blocked protocol and rendering workers. */
static SC_MACHINE_WORKER
sc_machine_guard(void *userdata) {
    (void) userdata;
    uint64_t parent_deadline = 0;

    for (;;) {
        enum sc_machine_signal signal = sc_machine_guard_wait(!parent_deadline);

        if (signal == SC_MACHINE_SHUTDOWN) {
            return 0;
        }

        if (signal == SC_MACHINE_WAIT_FAILED) {
            sc_machine_abort(SC_MACHINE_GUARD_FAILED);
        }

        if (signal == SC_MACHINE_PARENT_EXIT) {
            parent_deadline = SDL_GetTicks() + SC_MACHINE_PARENT_STOP_MS;
            sc_machine_request_stop(SC_MACHINE_STOP_PARENT);
        }

        uint64_t now = SDL_GetTicks();

        if (parent_deadline) {
            if (now >= parent_deadline) {
                sc_machine_abort(SC_MACHINE_PARENT_TIMEOUT);
            }
            continue;
        }

        uint64_t write_deadline = atomic_load(&machine.write_deadline);

        if ((!machine.handshake_complete && now >= machine.handshake_deadline) ||
                (write_deadline && now >= write_deadline)) {
            sc_machine_abort(SC_MACHINE_IO_TIMEOUT);
        }
    }
}

static void
sc_machine_release(void) {
    SDL_DestroyCondition(machine.queue_changed);
    SDL_DestroyMutex(machine.stop_publication_mutex);
    SDL_DestroyMutex(machine.mutex);
    sc_machine_platform_destroy();
    memset(&machine, 0, sizeof(machine));
}

/** Establish exact parent ownership before waiting for protocol bytes. */
bool
sc_machine_init(const struct sc_machine_config *config) {
    if (!config || !config->session_id ||
            strlen(config->session_id) != 36 || !config->parent_pid) {
        return false;
    }
    bool nonzero_guid = false;
    for (size_t index = 0; index < 36; ++index) {
        char digit = config->session_id[index];
        bool hyphen = index == 8 || index == 13 || index == 18 || index == 23;
        if (hyphen ? digit != '-' : !((digit >= '0' && digit <= '9') ||
                                      (digit >= 'a' && digit <= 'f'))) {
            return false;
        }
        nonzero_guid |= !hyphen && digit != '0';
    }
    if (!nonzero_guid) {
        return false;
    }

    bool start_muted;

    if (!sc_machine_platform_init(config, &start_muted)) {
        return false;
    }

    atomic_init(&machine.muted, start_muted);
    atomic_init(&machine.terminal, false);
    atomic_init(&machine.stop_cause, SC_MACHINE_STOP_NONE);
    atomic_init(&machine.handshake_complete, false);
    atomic_init(&machine.write_deadline, 0);
    machine.audio_playback = config->audio_playback;
    strcpy(machine.session_id, config->session_id);
    machine.mutex = SDL_CreateMutex();
    machine.stop_publication_mutex = SDL_CreateMutex();
    machine.queue_changed = SDL_CreateCondition();

    if (!machine.mutex || !machine.stop_publication_mutex ||
            !machine.queue_changed) {
        sc_machine_release();
        return false;
    }

    machine.handshake_deadline = SDL_GetTicks() + SC_MACHINE_HANDSHAKE_MS;
    machine.writer_thread =
        sc_machine_start_worker(sc_machine_writer, "ipc-writer");

    if (!machine.writer_thread) {
        sc_machine_release();
        return false;
    }

    machine.guard_thread = sc_machine_start_worker(sc_machine_guard, "ipc-guard");

    if (!machine.guard_thread) {
        SDL_LockMutex(machine.mutex);
        machine.closing = true;
        SDL_BroadcastCondition(machine.queue_changed);
        SDL_UnlockMutex(machine.mutex);
        sc_machine_join_worker(machine.writer_thread, false);
        sc_machine_release();
        return false;
    }

    machine.initialized = true;
    return true;
}

/** Require exactly one valid hello before any native device operation. */
bool
sc_machine_handshake(void) {
    struct sc_ipc_message hello;
    struct sc_ipc_message result;
    if (!machine.initialized) {
        return false;
    }

    if (!sc_machine_read_message(&hello) ||
            sc_ipc_hello_evaluate(&hello, &result) != SC_IPC_JSON_OK ||
            !sc_machine_queue_message(&result, false)) {
        sc_machine_fail();
        return false;
    }
    SDL_LockMutex(machine.mutex);
    while (!machine.handshake_written && !machine.terminal &&
            SDL_GetTicks() < machine.handshake_deadline) {
        SDL_WaitConditionTimeout(machine.queue_changed, machine.mutex,
                                 SC_MACHINE_GUARD_POLL_MS);
    }
    bool delivered = machine.handshake_written && !machine.terminal;
    SDL_UnlockMutex(machine.mutex);
    if (!delivered) {
        sc_machine_fail();
        return false;
    }
    if (strcmp(result.status, "accepted")) {
        return false;
    }
    for (size_t index = 0; index < result.capabilities.count; ++index) {
        if (!strcmp(result.capabilities.values[index],
                    SC_IPC_GENERATION_METRICS_CAPABILITY)) {
            machine.generation_metrics_negotiated = true;
        } else if (!strcmp(result.capabilities.values[index],
                           SC_IPC_AUDIO_MUTE_CAPABILITY)) {
            machine.audio_mute_negotiated = true;
        }
    }
    if (atomic_load_explicit(&machine.muted, memory_order_relaxed) &&
            !machine.audio_mute_negotiated) {
        return false;
    }
    atomic_store(&machine.handshake_complete, true);
    return true;
}

/** Queue one correlated terminal result without claiming process completion. */
static bool
sc_machine_send_result(const struct sc_ipc_message *command,
                       const char *status) {
    struct sc_ipc_message result = {0};
    result.type = SC_IPC_COMMAND_RESULT;
    result.request_id = command->request_id;
    strcpy(result.session_id, machine.session_id);
    strcpy(result.command, command->command);
    strcpy(result.status, status);
    return sc_machine_queue_message(&result, false);
}

struct sc_machine_focus_request {
    struct sc_ipc_message command;
};

/** Execute focus only on the SDL main thread, then report the attempted action. */
static void SDLCALL
sc_machine_focus_on_main(void *userdata) {
    struct sc_machine_focus_request *focus = userdata;
    const char *status = "noWindow";
    if (machine.window) {
        status = SDL_RaiseWindow(machine.window) ? "applied" : "failed";
    }
    sc_machine_send_result(&focus->command, status);
    SDL_LockMutex(machine.mutex);
    machine.focus_pending--;
    SDL_UnlockMutex(machine.mutex);
    free(focus);
}

/** Handle negotiated commands in strictly increasing request order. */
static bool
sc_machine_dispatch(const struct sc_ipc_message *command) {
    SDL_LockMutex(machine.mutex);
    bool commands_closing = machine.commands_closing;
    SDL_UnlockMutex(machine.mutex);
    if (commands_closing) {
        return false;
    }
    if (command->type != SC_IPC_COMMAND ||
            strcmp(command->session_id, machine.session_id) ||
            command->request_id <= machine.max_request_id) {
        return false;
    }
    machine.max_request_id = command->request_id;
    if (!strcmp(command->command, "Stop")) {
        // SessionStopped cannot overtake the correlated acceptance frame.
        SDL_LockMutex(machine.stop_publication_mutex);
        sc_machine_request_stop(SC_MACHINE_STOP_COMMAND);
        bool accepted = sc_machine_send_result(command, "accepted");
        SDL_UnlockMutex(machine.stop_publication_mutex);
        return accepted;
    }
    if (sc_machine_stop_requested()) {
        return sc_machine_send_result(command, "invalidState");
    }
    bool mute = !strcmp(command->command, "MuteAudio");
    if (mute || !strcmp(command->command, "UnmuteAudio")) {
        if (!machine.audio_mute_negotiated) {
            return sc_machine_send_result(command, "unsupportedCommand");
        }
        if (!machine.audio_playback) {
            return sc_machine_send_result(command, "invalidState");
        }
        atomic_store_explicit(&machine.muted, mute, memory_order_relaxed);
        return sc_machine_send_result(command, "applied");
    }
    if (strcmp(command->command, "FocusWindow")) {
        return sc_machine_send_result(command, "unsupportedCommand");
    }
    struct sc_machine_focus_request *focus = malloc(sizeof(*focus));
    if (!focus) {
        return sc_machine_send_result(command, "failed");
    }
    focus->command = *command;
    SDL_LockMutex(machine.mutex);
    bool capacity = machine.focus_pending < SC_MACHINE_QUEUE_ITEMS;
    if (capacity) {
        machine.focus_pending++;
    }
    SDL_UnlockMutex(machine.mutex);
    if (!capacity) {
        free(focus);
        return sc_machine_send_result(command, "failed");
    }
    if (!SDL_RunOnMainThread(sc_machine_focus_on_main, focus, false)) {
        SDL_LockMutex(machine.mutex);
        machine.focus_pending--;
        SDL_UnlockMutex(machine.mutex);
        free(focus);
        return sc_machine_send_result(command, "failed");
    }
    return true;
}

/** A protocol error or pipe EOF is terminal and requests exact-session stop. */
static SC_MACHINE_WORKER
sc_machine_reader(void *userdata) {
    (void) userdata;
    for (;;) {
        struct sc_ipc_message message;
        bool valid = sc_machine_read_message(&message) &&
                     sc_machine_dispatch(&message);
        if (!valid) {
            SDL_LockMutex(machine.mutex);
            bool closing = machine.commands_closing || machine.closing;
            SDL_UnlockMutex(machine.mutex);
            if (closing) {
                return 0;
            }
            sc_machine_fail();
            return 1;
        }
    }
}

/** Start command dispatch only after the accepted handshake. */
bool
sc_machine_start(void (*request_stop)(void *), void *userdata) {
    if (!machine.handshake_complete || machine.reader_thread) {
        return false;
    }

    // Published before the reader starts; the guard may already be active.
    SDL_LockMutex(machine.mutex);

    if (sc_machine_stop_requested()) {
        SDL_UnlockMutex(machine.mutex);
        return false;
    }

    machine.request_stop = request_stop;
    machine.stop_userdata = userdata;
    SDL_UnlockMutex(machine.mutex);

    machine.reader_thread =
        sc_machine_start_worker(sc_machine_reader, "ipc-reader");
    return machine.reader_thread != NULL;
}

/** The command reader never touches the replaceable player or its stream. */
const atomic_bool *
sc_machine_audio_mute_flag(void) {
    return machine.audio_mute_negotiated && machine.audio_playback
         ? &machine.muted : NULL;
}

/** Machine route stays opt-in; legacy calls remain unchanged. */
bool
sc_machine_is_active(void) {
    return machine.initialized && machine.handshake_complete;
}

/** Main-thread attempt identity changes only when a new worker is launched. */
void
sc_machine_set_attempt_id(const char attempt_id[37], bool reconnecting) {
    if (!sc_machine_is_active()) {
        return;
    }
    strcpy(machine.attempt_id, attempt_id);
    sc_machine_stream_begin(&machine.stream, reconnecting);
}

/** A decoded byte or opened window is not the first presented video frame. */
void
sc_machine_on_frame_presented(void) {
    if (!sc_machine_is_active() ||
            !machine.attempt_id[0]) {
        return;
    }
    enum sc_machine_stream_event event = sc_machine_stream_presented(&machine.stream);

    if (event == SC_MACHINE_STREAM_NONE) {
        return;
    }
    sc_machine_emit_lifecycle(event == SC_MACHINE_STREAM_RESUMED ? "StreamResumed" :
                              "StreamStarted", "video", machine.attempt_id,
                              "none", "none");
}

/** The window pointer is owned and changed exclusively by the SDL main thread. */
void
sc_machine_set_window(SDL_Window *window) {
    machine.window = window;
}

static bool
sc_machine_emit_lifecycle_internal(const char *event_type, const char *subsystem,
                                   const char *attempt_id, const char *reason,
                                   const char *error,
                                   const struct sc_ipc_generation_metrics *metrics) {
    if (!machine.handshake_complete ||
            !event_type || !subsystem ||
            !reason || !error) {
        return false;
    }
    struct sc_ipc_message message = {0};
    message.type = SC_IPC_LIFECYCLE;
    strcpy(message.session_id, machine.session_id);
    if (attempt_id) {
        strcpy(message.connection_attempt_id, attempt_id);
    } else {
        message.connection_attempt_null = true;
    }
    strcpy(message.event_type, event_type);
    strcpy(message.subsystem, subsystem);
    strcpy(message.reason, reason);
    strcpy(message.error, error);
    if (metrics) {
        message.generation_metrics = *metrics;
    }

    if (!sc_machine_timestamp(message.utc, &message.monotonic_microseconds)) {
        if (!metrics) {
            sc_machine_fail();
        }
        return false;
    }

    bool session_stopped = !strcmp(event_type, "SessionStopped");

    if (session_stopped) {
        SDL_LockMutex(machine.stop_publication_mutex);
    }

    bool accepted = sc_machine_queue_message(&message, metrics != NULL);

    if (session_stopped) {
        SDL_UnlockMutex(machine.stop_publication_mutex);
    }

    return accepted;
}

bool
sc_machine_emit_lifecycle(const char *event_type, const char *subsystem,
                          const char *attempt_id, const char *reason,
                          const char *error) {
    return sc_machine_emit_lifecycle_internal(event_type, subsystem, attempt_id,
                                              reason, error, NULL);
}

void
sc_machine_emit_generation_metrics(const char attempt_id[37],
                                    struct sc_ipc_generation_metrics *metrics) {
    if (!attempt_id || !attempt_id[0] || !sc_machine_is_active() ||
        !machine.generation_metrics_negotiated) {
        return;
    }

    sc_machine_process_metrics(metrics);
    sc_machine_emit_lifecycle_internal("GenerationRetired", "native", attempt_id,
                                       "none", "none", metrics);
}

bool
sc_machine_stop_requested(void) {
    return atomic_load(&machine.stop_cause) != SC_MACHINE_STOP_NONE;
}

const char *
sc_machine_stop_reason(void) {
    enum sc_machine_stop_cause cause = atomic_load(&machine.stop_cause);

    if (cause == SC_MACHINE_STOP_COMMAND) {
        return "userStop";
    }

    if (cause == SC_MACHINE_STOP_PROTOCOL) {
        return "protocolError";
    }

    return "unknown";
}

/** End the read direction before sending terminal lifecycle observations. */
void
sc_machine_close_commands(void) {
    if (!machine.initialized || !machine.reader_thread) {
        return;
    }
    SDL_LockMutex(machine.mutex);
    machine.commands_closing = true;
    SDL_UnlockMutex(machine.mutex);
    sc_machine_join_worker(machine.reader_thread, true);
    machine.reader_thread = NULL;
    // SDL runs pending Focus callbacks on this same main thread.
    uint64_t focus_deadline = SDL_GetTicks() + SC_MACHINE_FOCUS_MS;
    for (;;) {
        SDL_LockMutex(machine.mutex);
        size_t pending = machine.focus_pending;
        SDL_UnlockMutex(machine.mutex);
        if (!pending) {
            break;
        }
        if (SDL_GetTicks() >= focus_deadline) {
            sc_machine_abort(SC_MACHINE_FOCUS_TIMEOUT);
        }
        SDL_PumpEvents();
    }
}

/** Settle workers before releasing buffers and the exact parent handle. */
void
sc_machine_destroy(void) {
    if (!machine.initialized) {
        return;
    }
    sc_machine_close_commands();
    SDL_LockMutex(machine.mutex);
    machine.closing = true;
    SDL_BroadcastCondition(machine.queue_changed);
    SDL_UnlockMutex(machine.mutex);
    sc_machine_join_worker(machine.writer_thread, false);
    sc_machine_signal_shutdown();
    sc_machine_join_worker(machine.guard_thread, false);

    for (size_t index = 0; index < machine.queue_count; ++index) {
        size_t slot = (machine.queue_head + index) % SC_MACHINE_QUEUE_ITEMS;
        free(machine.queue[slot].data);
    }
    sc_machine_release();
}
