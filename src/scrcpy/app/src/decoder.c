#include "decoder.h"

#include <errno.h>
#include <libavcodec/packet.h>
#include <libavutil/avutil.h>

#ifdef HAVE_D3D11VA
#include <libavutil/hwcontext.h>
#endif

#include "hwdec.h"
#include "util/log.h"

/** Downcast packet_sink to decoder */
#define DOWNCAST(SINK) container_of(SINK, struct sc_decoder, packet_sink)

static bool
sc_decoder_open_video(struct sc_decoder *decoder,
                      const struct sc_stream_session *session,
                      enum sc_hwdec_mode mode) {
    AVCodecContext *next = sc_hwdec_clone_unopened_video(decoder->video_params);
    if (!next) {
        LOG_OOM();
        return false;
    }

    next->width = session->video.width;
    next->height = session->video.height;
#ifdef HAVE_D3D11VA
    if (mode != SC_HWDEC_DISABLED && decoder->renderer_device) {
        next->hw_device_ctx = av_buffer_ref(decoder->renderer_device);
        if (next->hw_device_ctx) {
            // Reserve enough slices for the mailbox, current frame and pause.
            // Longer delays spill to the existing CPU path before starving DXVA.
            next->extra_hw_frames = decoder->buffered ? 20 : 4;
        }
    }
#endif
    int result = sc_hwdec_open_video(&next, next->codec, mode);
    if (result < 0) {
        LOGE("Decoder '%s': could not open codec: %d", decoder->name, result);
        avcodec_free_context(&next);
        return false;
    }

    avcodec_free_context(&decoder->ctx);
    decoder->ctx = next;
    decoder->frame_decoded = false;
    return true;
}

static bool
sc_decoder_open(struct sc_decoder *decoder, AVCodecContext *ctx,
                const struct sc_stream_session *session) {
    decoder->frame = av_frame_alloc();
    if (!decoder->frame) {
        LOG_OOM();
        return false;
    }

    assert(session || ctx->codec_type != AVMEDIA_TYPE_VIDEO);
    decoder->video_params = session ? ctx : NULL;
    decoder->ctx = session ? NULL : ctx;
    if (session && !sc_decoder_open_video(decoder, session, decoder->hwdec)) {
        av_frame_free(&decoder->frame);
        return false;
    }

    if (!sc_frame_source_sinks_open(&decoder->frame_source, ctx, session)) {
        if (session) {
            avcodec_free_context(&decoder->ctx);
        }
        av_frame_free(&decoder->frame);
        return false;
    }
#ifdef HAVE_D3D11VA
    decoder->downloaded = NULL;
    decoder->planar = NULL;
#endif

    if (session) {
        decoder->session = *session;
    }

    memset(&decoder->frame_size, 0, sizeof(decoder->frame_size));

    return true;
}

static void
sc_decoder_close(struct sc_decoder *decoder) {
    sc_frame_source_sinks_close(&decoder->frame_source);
    av_frame_free(&decoder->frame);
    if (decoder->video_params) {
        avcodec_free_context(&decoder->ctx);
    }
#ifdef HAVE_D3D11VA
    av_frame_free(&decoder->downloaded);
    av_frame_free(&decoder->planar);
    av_buffer_unref(&decoder->surface_budget);
    av_buffer_unref(&decoder->display_pool);
#endif
}

#ifdef HAVE_D3D11VA
static const AVFrame *
sc_decoder_download_frame(struct sc_decoder *decoder) {
    if (!decoder->downloaded) {
        decoder->downloaded = av_frame_alloc();
        decoder->planar = av_frame_alloc();

        if (!decoder->downloaded || !decoder->planar) {
            av_frame_free(&decoder->downloaded);
            av_frame_free(&decoder->planar);
            LOG_OOM();
            return NULL;
        }
    }

    const AVFrame *planar = sc_hwdec_download(decoder->frame, decoder->downloaded,
                                               decoder->planar);
    if (decoder->frames_decoded == 1) {
        LOGI("Video decoding: D3D11VA with CPU frame transfer");
    }

    return planar;
}

// D3D11 frames carry their array slice in data[1] and own it via buf[0].
// An extra buffer reference follows every clone, leaving opaque_ref for PTS.
// No callback closes over the decoder, which may retire before the last image.
static bool
sc_decoder_retain_surface(struct sc_decoder *decoder) {
    AVFrame *frame = decoder->frame;
    AVCodecContext *ctx = decoder->ctx;
    if (!decoder->renderer_device || !ctx->hw_device_ctx ||
            ctx->hw_device_ctx->data != decoder->renderer_device->data ||
            !frame->hw_frames_ctx || !frame->data[0] || !frame->buf[0]) {
        return false;
    }

    const AVHWFramesContext *pool = (void *) frame->hw_frames_ctx->data;
    if (pool->sw_format != AV_PIX_FMT_NV12) {
        return false;
    }

    if (!decoder->surface_budget) {
        decoder->surface_budget = av_buffer_alloc(1);
        if (!decoder->surface_budget) {
            return false;
        }
    }
    int outstanding = av_buffer_get_ref_count(decoder->surface_budget) - 1;
    if (outstanding >= ctx->extra_hw_frames) {
        return false;
    }

    // A queued frame can pin the entire decoder array. Avoid retaining many
    // old arrays across resolution changes in a long playback buffer.
    if (decoder->display_pool && decoder->display_pool->data != (void *) pool) {
        if (outstanding) {
            return false;
        }
        av_buffer_unref(&decoder->display_pool);
    }
    if (!decoder->display_pool) {
        decoder->display_pool = av_buffer_ref(frame->hw_frames_ctx);
        if (!decoder->display_pool) {
            return false;
        }
    }
    for (unsigned i = 1; i < AV_NUM_DATA_POINTERS; ++i) {
        if (!frame->buf[i]) {
            frame->buf[i] = av_buffer_ref(decoder->surface_budget);
            return !!frame->buf[i];
        }
    }
    return false;
}
#endif

static bool
sc_decoder_push(struct sc_decoder *decoder, const AVPacket *packet) {
    bool is_config = packet->pts == AV_NOPTS_VALUE;
    if (is_config) {
        // nothing to do
        return true;
    }

    int ret = avcodec_send_packet(decoder->ctx, packet);
#ifdef HAVE_D3D11VA
    if (ret < 0 && ret != AVERROR(EAGAIN) && decoder->hwdec == SC_HWDEC_AUTO
            && decoder->ctx->hw_device_ctx && !decoder->frame_decoded) {
        LOGW("Decoder '%s': hardware decode failed (%s), trying software",
             decoder->name, av_err2str(ret));
        if (!sc_decoder_open_video(decoder, &decoder->session, SC_HWDEC_DISABLED)) {
            return false;
        }

        ret = avcodec_send_packet(decoder->ctx, packet);
    }
#endif
    if (ret < 0 && ret != AVERROR(EAGAIN)) {
        LOGE("Decoder '%s': could not send video packet: %d",
             decoder->name, ret);
        return false;
    }

    for (;;) {
        ret = avcodec_receive_frame(decoder->ctx, decoder->frame);
        if (ret == AVERROR(EAGAIN) || ret == AVERROR_EOF) {
            break;
        }

        if (ret) {
            LOGE("Decoder '%s', could not receive video frame: %d",
                 decoder->name, ret);
            return false;
        }

        decoder->frame_decoded = true;
        ++decoder->frames_decoded;

        if (decoder->ctx->codec_type == AVMEDIA_TYPE_VIDEO) {
            assert(decoder->frame->width >= 0);
            assert(decoder->frame->height >= 0);
            struct sc_size frame_size = {
                .width = decoder->frame->width,
                .height = decoder->frame->height,
            };
            if (decoder->frame_size.width != frame_size.width
                    || decoder->frame_size.height != frame_size.height) {
                // The frame size has changed, check if it matches the session
                uint32_t sw = decoder->session.video.width;
                uint32_t sh = decoder->session.video.height;
                if (frame_size.width != sw || frame_size.height != sh) {
                    LOGW("Unexpected video size: %" PRIu32 "x%" PRIu32
                         " (expected %" PRIu32 "x%" PRIu32 ")",
                         frame_size.width, frame_size.height, sw, sh);

                    LOGW("The encoder did not respect the requested size, "
                         "please retry with a lower resolution (-m/--max-size)");
                }
            }

            decoder->frame_size = frame_size;
        }

        const AVFrame *publishable = decoder->frame;
#ifdef HAVE_D3D11VA
        if (decoder->ctx->codec_type == AVMEDIA_TYPE_VIDEO
                && decoder->frame->format == AV_PIX_FMT_D3D11
                && !sc_decoder_retain_surface(decoder)) {
            publishable = sc_decoder_download_frame(decoder);
        }
#endif
        bool ok = publishable && sc_frame_source_sinks_push(&decoder->frame_source,
                                                            publishable);
#ifdef HAVE_D3D11VA
        if (decoder->downloaded) {
            av_frame_unref(decoder->planar);
            av_frame_unref(decoder->downloaded);
        }
#endif
        av_frame_unref(decoder->frame);
        if (!ok) {
            // Error already logged
            return false;
        }
    }

    return true;
}

static bool
sc_decoder_push_session(struct sc_decoder *decoder,
                        const struct sc_stream_session *session) {
    if (!sc_decoder_open_video(decoder, session, decoder->hwdec)) {
        return false;
    }

    decoder->session = *session;
    return sc_frame_source_sinks_push_session(&decoder->frame_source, session);
}

static bool
sc_decoder_packet_sink_open(struct sc_packet_sink *sink, AVCodecContext *ctx,
                            const struct sc_stream_session *session) {
    struct sc_decoder *decoder = DOWNCAST(sink);
    return sc_decoder_open(decoder, ctx, session);
}

static void
sc_decoder_packet_sink_close(struct sc_packet_sink *sink) {
    struct sc_decoder *decoder = DOWNCAST(sink);
    sc_decoder_close(decoder);
}

static bool
sc_decoder_packet_sink_push(struct sc_packet_sink *sink,
                            const AVPacket *packet) {
    struct sc_decoder *decoder = DOWNCAST(sink);
    return sc_decoder_push(decoder, packet);
}

static bool
sc_decoder_packet_sink_push_session(struct sc_packet_sink *sink,
                                    const struct sc_stream_session *session) {

    struct sc_decoder *decoder = DOWNCAST(sink);
    return sc_decoder_push_session(decoder, session);
}

void
sc_decoder_init(struct sc_decoder *decoder, const char *name) {
    decoder->name = name; // statically allocated
    decoder->hwdec = SC_HWDEC_DISABLED;
#ifdef HAVE_D3D11VA
    decoder->renderer_device = NULL;
    decoder->surface_budget = NULL;
    decoder->display_pool = NULL;
    decoder->buffered = false;
#endif
    decoder->frames_decoded = 0;
    sc_frame_source_init(&decoder->frame_source);

    static const struct sc_packet_sink_ops ops = {
        .open = sc_decoder_packet_sink_open,
        .close = sc_decoder_packet_sink_close,
        .push = sc_decoder_packet_sink_push,
        .push_session = sc_decoder_packet_sink_push_session,
    };

    decoder->packet_sink.ops = &ops;
}
