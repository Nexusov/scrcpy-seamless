#include "quick_record.h"

#include <assert.h>
#include <stdlib.h>
#include <string.h>
#include <libavutil/mem.h>

#include "recorder.h"
#include "trait/packet_source.h"

struct sc_quick_stream {
    struct sc_packet_sink sink;
    struct sc_quick_record *capture;
    AVCodecParameters *params;
};

struct sc_quick_record {
    struct sc_quick_stream video;
    struct sc_quick_stream audio;
    // Serializes the two publishers and the panel. The writer never takes
    // this lock; it publishes completion after releasing all queued packets.
    sc_mutex mutex;
    char *requested_path;
    struct sc_recorder writer;
    atomic_bool finished;
    bool started;
    bool stopping;
    bool has_audio;
    int64_t first_pts;
    enum sc_quick_state outcome;
};

static bool
video_ready(const struct sc_quick_record *capture) {
    AVCodecParameters *params = capture->video.params;
    return params && params->codec_id != AV_CODEC_ID_VP8
        && (params->codec_id == AV_CODEC_ID_VP9 || params->extradata_size > 0);
}

static bool
audio_ready(const struct sc_quick_record *capture) {
    AVCodecParameters *params = capture->audio.params;
    return params && params->extradata_size > 0
        && (params->codec_id == AV_CODEC_ID_AAC || params->codec_id == AV_CODEC_ID_OPUS);
}

static void
ended(struct sc_recorder *recorder, bool success, void *userdata) {
    (void) recorder;
    (void) success;
    struct sc_quick_record *capture = userdata;
    atomic_store(&capture->finished, true);
}

static bool
start_writer(struct sc_quick_record *capture, int64_t pts) {
    static const struct sc_recorder_callbacks callbacks = {.on_ended = ended};
    struct sc_recorder *writer = &capture->writer;
    bool audio = audio_ready(capture);
    bool ok = sc_recorder_init(writer, capture->requested_path, SC_RECORD_FORMAT_MP4,
                               true, audio, SC_ORIENTATION_0, &callbacks, capture);
    free(capture->requested_path);
    capture->requested_path = NULL;
    if (!ok) {
        return false;
    }

    atomic_store(&capture->finished, false);
    sc_recorder_set_exclusive_output(writer);
    if (!sc_recorder_start_live(writer, capture->video.params,
                                audio ? capture->audio.params : NULL)) {
        sc_recorder_destroy(writer);
        return false;
    }

    capture->started = true;
    capture->has_audio = audio;
    capture->first_pts = pts;
    return true;
}

static void
stop_locked(struct sc_quick_record *capture) {
    if (capture->requested_path) {
        free(capture->requested_path);
        capture->requested_path = NULL;
        capture->outcome = SC_QUICK_CANCELLED;
    }
    if (capture->started && !capture->stopping) {
        capture->stopping = true;
        sc_recorder_stop(&capture->writer);
    }
}

static void
reap(struct sc_quick_record *capture) {
    struct sc_recorder *writer = &capture->writer;
    sc_recorder_join(writer);
    bool saved = sc_recorder_get_result(writer) == SC_RECORDER_RESULT_SUCCEEDED
              && sc_recorder_output_opened(writer);
    sc_recorder_destroy(writer);
    capture->started = false;
    capture->stopping = false;
    capture->outcome = saved ? SC_QUICK_SAVED : SC_QUICK_FAILED;
}

static bool
stream_open(struct sc_packet_sink *sink, AVCodecContext *ctx,
            const struct sc_stream_session *session) {
    (void) session;
    struct sc_quick_stream *stream = container_of(sink, struct sc_quick_stream, sink);
    AVCodecParameters *params = avcodec_parameters_alloc();
    if (params && avcodec_parameters_from_context(params, ctx) < 0) {
        avcodec_parameters_free(&params);
    }
    sc_mutex_lock(&stream->capture->mutex);
    stream->params = params;
    sc_mutex_unlock(&stream->capture->mutex);
    // Optional recording failures must never tear down mirroring.
    return true;
}

static void
stream_close(struct sc_packet_sink *sink) {
    struct sc_quick_stream *stream = container_of(sink, struct sc_quick_stream, sink);
    struct sc_quick_record *capture = stream->capture;
    sc_mutex_lock(&capture->mutex);
    if (stream == &capture->video || (capture->started && capture->has_audio)) {
        stop_locked(capture);
    }
    avcodec_parameters_free(&stream->params);
    sc_mutex_unlock(&capture->mutex);
}

static void
forget_config(AVCodecParameters *params) {
    av_freep(&params->extradata);
    params->extradata_size = 0;
}

static bool
resize_video(struct sc_packet_sink *sink, const struct sc_stream_session *session) {
    struct sc_quick_stream *stream = container_of(sink, struct sc_quick_stream, sink);
    struct sc_quick_record *capture = stream->capture;
    sc_mutex_lock(&capture->mutex);
    if (stream->params) {
        if (capture->started) {
            // Do not mix a different coded size into an existing MP4 track.
            stop_locked(capture);
        }
        stream->params->width = session->video.width;
        stream->params->height = session->video.height;
        forget_config(stream->params);
    }
    sc_mutex_unlock(&capture->mutex);
    return true;
}

static void
cache_config(AVCodecParameters *params, const AVPacket *packet) {
    // Keep only the most recent codec header, never its entire packet backing.
    enum { MAX_CONFIG = 1024 * 1024 };
    forget_config(params);
    if (packet->size <= 0 || packet->size > MAX_CONFIG) {
        return;
    }
    params->extradata = av_mallocz(packet->size + AV_INPUT_BUFFER_PADDING_SIZE);
    if (params->extradata) {
        memcpy(params->extradata, packet->data, packet->size);
        params->extradata_size = packet->size;
    }
}

static void
publish(struct sc_quick_record *capture, bool video, const AVPacket *packet) {
    if (capture->requested_path && video && (packet->flags & AV_PKT_FLAG_KEY)
            && video_ready(capture) && !start_writer(capture, packet->pts)) {
        capture->outcome = SC_QUICK_FAILED;
    }

    if (!capture->started || capture->stopping
            || (!video && (!capture->has_audio || packet->pts < capture->first_pts))) {
        return;
    }
    struct sc_packet_sink *out = video ? &capture->writer.video_packet_sink
                                       : &capture->writer.audio_packet_sink;
    if (!out->ops->push(out, packet)) {
        stop_locked(capture);
    }
}

static bool
stream_push(struct sc_packet_sink *sink, const AVPacket *packet) {
    struct sc_quick_stream *stream = container_of(sink, struct sc_quick_stream, sink);
    struct sc_quick_record *capture = stream->capture;
    sc_mutex_lock(&capture->mutex);
    if (stream->params) {
        if (packet->pts == AV_NOPTS_VALUE) {
            cache_config(stream->params, packet);
        } else {
            publish(capture, stream == &capture->video, packet);
        }
    }
    sc_mutex_unlock(&capture->mutex);
    return true;
}

struct sc_quick_record *
sc_quick_record_create(struct sc_packet_source *video, struct sc_packet_source *audio) {
    static const struct sc_packet_sink_ops ops = {
        .open = stream_open, .close = stream_close, .push = stream_push,
        .push_session = resize_video,
    };
    struct sc_quick_record *capture = calloc(1, sizeof(*capture));
    if (!capture || !sc_mutex_init(&capture->mutex)) {
        free(capture);
        return NULL;
    }
    atomic_init(&capture->finished, false);
    capture->video.capture = capture;
    capture->video.sink.ops = &ops;
    sc_packet_source_add_sink(video, &capture->video.sink);
    if (audio) {
        capture->audio.capture = capture;
        capture->audio.sink.ops = &ops;
        sc_packet_source_add_sink(audio, &capture->audio.sink);
    }
    return capture;
}

bool
sc_quick_record_start(struct sc_quick_record *capture, const char *path) {
    if (!capture) {
        return false;
    }
    sc_mutex_lock(&capture->mutex);
    bool ok = false;
    if (!capture->started && !capture->requested_path && video_ready(capture)) {
        capture->requested_path = strdup(path);
        ok = !!capture->requested_path;
    }
    sc_mutex_unlock(&capture->mutex);
    return ok;
}

bool
sc_quick_record_busy(struct sc_quick_record *capture) {
    if (!capture) {
        return false;
    }

    sc_mutex_lock(&capture->mutex);
    bool busy = capture->started || capture->requested_path;
    sc_mutex_unlock(&capture->mutex);
    return busy;
}

void
sc_quick_record_stop(struct sc_quick_record *capture) {
    if (capture) {
        sc_mutex_lock(&capture->mutex);
        stop_locked(capture);
        sc_mutex_unlock(&capture->mutex);
    }
}

enum sc_quick_state
sc_quick_record_poll(struct sc_quick_record *capture, bool *has_audio) {
    if (!capture) {
        return SC_QUICK_UNAVAILABLE;
    }
    sc_mutex_lock(&capture->mutex);
    if (capture->started && atomic_load(&capture->finished)) {
        reap(capture);
    }
    enum sc_quick_state state;
    if (capture->started) {
        state = capture->stopping ? SC_QUICK_SAVING : SC_QUICK_RECORDING;
        *has_audio = capture->has_audio;
    } else if (capture->requested_path) {
        state = SC_QUICK_WAITING;
    } else if (capture->outcome) {
        state = capture->outcome;
        capture->outcome = SC_QUICK_UNAVAILABLE;
    } else {
        state = video_ready(capture) ? SC_QUICK_READY : SC_QUICK_UNAVAILABLE;
    }
    sc_mutex_unlock(&capture->mutex);
    return state;
}

void
sc_quick_record_join(struct sc_quick_record *capture) {
    if (capture && capture->started) {
        assert(capture->stopping);
        reap(capture);
    }
}

void
sc_quick_record_destroy(struct sc_quick_record *capture) {
    if (capture) {
        assert(!capture->started && !capture->requested_path);
        avcodec_parameters_free(&capture->video.params);
        avcodec_parameters_free(&capture->audio.params);
        sc_mutex_destroy(&capture->mutex);
        free(capture);
    }
}
