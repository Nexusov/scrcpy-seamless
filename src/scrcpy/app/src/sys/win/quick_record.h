#ifndef SC_QUICK_RECORD_H
#define SC_QUICK_RECORD_H

#include <stdbool.h>

struct sc_packet_source;
struct sc_quick_record;

enum sc_quick_state {
    SC_QUICK_UNAVAILABLE,
    SC_QUICK_READY,
    SC_QUICK_WAITING,
    SC_QUICK_RECORDING,
    SC_QUICK_SAVING,
    SC_QUICK_SAVED,
    SC_QUICK_FAILED,
    SC_QUICK_CANCELLED,
};

// Attach before demuxer startup; destroy after both packet sources have joined.
struct sc_quick_record *
sc_quick_record_create(struct sc_packet_source *video, struct sc_packet_source *audio);

bool
sc_quick_record_start(struct sc_quick_record *capture, const char *path);

// Read without consuming the one-shot UI completion.
bool
sc_quick_record_busy(struct sc_quick_record *capture);

void
sc_quick_record_stop(struct sc_quick_record *capture);

// Main thread only. Completion results are returned once.
enum sc_quick_state
sc_quick_record_poll(struct sc_quick_record *capture, bool *has_audio);

void
sc_quick_record_join(struct sc_quick_record *capture);

void
sc_quick_record_destroy(struct sc_quick_record *capture);

#endif
