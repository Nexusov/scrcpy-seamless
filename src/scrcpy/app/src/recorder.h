#ifndef SC_RECORDER_H
#define SC_RECORDER_H

#include "common.h"

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <libavcodec/packet.h>
#include <libavformat/avformat.h>

#include "options.h"
#include "trait/packet_sink.h"
#include "util/thread.h"
#include "util/vecdeque.h"

#define SC_RECORDER_MAX_RETAINED_PACKETS 4096
#define SC_RECORDER_MAX_RETAINED_BYTES ((size_t) 64 * 1024 * 1024)

struct sc_recorder_queue SC_VECDEQUE(AVPacket *);

struct sc_recorder_stream {
    int index;
    int64_t last_pts;
};

enum sc_recorder_result {
    SC_RECORDER_RESULT_FAILED,
    SC_RECORDER_RESULT_CANCELLED_BEFORE_MEDIA,
    SC_RECORDER_RESULT_SUCCEEDED,
};

struct sc_recorder {
    struct sc_packet_sink video_packet_sink;
    struct sc_packet_sink audio_packet_sink;

    /* The audio flag is unprotected:
     *  - it is initialized from sc_recorder_init() from the main thread;
     *  - it may be reset once from the recorder thread if the audio is
     *    disabled dynamically.
     *
     * Therefore, once the recorder thread is started, only the recorder thread
     * may access it without data races.
     */
    bool audio;
    bool video;

    enum sc_orientation orientation;

    char *filename;
    enum sc_record_format format;
    AVFormatContext *ctx;
    FILE *exclusive_file;
    bool exclusive_output;
    bool output_ready;
    bool output_opened;
    enum sc_recorder_result result;

    sc_thread thread;
    sc_mutex mutex;
    sc_cond cond;
    // set on sc_recorder_stop(), packet_sink close or recording failure
    bool stopped;
    bool admission_failed;
    // Live panel captures can end long after a static screen's last packet.
    bool live;
    sc_tick live_started;
    sc_tick live_stopped;
    // Includes admission candidates, popped header packets and video lookahead.
    size_t retained_packets;
    size_t retained_bytes;
    struct sc_recorder_queue video_queue;
    struct sc_recorder_queue audio_queue;

    // wake up the recorder thread once the video or audio codec is known
    bool video_init;
    bool audio_init;

    bool video_expects_config_packet;
    bool audio_expects_config_packet;

    struct sc_recorder_stream video_stream;
    struct sc_recorder_stream audio_stream;

    const struct sc_recorder_callbacks *cbs;
    void *cbs_userdata;
};

struct sc_recorder_callbacks {
    /* Nonfailure includes cancellation; the joined result distinguishes it. */
    void (*on_ended)(struct sc_recorder *recorder, bool success,
                     void *userdata);
};

bool
sc_recorder_init(struct sc_recorder *recorder, const char *filename,
                 enum sc_record_format format, bool video, bool audio,
                 enum sc_orientation orientation,
                 const struct sc_recorder_callbacks *cbs, void *cbs_userdata);

bool
sc_recorder_start(struct sc_recorder *recorder);

/* Start with codec parameters (including headers) captured from live sources.
 * The caller submits the first keyframe; no configuration packets are queued. */
bool
sc_recorder_start_live(struct sc_recorder *recorder, const AVCodecParameters *video,
                       const AVCodecParameters *audio);

/* Configure before start. Ordinary CLI recording keeps its existing behavior. */
void
sc_recorder_set_exclusive_output(struct sc_recorder *recorder);

/* Read only after join: true means an actual output file was opened. */
bool
sc_recorder_output_opened(const struct sc_recorder *recorder);

/* Read after every publisher and the worker settle; Stop intent does not
 * overwrite this fact, including an admitted candidate's late failure. */
enum sc_recorder_result
sc_recorder_get_result(const struct sc_recorder *recorder);

void
sc_recorder_stop(struct sc_recorder *recorder);

void
sc_recorder_join(struct sc_recorder *recorder);

void
sc_recorder_destroy(struct sc_recorder *recorder);

#endif
