#ifndef SC_PACKET_MERGER_H
#define SC_PACKET_MERGER_H

#include "common.h"

#include <stdbool.h>
#include <stdint.h>
#include <libavcodec/packet.h>

/**
 * Config packets (containing the SPS/PPS) are sent in-band. A new config
 * packet is sent whenever a new encoding session is started (on start and on
 * device orientation change).
 *
 * Every time a config packet is received, it must be sent alone (for recorder
 * extradata), then concatenated to every key frame to allow seeking after a
 * configuration change.
 */

struct sc_packet_merger {
    uint8_t *config;
    size_t config_size;
};

void
sc_packet_merger_init(struct sc_packet_merger *merger);

void
sc_packet_merger_destroy(struct sc_packet_merger *merger);

/**
 * If the packet is a config packet, then keep its data for later.
 * If it is a key frame, prepend the most recent config packet in place.
 */
bool
sc_packet_merger_merge(struct sc_packet_merger *merger, AVPacket *packet);

#endif
