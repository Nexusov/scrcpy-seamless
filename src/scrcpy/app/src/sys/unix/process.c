#include "util/process.h"

#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/types.h>
#include <sys/wait.h>
#include <unistd.h>

#include "util/log.h"

extern char **environ;

struct sc_process_pipe {
    int local;
    int remote;
};

static int
sc_process_open_pipe(struct sc_process_pipe *channel, int stream) {
    // A concurrent USB probe must never inherit another child's pipe.
    int ends[2];
#ifdef __linux__
    if (pipe2(ends, O_CLOEXEC) == -1) {
        return errno;
    }
#else
    if (pipe(ends) == -1) {
        return errno;
    }

    if (fcntl(ends[0], F_SETFD, FD_CLOEXEC) == -1
            || fcntl(ends[1], F_SETFD, FD_CLOEXEC) == -1) {
        int error = errno;
        close(ends[0]);
        close(ends[1]);
        return error;
    }
#endif

    bool input = stream == STDIN_FILENO;
    channel->local = ends[input ? 1 : 0];
    channel->remote = ends[input ? 0 : 1];

    // A closed standard descriptor could be reused by pipe(). Keep dup2
    // sources clear of all three destinations in the ordered spawn actions.
    if (channel->remote <= STDERR_FILENO) {
        int moved = fcntl(channel->remote, F_DUPFD_CLOEXEC, STDERR_FILENO + 1);

        if (moved == -1) {
            return errno;
        }
        close(channel->remote);
        channel->remote = moved;
    }

    return 0;
}

enum sc_process_result
sc_process_execute_p(const char *const argv[], sc_pid *pid, unsigned flags,
                     int *pin, int *pout, int *perr) {
    int *requested[] = {pin, pout, perr};
    bool discard[] = {true, flags & SC_PROCESS_NO_STDOUT,
                      flags & SC_PROCESS_NO_STDERR};
    struct sc_process_pipe channels[] = {{-1, -1}, {-1, -1}, {-1, -1}};
    posix_spawn_file_actions_t actions;
    int error = posix_spawn_file_actions_init(&actions);

    if (error) {
        return SC_PROCESS_ERROR_GENERIC;
    }

    posix_spawnattr_t attr;
    error = posix_spawnattr_init(&attr);

    if (error) {
        posix_spawn_file_actions_destroy(&actions);
        return SC_PROCESS_ERROR_GENERIC;
    }

    // SDL workers and machine stdio block signals that ADB should receive.
    sigset_t mask;
    sigemptyset(&mask);
    error = posix_spawnattr_setsigmask(&attr, &mask);

    if (!error) {
        error = posix_spawnattr_setflags(&attr, POSIX_SPAWN_SETSIGMASK);
    }

    for (int stream = STDIN_FILENO; !error && stream <= STDERR_FILENO; ++stream) {
        if (requested[stream]) {
            error = sc_process_open_pipe(&channels[stream], stream);

            if (!error) {
                error = posix_spawn_file_actions_adddup2(&actions,
                    channels[stream].remote, stream);
            }
        } else if (discard[stream]) {
            int mode = stream == STDIN_FILENO ? O_RDONLY : O_WRONLY;
            error = posix_spawn_file_actions_addopen(&actions, stream,
                                                       "/dev/null", mode, 0);
        }
    }

    if (!error) {
        error = posix_spawnp(pid, argv[0], &actions, &attr,
                             (char *const *) argv, environ);
    }
    posix_spawnattr_destroy(&attr);
    posix_spawn_file_actions_destroy(&actions);

    for (size_t stream = 0; stream < ARRAY_LEN(channels); ++stream) {
        if (channels[stream].remote < 0) {
            continue;
        }
        close(channels[stream].remote);

        if (error) {
            close(channels[stream].local);
        } else {
            *requested[stream] = channels[stream].local;
        }
    }

    if (error) {
        LOGE("Could not start child process: %s", strerror(error));
        return error == ENOENT || error == ENOTDIR
             ? SC_PROCESS_ERROR_MISSING_BINARY : SC_PROCESS_ERROR_GENERIC;
    }

    return SC_PROCESS_SUCCESS;
}

bool
sc_process_terminate(pid_t pid) {
    if (pid <= 0) {
        LOGE("Requested to kill %d, this is an error. Please report the bug.\n",
             (int) pid);
        abort();
    }
    return kill(pid, SIGKILL) != -1;
}

sc_exit_code
sc_process_wait(pid_t pid, bool close) {
    int code;
    int options = WEXITED;
    if (!close) {
        options |= WNOWAIT;
    }

    siginfo_t info;
    int r;
    do {
        r = waitid(P_PID, pid, &info, options);
    } while (r == -1 && errno == EINTR);

    if (r == -1 || info.si_code != CLD_EXITED) {
        // could not wait, or exited unexpectedly, probably by a signal
        code = SC_EXIT_CODE_NONE;
    } else {
        code = info.si_status;
    }
    return code;
}

void
sc_process_close(pid_t pid) {
    sc_process_wait(pid, true); // ignore exit code
}

ssize_t
sc_pipe_read(int pipe, char *data, size_t len) {
    ssize_t count;
    do {
        count = read(pipe, data, len);
    } while (count == -1 && errno == EINTR);
    return count;
}

void
sc_pipe_close(int pipe) {
    if (close(pipe)) {
        perror("close pipe");
    }
}
