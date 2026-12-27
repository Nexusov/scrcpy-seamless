#include "ipc/machine_platform.h"

#include <errno.h>
#include <fcntl.h>
#include <inttypes.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <sys/eventfd.h>
#include <sys/random.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>
#include <SDL3/SDL_timer.h>

#include "ipc/ipc_json.h"

#define SC_PROC_STARTTIME_FIELD 22
#define SC_MICROSECONDS_PER_SECOND 1000000u
#define SC_MACHINE_JOIN_POLL_MS 1u

static int protocol_input = -1;
static int protocol_output = -1;
static int parent_fd = -1;
static int commands_closed = -1;
static int shutdown_event = -1;
static uint64_t process_started_us;

/** Field 2 (comm) may contain spaces, newlines and closing parentheses. */
static bool
sc_machine_start_ticks(uint32_t pid, uint64_t *ticks) {
    char path[64];
    snprintf(path, sizeof(path), "/proc/%" PRIu32 "/stat", pid);
    int fd = open(path, O_RDONLY | O_CLOEXEC);

    if (fd < 0) {
        return false;
    }

    char stat[4096];
    ssize_t count = read(fd, stat, sizeof(stat) - 1);
    close(fd);

    if (count <= 0) {
        return false;
    }

    stat[count] = '\0';
    const char *field = strrchr(stat, ')');

    if (!field) {
        return false;
    }

    for (unsigned number = 3; number <= SC_PROC_STARTTIME_FIELD; ++number) {
        field = strchr(field, ' ');

        if (!field) {
            return false;
        }
        ++field;
    }

    char *end;
    errno = 0;
    *ticks = strtoull(field, &end, 10);
    return !errno && end != field && *end == ' ';
}

bool
sc_machine_prepare_stdio(void) {
    // Let failed writes surface as EPIPE. The exec adapter resets the mask.
    sigset_t signals;
    sigemptyset(&signals);
    sigaddset(&signals, SIGPIPE);

    if (pthread_sigmask(SIG_BLOCK, &signals, NULL)) {
        return false;
    }

    protocol_input = fcntl(STDIN_FILENO, F_DUPFD_CLOEXEC, STDERR_FILENO + 1);
    protocol_output = fcntl(STDOUT_FILENO, F_DUPFD_CLOEXEC, STDERR_FILENO + 1);
    int empty = open("/dev/null", O_RDONLY | O_CLOEXEC);
    bool ready = protocol_input >= 0 && protocol_output >= 0 &&
                 empty > STDERR_FILENO &&
                 dup2(empty, STDIN_FILENO) >= 0 &&
                 dup2(STDERR_FILENO, STDOUT_FILENO) >= 0;

    if (empty >= 0) {
        close(empty);
    }

    if (!ready) {
        sc_machine_platform_destroy();
        return false;
    }

    setbuf(stdout, NULL);
    setbuf(stderr, NULL);
    return true;
}

/** Recheck the direct parent after opening the stable, close-on-exec pidfd. */
static bool
sc_machine_open_parent(const struct sc_machine_config *config) {
    pid_t pid = getppid();

    if (pid <= 0 || (uint32_t) pid != config->parent_pid) {
        return false;
    }

    parent_fd = syscall(SYS_pidfd_open, pid, 0);
    struct pollfd parent = {.fd = parent_fd, .events = POLLIN};
    uint64_t created;
    return parent_fd >= 0 && sc_machine_start_ticks(pid, &created) &&
           created && created == config->parent_created &&
           getppid() == pid && poll(&parent, 1, 0) == 0;
}

bool
sc_machine_platform_init(const struct sc_machine_config *config,
                         bool *start_muted) {
    const char *mute = getenv("SCRCPY_SEAMLESS_START_MUTED");
    long rate = sysconf(_SC_CLK_TCK);
    uint64_t started;

    if (protocol_input < 0 || protocol_output < 0 ||
            (mute && (strcmp(mute, "1") || !config->audio_playback)) ||
            rate <= 0 || !sc_machine_start_ticks(getpid(), &started) ||
            !sc_machine_open_parent(config)) {
        sc_machine_platform_destroy();
        return false;
    }

    *start_muted = mute != NULL;
    process_started_us = started / rate * SC_MICROSECONDS_PER_SECOND +
                         started % rate * SC_MICROSECONDS_PER_SECOND / rate;
    commands_closed = eventfd(0, EFD_CLOEXEC | EFD_NONBLOCK);
    shutdown_event = eventfd(0, EFD_CLOEXEC | EFD_NONBLOCK);

    if (commands_closed < 0 || shutdown_event < 0) {
        sc_machine_platform_destroy();
        return false;
    }

    return true;
}

void
sc_machine_platform_destroy(void) {
    int *fds[] = {&protocol_input, &protocol_output, &parent_fd,
                  &commands_closed, &shutdown_event};

    for (size_t index = 0; index < sizeof(fds) / sizeof(*fds); ++index) {
        int *fd = fds[index];

        if (*fd >= 0) {
            close(*fd);
            *fd = -1;
        }
    }
}

static void
sc_machine_signal(int fd) {
    int result;
    do {
        result = eventfd_write(fd, 1);
    } while (result < 0 && errno == EINTR);

    if (result < 0) {
        sc_machine_abort(SC_MACHINE_GUARD_FAILED);
    }
}

sc_machine_thread
sc_machine_start_worker(sc_machine_worker *worker, const char *name) {
    return SDL_CreateThread(worker, name, NULL);
}

void
sc_machine_join_worker(sc_machine_thread thread, bool cancel_reader) {
    if (cancel_reader) {
        sc_machine_signal(commands_closed);
    }

    uint64_t deadline = SDL_GetTicks() + SC_MACHINE_JOIN_MS;

    while (SDL_GetThreadState(thread) != SDL_THREAD_COMPLETE) {
        if (SDL_GetTicks() >= deadline) {
            sc_machine_abort(cancel_reader ? SC_MACHINE_READER_TIMEOUT
                                           : SC_MACHINE_WORKER_TIMEOUT);
        }
        SDL_Delay(SC_MACHINE_JOIN_POLL_MS);
    }
    SDL_WaitThread(thread, NULL);
}

size_t
sc_machine_read(void *data, size_t length) {
    struct pollfd fds[] = {
        {.fd = commands_closed, .events = POLLIN},
        {.fd = protocol_input, .events = POLLIN},
    };

    for (;;) {
        int result = poll(fds, 2, -1);

        if (result < 0 && errno == EINTR) {
            continue;
        }

        if (result < 0 || fds[0].revents || !(fds[1].revents & POLLIN)) {
            return 0;
        }

        ssize_t count = read(protocol_input, data, length);

        if (count < 0 && errno == EINTR) {
            continue;
        }
        return count > 0 ? (size_t) count : 0;
    }
}

size_t
sc_machine_write(const void *data, size_t length) {
    ssize_t count;
    do {
        count = write(protocol_output, data, length);
    } while (count < 0 && errno == EINTR);
    return count > 0 ? (size_t) count : 0;
}

enum sc_machine_signal
sc_machine_guard_wait(bool watch_parent) {
    struct pollfd fds[] = {
        {.fd = shutdown_event, .events = POLLIN},
        {.fd = watch_parent ? parent_fd : -1, .events = POLLIN},
    };
    int result = poll(fds, 2, SC_MACHINE_GUARD_POLL_MS);

    if (!result || (result < 0 && errno == EINTR)) {
        return SC_MACHINE_TIMEOUT;
    }

    if (fds[0].revents & POLLIN) {
        return SC_MACHINE_SHUTDOWN;
    }

    if (fds[1].revents & (POLLIN | POLLHUP)) {
        return SC_MACHINE_PARENT_EXIT;
    }

    return SC_MACHINE_WAIT_FAILED;
}

void
sc_machine_signal_shutdown(void) {
    sc_machine_signal(shutdown_event);
}

bool
sc_machine_timestamp(char utc[25], uint64_t *elapsed_us) {
    // Linux starttime and CLOCK_BOOTTIME both include system suspend.
    struct timespec boot;
    struct timespec now;
    struct tm calendar;

    if (clock_gettime(CLOCK_BOOTTIME, &boot) ||
            clock_gettime(CLOCK_REALTIME, &now) ||
            !gmtime_r(&now.tv_sec, &calendar) ||
            !strftime(utc, 20, "%Y-%m-%dT%H:%M:%S", &calendar)) {
        return false;
    }

    uint64_t boot_us = (uint64_t) boot.tv_sec * SC_MICROSECONDS_PER_SECOND +
                       boot.tv_nsec / 1000;

    if (boot_us < process_started_us) {
        return false;
    }

    *elapsed_us = boot_us - process_started_us;
    return snprintf(utc + 19, 6, ".%03ldZ", now.tv_nsec / 1000000) == 5;
}

void
sc_machine_process_metrics(struct sc_ipc_generation_metrics *metrics) {
    FILE *statm = fopen("/proc/self/statm", "re");

    if (!statm) {
        return;
    }

    uint64_t resident;
    long page_size = sysconf(_SC_PAGESIZE);

    if (page_size > 0 && fscanf(statm, "%*s %" SCNu64, &resident) == 1) {
        sc_ipc_generation_metrics_set(metrics, SC_IPC_METRIC_WORKING_SET_BYTES,
                                      resident * page_size);
    }
    fclose(statm);
}

bool
sc_machine_new_attempt_id(char attempt_id[37]) {
    uint8_t bytes[16];
    ssize_t count;
    do {
        count = getrandom(bytes, sizeof(bytes), 0);
    } while (count < 0 && errno == EINTR);

    if (count != sizeof(bytes)) {
        return false;
    }

    // UUID version 4, RFC 4122 variant.
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    return snprintf(attempt_id, 37,
                    "%02x%02x%02x%02x-%02x%02x-%02x%02x-%02x%02x-"
                    "%02x%02x%02x%02x%02x%02x",
                    bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5],
                    bytes[6], bytes[7], bytes[8], bytes[9], bytes[10], bytes[11],
                    bytes[12], bytes[13], bytes[14], bytes[15]) == 36;
}
