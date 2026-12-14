#include "common.h"

#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <SDL3/SDL.h>

#include "adb/adb.h"
#include "file_pusher.h"

#define TEST_REQUEST_COUNT 3

static bool test_thread_create(sc_thread *thread, sc_thread_fn function,
                                const char *name, void *userdata);
static void test_thread_join(sc_thread *thread, int *status);
static void test_free(void *pointer);

/* Keep production initialization, request admission, worker and destruction;
 * hold only worker entry until Stop, and observe real destructor releases. */
#define sc_thread_create test_thread_create
#define sc_thread_join test_thread_join
#define free test_free
#include "../src/file_pusher.c"
#undef free
#undef sc_thread_join
#undef sc_thread_create

static sc_mutex worker_mutex;
static sc_cond worker_condition;
static bool worker_released;
static sc_thread_fn *worker_function;
static void *worker_userdata;
static void *queue_storage;
static char *request_paths[TEST_REQUEST_COUNT];
static unsigned queue_releases;
static unsigned request_releases;
static unsigned worker_starts;
static unsigned worker_joins;
static struct sc_file_pusher *transfer_pusher;
static char *scan_path;
static bool transfer_succeeds;
static bool scan_accepted;
static unsigned scan_requests;
static unsigned scan_path_releases;

/** Observe actual release of admitted payloads and separately retained storage. */
static void
test_free(void *pointer) {

    if (pointer && pointer == scan_path) {
        ++scan_path_releases;
    }

    if (pointer && pointer == queue_storage) {
        ++queue_releases;
    }

    for (unsigned index = 0; index < TEST_REQUEST_COUNT; ++index) {

        if (pointer && pointer == request_paths[index]) {
            ++request_releases;
        }
    }

    free(pointer);
}

/** Hold a real worker before production entry until its owner requests Stop. */
static int
test_worker(void *userdata) {
    assert(userdata == worker_userdata);
    sc_mutex_lock(&worker_mutex);

    while (!worker_released) {
        sc_cond_wait(&worker_condition, &worker_mutex);
    }

    sc_mutex_unlock(&worker_mutex);
    return worker_function(userdata);
}

/** Interpose only worker scheduling, without starting any external operation. */
static bool
test_thread_create(sc_thread *thread, sc_thread_fn function,
                    const char *name, void *userdata) {
    ++worker_starts;
    worker_function = function;
    worker_userdata = userdata;
    return sc_thread_create(thread, test_worker, name, userdata);
}

/** Release the gated worker after Stop and retain the real join dependency. */
static void
test_thread_join(sc_thread *thread, int *status) {
    struct sc_file_pusher *pusher = worker_userdata;
    assert(pusher->stopped);
    sc_mutex_lock(&worker_mutex);
    worker_released = true;
    sc_cond_signal(&worker_condition);
    sc_mutex_unlock(&worker_mutex);
    sc_thread_join(thread, status);
    ++worker_joins;
}

/** Any accidental ADB install is a test failure, never an external operation. */
bool
sc_adb_install(struct sc_intr *intr, const char *serial, const char *local,
                unsigned flags) {
    (void) intr;
    (void) serial;
    (void) local;
    (void) flags;
    assert(!"ADB install must not run in a lifetime test");
    return false;
}

/** Only the explicit controlled transfer reaches this double. */
bool
sc_adb_push(struct sc_intr *intr, const char *serial, const char *local,
             const char *remote, unsigned flags) {
    (void) intr;
    (void) serial;
    (void) local;
    (void) remote;
    (void) flags;
    assert(transfer_pusher);
    if (!transfer_succeeds) {
        sc_file_pusher_stop(transfer_pusher);
    }
    return transfer_succeeds;
}

bool
sc_controller_push_msg(struct sc_controller *controller,
                       const struct sc_control_msg *message) {
    assert(transfer_pusher && transfer_succeeds);
    assert(controller == transfer_pusher->controller);
    assert(message->type == SC_CONTROL_MSG_TYPE_SCAN_FILE);
    assert(!strcmp(message->scan_file.path, "/sdcard/Download/"));
    assert(message->scan_file.path != transfer_pusher->push_target);
    scan_path = message->scan_file.path;
    ++scan_requests;
    sc_file_pusher_stop(transfer_pusher);
    return scan_accepted;
}

/** The real interruptor owns no socket in this controlled stopped worker. */
bool
net_interrupt(sc_socket socket) {
    (void) socket;
    assert(!"No socket is acquired by this lifetime test");
    return false;
}

/** The real interruptor owns no process in this controlled stopped worker. */
bool
sc_process_terminate(sc_pid pid) {
    (void) pid;
    assert(!"No child process is acquired by this lifetime test");
    return false;
}

/** An unused owner must not invent a lazy worker or an allocated queue. */
static void
test_unused_owner(void) {
    struct sc_file_pusher pusher;
    assert(sc_file_pusher_init(&pusher, NULL, "synthetic-test-only", NULL));
    sc_file_pusher_stop(&pusher);
    sc_file_pusher_join(&pusher);
    sc_file_pusher_destroy(&pusher);
    assert(!worker_starts);
    assert(!worker_joins);
    assert(!queue_releases);
}

/** Stop/join must settle the worker and release queue backing plus each item. */
static void
test_admitted_queue_release(void) {
    assert(sc_mutex_init(&worker_mutex));
    assert(sc_cond_init(&worker_condition));
    struct sc_file_pusher pusher;
    assert(sc_file_pusher_init(&pusher, NULL, "synthetic-test-only", NULL));

    for (unsigned index = 0; index < TEST_REQUEST_COUNT; ++index) {
        request_paths[index] = strdup("synthetic-file-not-opened");
        assert(request_paths[index]);
        assert(sc_file_pusher_request(&pusher, SC_FILE_PUSHER_ACTION_PUSH_FILE,
                                      request_paths[index]));
    }

    queue_storage = pusher.queue.data;
    assert(queue_storage);
    sc_file_pusher_stop(&pusher);
    sc_file_pusher_join(&pusher);
    sc_file_pusher_destroy(&pusher);
    assert(worker_starts == 1);
    assert(worker_joins == 1);
    assert(request_releases == TEST_REQUEST_COUNT);
    assert(queue_releases == 1);
    sc_cond_destroy(&worker_condition);
    sc_mutex_destroy(&worker_mutex);
}

static void
test_worker_media_scan(bool pushed, bool accepted) {
    struct sc_file_pusher pusher;
    struct sc_controller controller;
    assert(sc_file_pusher_init(&pusher, &controller, "synthetic-test-only", NULL));

    struct sc_file_pusher_request request = {
        .action = SC_FILE_PUSHER_ACTION_PUSH_FILE,
        .file = strdup("not-opened.png"),
    };
    assert(request.file);
    assert(sc_vecdeque_push(&pusher.queue, request));

    transfer_pusher = &pusher;
    transfer_succeeds = pushed;
    scan_accepted = accepted;
    scan_requests = 0;
    scan_path = NULL;
    scan_path_releases = 0;

    // The effect double stops this direct invocation of the actual worker body.
    pusher.initialized = true;
    int status = run_file_pusher(&pusher);
    assert(!status && pusher.stopped);
    assert(scan_requests == pushed);
    assert(scan_path_releases == (pushed && !accepted));
    if (pushed && accepted) {
        free(scan_path);
    }
    scan_path = NULL;
    transfer_pusher = NULL;
    sc_file_pusher_destroy(&pusher);
}

static void
test_media_scan_rejects_invalid_utf8(void) {
    struct sc_file_pusher pusher;
    struct sc_controller controller;
    const char invalid_path[] = "/sdcard/\xc3\x28/";
    assert(sc_file_pusher_init(&pusher, &controller, "synthetic-test-only",
                              invalid_path));

    unsigned previous_requests = scan_requests;
    request_media_scan(&pusher);
    assert(scan_requests == previous_requests);
    sc_file_pusher_stop(&pusher);
    sc_file_pusher_destroy(&pusher);
}

/** Check actual lazy-worker and queue release without file or ADB access. */
int
main(void) {
    assert(SDL_Init(0));
    test_unused_owner();
    test_admitted_queue_release();
    queue_storage = NULL;
    memset(request_paths, 0, sizeof(request_paths));
    test_worker_media_scan(true, true);
    test_worker_media_scan(true, false);
    test_worker_media_scan(false, false);
    test_media_scan_rejects_invalid_utf8();
    puts("file pusher lifetime: 6 production-path cases passed");
    SDL_Quit();
    return 0;
}
