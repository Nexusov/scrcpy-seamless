#ifndef SC_DECODER_H
#define SC_DECODER_H

#include "common.h"

#include <stdint.h>
#include <libavcodec/avcodec.h>

#include "coords.h"
#include "options.h"
#include "trait/frame_source.h"
#include "trait/packet_sink.h"

struct sc_decoder {
    struct sc_packet_sink packet_sink; // packet sink trait
    struct sc_frame_source frame_source; // frame source trait

    const char *name; // must be statically allocated (e.g. a string literal)

    AVCodecContext *ctx; // owned for video, borrowed for audio
    const AVCodecContext *video_params; // borrowed until sink close
    enum sc_hwdec_mode hwdec;
    bool frame_decoded; // this stream session only
    AVFrame *frame;
#ifdef HAVE_D3D11VA
    AVBufferRef *renderer_device; // borrowed from session through demux join
    AVBufferRef *surface_budget;
    AVBufferRef *display_pool;
    bool buffered;
    AVFrame *downloaded;
    AVFrame *planar;
#endif
    uint64_t frames_decoded; // enclosing demux worker only until join

    struct sc_stream_session session; // only initialized for video stream
    struct sc_size frame_size;
};

// The name must be statically allocated (e.g. a string literal)
void
sc_decoder_init(struct sc_decoder *decoder, const char *name);

#endif
