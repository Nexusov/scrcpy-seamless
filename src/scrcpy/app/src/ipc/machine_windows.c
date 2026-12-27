#include "ipc/machine_platform.h"

#include <fcntl.h>
#include <inttypes.h>
#include <io.h>
#include <stdio.h>
#include <psapi.h>
#include <rpc.h>

#include "ipc/ipc_json.h"

#define SC_MACHINE_IO_CHUNK 65536u

static HANDLE protocol_input;
static HANDLE protocol_output;
static HANDLE parent;
static HANDLE shutdown_event;
static LARGE_INTEGER counter_frequency;
static LARGE_INTEGER machine_process_started;

/** Isolate the original redirected stdout handle from all text and children. */
bool
sc_machine_prepare_stdio(void) {
    LARGE_INTEGER current_counter, frequency;
    FILETIME creation, exit_time, kernel, user, wall_now;
    if (!QueryPerformanceCounter(&current_counter) ||
            !QueryPerformanceFrequency(&frequency) ||
            !GetProcessTimes(GetCurrentProcess(), &creation, &exit_time,
                             &kernel, &user)) {
        return false;
    }
    GetSystemTimeAsFileTime(&wall_now);
    uint64_t created_ticks = ((uint64_t) creation.dwHighDateTime << 32) |
                             creation.dwLowDateTime;
    uint64_t wall_ticks = ((uint64_t) wall_now.dwHighDateTime << 32) |
                          wall_now.dwLowDateTime;
    if (wall_ticks < created_ticks) {
        return false;
    }
    uint64_t elapsed_100ns = wall_ticks - created_ticks;
    // Correlate the Windows creation timestamp with the monotonic QPC epoch.
    int64_t elapsed_counter = (int64_t) (elapsed_100ns / 10000000u) *
                              frequency.QuadPart +
                              (int64_t) (elapsed_100ns % 10000000u) *
                              frequency.QuadPart / 10000000u;
    machine_process_started.QuadPart = current_counter.QuadPart -
                                       elapsed_counter;
    HANDLE process = GetCurrentProcess();
    HANDLE original = GetStdHandle(STD_OUTPUT_HANDLE);
    HANDLE diagnostics = GetStdHandle(STD_ERROR_HANDLE);
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
    if (!original || original == INVALID_HANDLE_VALUE ||
            !diagnostics || diagnostics == INVALID_HANDLE_VALUE ||
            !input || input == INVALID_HANDLE_VALUE) {
        return false;
    }

    if (!DuplicateHandle(process, original, process, &protocol_output, 0,
                         FALSE, DUPLICATE_SAME_ACCESS)) {
        return false;
    }
    if (!SetHandleInformation(protocol_output, HANDLE_FLAG_INHERIT, 0) ||
            !SetHandleInformation(original, HANDLE_FLAG_INHERIT, 0) ||
            !SetHandleInformation(input, HANDLE_FLAG_INHERIT, 0) ||
            _setmode(_fileno(stdin), _O_BINARY) == -1 ||
            _dup2(_fileno(stderr), _fileno(stdout)) == -1 ||
            !SetStdHandle(STD_OUTPUT_HANDLE, diagnostics)) {
        CloseHandle(protocol_output);
        protocol_output = NULL;
        return false;
    }
    setbuf(stdout, NULL);
    setbuf(stderr, NULL);
    return true;
}

/** Validate the parent identity before trusting its PID as an owner. */
static HANDLE
sc_machine_open_parent(uint32_t pid, uint64_t created) {
    HANDLE handle = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION,
                                FALSE, pid);
    if (!handle) {
        return NULL;
    }
    FILETIME creation, exit_time, kernel, user;
    bool valid = GetProcessTimes(handle, &creation, &exit_time, &kernel, &user);
    if (!valid) {
        CloseHandle(handle);
        return NULL;
    }
    uint64_t actual = ((uint64_t) creation.dwHighDateTime << 32) |
                      creation.dwLowDateTime;
    if (!created || actual != created ||
            WaitForSingleObject(handle, 0) != WAIT_TIMEOUT ||
            !SetHandleInformation(handle, HANDLE_FLAG_INHERIT, 0)) {
        CloseHandle(handle);
        return NULL;
    }
    return handle;
}

bool
sc_machine_platform_init(const struct sc_machine_config *config,
                         bool *start_muted) {
    if (!protocol_output) {
        return false;
    }

    wchar_t initial[2];
    DWORD length = GetEnvironmentVariableW(L"SCRCPY_SEAMLESS_START_MUTED",
                                           initial, 2);
    if (!length) {
        if (GetLastError() != ERROR_ENVVAR_NOT_FOUND) {
            return false;
        }
    } else if (length != 1 || initial[0] != L'1' || !config->audio_playback) {
        return false;
    }

    *start_muted = length == 1;
    protocol_input = GetStdHandle(STD_INPUT_HANDLE);
    parent = sc_machine_open_parent(config->parent_pid, config->parent_created);

    if (!parent) {
        return false;
    }

    if (!QueryPerformanceFrequency(&counter_frequency) ||
            counter_frequency.QuadPart <= 0) {
        CloseHandle(parent);
        return false;
    }

    shutdown_event = CreateEventW(NULL, TRUE, FALSE, NULL);

    if (!shutdown_event) {
        CloseHandle(parent);
        return false;
    }

    return true;
}

void
sc_machine_platform_destroy(void) {
    CloseHandle(shutdown_event);
    CloseHandle(parent);
    CloseHandle(protocol_output);
    protocol_output = NULL;
}

sc_machine_thread
sc_machine_start_worker(sc_machine_worker *worker, const char *name) {
    (void) name;
    return CreateThread(NULL, 0, worker, NULL, 0, NULL);
}

void
sc_machine_join_worker(sc_machine_thread thread, bool cancel_reader) {
    ULONGLONG deadline = GetTickCount64() + SC_MACHINE_JOIN_MS;
    DWORD timeout = cancel_reader ? SC_MACHINE_GUARD_POLL_MS : SC_MACHINE_JOIN_MS;

    for (;;) {
        // A read may begin just after cancellation and before observing close.
        if (cancel_reader) {
            CancelSynchronousIo(thread);
        }

        DWORD result = WaitForSingleObject(thread, timeout);

        if (result == WAIT_OBJECT_0) {
            break;
        }

        if (result != WAIT_TIMEOUT || GetTickCount64() >= deadline) {
            sc_machine_abort(cancel_reader ? SC_MACHINE_READER_TIMEOUT
                                           : SC_MACHINE_WORKER_TIMEOUT);
        }
    }

    CloseHandle(thread);
}

size_t
sc_machine_read(void *data, size_t length) {
    DWORD count = 0;
    DWORD requested = length > SC_MACHINE_IO_CHUNK ? SC_MACHINE_IO_CHUNK
                                                   : (DWORD) length;
    return ReadFile(protocol_input, data, requested, &count, NULL) ? count : 0;
}

size_t
sc_machine_write(const void *data, size_t length) {
    DWORD count = 0;
    DWORD requested = length > SC_MACHINE_IO_CHUNK ? SC_MACHINE_IO_CHUNK
                                                   : (DWORD) length;
    return WriteFile(protocol_output, data, requested, &count, NULL) ? count : 0;
}

enum sc_machine_signal
sc_machine_guard_wait(bool watch_parent) {
    HANDLE watched[] = {shutdown_event, parent};
    DWORD result = WaitForMultipleObjects(watch_parent ? 2 : 1, watched, FALSE,
                                          SC_MACHINE_GUARD_POLL_MS);
    switch (result) {
        case WAIT_OBJECT_0:
            return SC_MACHINE_SHUTDOWN;
        case WAIT_OBJECT_0 + 1:
            return SC_MACHINE_PARENT_EXIT;
        case WAIT_TIMEOUT:
            return SC_MACHINE_TIMEOUT;
        default:
            return SC_MACHINE_WAIT_FAILED;
    }
}

void
sc_machine_signal_shutdown(void) {
    if (!SetEvent(shutdown_event)) {
        sc_machine_abort(SC_MACHINE_GUARD_FAILED);
    }
}

/** Format one real process-relative timestamp and a UTC millisecond timestamp. */
bool
sc_machine_timestamp(char utc[25], uint64_t *elapsed_us) {
    SYSTEMTIME now;
    GetSystemTime(&now);
    snprintf(utc, 25, "%04u-%02u-%02uT%02u:%02u:%02u.%03uZ",
             now.wYear % 10000u, now.wMonth % 100u, now.wDay % 100u,
             now.wHour % 100u, now.wMinute % 100u, now.wSecond % 100u,
             now.wMilliseconds % 1000u);
    LARGE_INTEGER counter;

    if (!QueryPerformanceCounter(&counter)) {
        return false;
    }

    uint64_t elapsed = counter.QuadPart - machine_process_started.QuadPart;
    *elapsed_us = elapsed / counter_frequency.QuadPart * 1000000u +
        (elapsed % counter_frequency.QuadPart) * 1000000u /
        counter_frequency.QuadPart;
    return true;
}

void
sc_machine_process_metrics(struct sc_ipc_generation_metrics *metrics) {
    PROCESS_MEMORY_COUNTERS_EX counters = {.cb = sizeof(counters)};
    if (GetProcessMemoryInfo(GetCurrentProcess(),
                             (PROCESS_MEMORY_COUNTERS *) &counters,
                             sizeof(counters))) {
        sc_ipc_generation_metrics_set(metrics, SC_IPC_METRIC_WORKING_SET_BYTES,
                                      counters.WorkingSetSize);
        sc_ipc_generation_metrics_set(metrics, SC_IPC_METRIC_PRIVATE_BYTES,
                                      counters.PrivateUsage);
    }
}

/** Use Windows' UUID generator for per-attempt identity. */
bool
sc_machine_new_attempt_id(char attempt_id[37]) {
    UUID uuid;
    RPC_STATUS status = UuidCreate(&uuid);
    if (status != RPC_S_OK && status != RPC_S_UUID_LOCAL_ONLY) {
        return false;
    }
    snprintf(attempt_id, 37,
             "%08" PRIx32 "-%04" PRIx16 "-%04" PRIx16 "-%04" PRIx16
             "-%02" PRIx8 "%02" PRIx8 "%02" PRIx8 "%02" PRIx8
             "%02" PRIx8 "%02" PRIx8,
             (uint32_t) uuid.Data1, (uint16_t) uuid.Data2,
             (uint16_t) uuid.Data3,
             (uint16_t) (((uint16_t) uuid.Data4[0] << 8) | uuid.Data4[1]),
             uuid.Data4[2], uuid.Data4[3], uuid.Data4[4], uuid.Data4[5],
             uuid.Data4[6], uuid.Data4[7]);
    return true;
}
