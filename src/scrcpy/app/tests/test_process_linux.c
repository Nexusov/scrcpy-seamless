#include "common.h"

#include <assert.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

#include "util/process.h"

static unsigned
open_descriptor_count(void) {
    DIR *directory = opendir("/proc/self/fd");
    assert(directory);
    unsigned count = 0;

    while (readdir(directory)) {
        ++count;
    }

    assert(!closedir(directory));
    return count;
}

static void
test_failed_exec(void) {
    const char *const command[] = {"/dev/null/nonexistent", NULL};
    sc_pid pid = SC_PROCESS_NONE;
    sc_pipe input, output, error;
    unsigned before = open_descriptor_count();
    assert(sc_process_execute_p(command, &pid, 0, &input, &output, &error)
           == SC_PROCESS_ERROR_MISSING_BINARY);
    assert(waitpid(-1, NULL, WNOHANG) == -1 && errno == ECHILD);
    assert(open_descriptor_count() == before);
}

static void
test_child_streams(void) {
    const char *const command[] = {"/proc/self/exe", "--echo", NULL};
    sc_pid pid;
    sc_pipe input, output, error;
    unsigned before = open_descriptor_count();
    assert(sc_process_execute_p(command, &pid, 0, &input, &output, &error)
           == SC_PROCESS_SUCCESS);
    assert(fcntl(input, F_GETFD) == FD_CLOEXEC);
    assert(fcntl(output, F_GETFD) == FD_CLOEXEC);
    assert(fcntl(error, F_GETFD) == FD_CLOEXEC);
    assert(write(input, "x", 1) == 1);
    sc_pipe_close(input);
    char value;
    assert(sc_pipe_read(output, &value, 1) == 1 && value == 'x');
    assert(sc_pipe_read(error, &value, 1) == 1 && value == 'y');
    sc_pipe_close(output);
    sc_pipe_close(error);
    assert(sc_process_wait(pid, false) == 0);
    sc_process_close(pid);
    assert(open_descriptor_count() == before);
}

static void
test_query_streams(void) {
    const char *const command[] = {"/proc/self/exe", "--query", NULL};
    sc_pid pid;
    sc_pipe output;
    unsigned before = open_descriptor_count();
    assert(sc_process_execute_p(command, &pid, SC_PROCESS_NO_STDERR,
                                NULL, &output, NULL) == SC_PROCESS_SUCCESS);
    char value;
    assert(sc_pipe_read(output, &value, 1) == 1 && value == 'z');
    assert(sc_pipe_read(output, &value, 1) == 0);
    sc_pipe_close(output);
    assert(sc_process_wait(pid, true) == 0);
    assert(open_descriptor_count() == before);
}

int
main(int argc, char **argv) {
    if (argc == 2 && !strcmp(argv[1], "--echo")) {
        sigset_t mask;
        assert(!sigprocmask(SIG_SETMASK, NULL, &mask));
        assert(!sigismember(&mask, SIGPIPE));
        char value;
        assert(read(STDIN_FILENO, &value, 1) == 1);
        assert(write(STDOUT_FILENO, &value, 1) == 1);
        assert(write(STDERR_FILENO, "y", 1) == 1);
        return 0;
    }

    if (argc == 2 && !strcmp(argv[1], "--query")) {
        char value;
        assert(read(STDIN_FILENO, &value, 1) == 0);
        assert(write(STDOUT_FILENO, "z", 1) == 1);
        return 0;
    }

    // Machine stdio blocks SIGPIPE. ADB must get an independent signal mask.
    sigset_t mask;
    sigemptyset(&mask);
    sigaddset(&mask, SIGPIPE);
    assert(!sigprocmask(SIG_BLOCK, &mask, NULL));
    test_failed_exec();
    test_child_streams();
    test_query_streams();
    return 0;
}
