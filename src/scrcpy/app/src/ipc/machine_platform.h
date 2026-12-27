#ifndef SC_IPC_MACHINE_PLATFORM_H
#define SC_IPC_MACHINE_PLATFORM_H

#include "ipc/machine.h"

#include <stddef.h>
#include <stdlib.h>

#ifdef _WIN32
# include <windows.h>
typedef HANDLE sc_machine_thread;
# define SC_MACHINE_WORKER DWORD WINAPI
#else
# include <SDL3/SDL_thread.h>
typedef SDL_Thread *sc_machine_thread;
# define SC_MACHINE_WORKER int SDLCALL
#endif

#define SC_MACHINE_JOIN_MS 6000u
#define SC_MACHINE_GUARD_POLL_MS 100u

typedef SC_MACHINE_WORKER sc_machine_worker(void *);

enum sc_machine_signal {
    SC_MACHINE_TIMEOUT,
    SC_MACHINE_SHUTDOWN,
    SC_MACHINE_PARENT_EXIT,
    SC_MACHINE_WAIT_FAILED,
};

enum sc_machine_abort_code {
    SC_MACHINE_PARENT_TIMEOUT = 3,
    SC_MACHINE_GUARD_FAILED = 4,
    SC_MACHINE_IO_TIMEOUT = 5,
    SC_MACHINE_READER_TIMEOUT = 6,
    SC_MACHINE_WORKER_TIMEOUT = 7,
    SC_MACHINE_FOCUS_TIMEOUT = 8,
};

/** A stalled guard, worker or pipe must affect only this machine process. */
static inline _Noreturn void
sc_machine_abort(enum sc_machine_abort_code status) {
#ifdef _WIN32
    TerminateProcess(GetCurrentProcess(), status);
#endif
    _Exit(status);
}

bool sc_machine_platform_init(const struct sc_machine_config *config,
                              bool *start_muted);
void sc_machine_platform_destroy(void);

sc_machine_thread sc_machine_start_worker(sc_machine_worker *worker,
                                           const char *name);
void sc_machine_join_worker(sc_machine_thread thread, bool cancel_reader);

/** Partial progress is allowed. Zero means EOF or a terminal I/O error. */
size_t sc_machine_read(void *data, size_t length);
size_t sc_machine_write(const void *data, size_t length);

enum sc_machine_signal sc_machine_guard_wait(bool watch_parent);
void sc_machine_signal_shutdown(void);

bool sc_machine_timestamp(char utc[25], uint64_t *elapsed_us);
void sc_machine_process_metrics(struct sc_ipc_generation_metrics *metrics);

#endif
