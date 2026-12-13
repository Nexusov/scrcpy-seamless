#include "demuxer.h"

#include <assert.h>
#include <inttypes.h>
#include <limits.h>
#include <string.h>
#include <libavcodec/avcodec.h>
#include <libavutil/channel_layout.h>

#include "hwdec.h"
#include "packet_merger.h"
#include "util/binary.h"
#include "util/log.h"

#define SC_PACKET_HEADER_SIZE 12
#define SC_DEMUXER_MAX_PACKET_BYTES (16 * 1024 * 1024)

#define SC_PACKET_FLAG_CONFIG    (UINT64_C(1) << 62)
#define SC_PACKET_FLAG_KEY_FRAME (UINT64_C(1) << 61)

#define SC_PACKET_PTS_MASK (SC_PACKET_FLAG_KEY_FRAME - 1)

enum sc_demuxer_packet_result {
    SC_DEMUXER_PACKET_OK,
    SC_DEMUXER_PACKET_EOS,
    SC_DEMUXER_PACKET_PROTOCOL_ERROR,
    SC_DEMUXER_PACKET_ERROR,
};

static enum AVCodecID
sc_demuxer_to_avcodec_id(uint32_t codec_id) {
#define SC_CODEC_ID_H264 UINT32_C(0x68323634) // "h264" in ASCII
#define SC_CODEC_ID_H265 UINT32_C(0x68323635) // "h265" in ASCII
#define SC_CODEC_ID_AV1 UINT32_C(0x00617631) // "av1" in ASCII
#define SC_CODEC_ID_VP8 UINT32_C(0x00767038) // "vp8" in ASCII
#define SC_CODEC_ID_VP9 UINT32_C(0x00767039) // "vp9" in ASCII
#define SC_CODEC_ID_OPUS UINT32_C(0x6f707573) // "opus" in ASCII
#define SC_CODEC_ID_AAC UINT32_C(0x00616163) // "aac" in ASCII
#define SC_CODEC_ID_FLAC UINT32_C(0x666c6163) // "flac" in ASCII
#define SC_CODEC_ID_RAW UINT32_C(0x00726177) // "raw" in ASCII
    switch (codec_id) {
        case SC_CODEC_ID_H264:
            return AV_CODEC_ID_H264;
        case SC_CODEC_ID_H265:
            return AV_CODEC_ID_HEVC;
        case SC_CODEC_ID_AV1:
#ifdef SCRCPY_LAVC_HAS_AV1
            return AV_CODEC_ID_AV1;
#else
            LOGE("AV1 not supported by this FFmpeg version");
            return AV_CODEC_ID_NONE;
#endif
        case SC_CODEC_ID_VP8:
            return AV_CODEC_ID_VP8;
        case SC_CODEC_ID_VP9:
            return AV_CODEC_ID_VP9;
        case SC_CODEC_ID_OPUS:
            return AV_CODEC_ID_OPUS;
        case SC_CODEC_ID_AAC:
            return AV_CODEC_ID_AAC;
        case SC_CODEC_ID_FLAC:
            return AV_CODEC_ID_FLAC;
        case SC_CODEC_ID_RAW:
            return AV_CODEC_ID_PCM_S16LE;
        default:
            LOGE("Unknown codec id 0x%08" PRIx32, codec_id);
            return AV_CODEC_ID_NONE;
    }
}

static bool
sc_demuxer_recv_codec_id(struct sc_demuxer *demuxer, uint32_t *codec_id) {
    uint8_t data[4];
    ssize_t r = net_recv_all(demuxer->socket, data, 4);
    if (r < 4) {
        return false;
    }

    *codec_id = sc_read32be(data);
    return true;
}

static inline bool
sc_demuxer_recv_header(struct sc_demuxer *demuxer,
                       uint8_t buf[static SC_PACKET_HEADER_SIZE]) {
    // The video and audio streams contain a sequence of raw packets (as
    // provided by MediaCodec), each prefixed with a "meta" header.
    //
    // The "meta" header length is 12 bytes.
    //
    //
    // If the MSB is 1, then it is a session packet (for a video stream only),
    // which only contains a 12-byte header:
    //
    //  byte 0   byte 1   byte 2   byte 3
    // 10000000 00000000 00000000 0000000.
    // ^<------------------------------->^
    // |               padding           |
    //  `- session packet flag            `- client resized flag
    //
    //  byte 4   byte 5   byte 6   byte 7   byte 8   byte 9   byte 10  byte 11
    // ........ ........ ........ ........ ........ ........ ........ ........
    // <---------------------------------> <--------------------------------->
    //             video width                         video height
    //
    //
    // If the MSB is 0, then it is a media packet, comprised of a 12-byte header
    // followed by <packet_size> bytes containing the packet/frame:
    //
    // [. . . . . . . .|. . . .]. . . . . . . . . . . . . . . ...
    //  <-------------> <-----> <-----------------------------...
    //        PTS        packet        raw packet
    //                    size
    //
    // The most significant bits of the PTS are used for packet flags:
    //
    //  byte 0   byte 1   byte 2   byte 3   byte 4   byte 5   byte 6   byte 7
    // 0CK..... ........ ........ ........ ........ ........ ........ ........
    // ^^^<------------------------------------------------------------------>
    // |||                                PTS
    // || `- key frame
    // | `-- config packet
    //  `--- media packet flag
    //
    //  byte 8   byte 9   byte 10  byte 11
    // ........ ........ ........ ........ ........ ........ . . .
    // <---------------------------------> <---------------- . . .
    //            packet size                       raw packet
    //
    ssize_t r = net_recv_all(demuxer->socket, buf, SC_PACKET_HEADER_SIZE);
    assert(r <= SC_PACKET_HEADER_SIZE);
    return r == SC_PACKET_HEADER_SIZE;
}

static bool
sc_demuxer_is_session(const uint8_t *header) {
    return header[0] & 0x80;
}

static void
sc_demuxer_parse_session(const uint8_t *header,
                         struct sc_stream_session *session) {
    assert(sc_demuxer_is_session(header));
    session->video.width = sc_read32be(&header[4]);
    session->video.height = sc_read32be(&header[8]);
    session->video.client_resized = header[3] & 1;
}

static enum sc_demuxer_packet_result
sc_demuxer_recv_packet(struct sc_demuxer *demuxer, const uint8_t *header,
                       AVPacket *packet) {
    assert(!sc_demuxer_is_session(header));
    uint64_t pts_flags = sc_read64be(header);
    uint32_t len = sc_read32be(&header[8]);
    if (!len || len > SC_DEMUXER_MAX_PACKET_BYTES) {
        LOGE("Invalid packet length: %" PRIu32, len);
        return SC_DEMUXER_PACKET_PROTOCOL_ERROR;
    }

    if (av_new_packet(packet, len)) {
        LOG_OOM();
        return SC_DEMUXER_PACKET_ERROR;
    }

    ssize_t r = net_recv_all(demuxer->socket, packet->data, len);
    if (r < 0 || ((uint32_t) r) < len) {
        av_packet_unref(packet);
        return SC_DEMUXER_PACKET_EOS;
    }

    if (pts_flags & SC_PACKET_FLAG_CONFIG) {
        packet->pts = AV_NOPTS_VALUE;
    } else {
        packet->pts = pts_flags & SC_PACKET_PTS_MASK;

#ifdef AV_CODEC_FLAG_COPY_OPAQUE
        if (demuxer->timestamp_packets) {
            sc_tick received = sc_tick_now();
            packet->opaque_ref = av_buffer_alloc(sizeof(received));
            if (!packet->opaque_ref) {
                LOG_OOM();
                av_packet_unref(packet);
                return SC_DEMUXER_PACKET_ERROR;
            }

            memcpy(packet->opaque_ref->data, &received, sizeof(received));
        }
#endif
    }

    if (pts_flags & SC_PACKET_FLAG_KEY_FRAME) {
        packet->flags |= AV_PKT_FLAG_KEY;
    }

    packet->dts = packet->pts;
    return SC_DEMUXER_PACKET_OK;
}

static bool
sc_demuxer_session_valid(const uint8_t *header,
                          const struct sc_stream_session *session) {
    return header[0] == 0x80 && !header[1] && !header[2] && !(header[3] & ~1)
        && session->video.width && session->video.width <= INT_MAX
        && session->video.height && session->video.height <= INT_MAX;
}

static int
run_demuxer(void *data) {
    struct sc_demuxer *demuxer = data;

    // Flag to report end-of-stream (i.e. device disconnected)
    enum sc_demuxer_status status = SC_DEMUXER_STATUS_ERROR;
    bool attempted_open = false;

    uint32_t raw_codec_id;
    bool ok = sc_demuxer_recv_codec_id(demuxer, &raw_codec_id);
    if (!ok) {
        LOGE("Demuxer '%s': stream disabled due to connection error",
             demuxer->name);
        status = SC_DEMUXER_STATUS_EOS;
        goto end;
    }

    if (raw_codec_id == 0) {
        LOGW("Demuxer '%s': stream explicitly disabled by the device",
             demuxer->name);
        status = SC_DEMUXER_STATUS_DISABLED;
        goto end;
    }

    if (raw_codec_id == 1) {
        LOGE("Demuxer '%s': stream configuration error on the device",
             demuxer->name);
        goto end;
    }

    enum AVCodecID codec_id = sc_demuxer_to_avcodec_id(raw_codec_id);
    if (codec_id == AV_CODEC_ID_NONE) {
        LOGE("Demuxer '%s': stream disabled due to unsupported codec",
             demuxer->name);
        status = SC_DEMUXER_STATUS_PROTOCOL_ERROR;
        goto end;
    }

    const AVCodec *codec = avcodec_find_decoder(codec_id);
    if (!codec) {
        LOGE("Demuxer '%s': stream disabled due to missing decoder",
             demuxer->name);
        goto end;
    }

    AVCodecContext *codec_ctx = avcodec_alloc_context3(codec);
    if (!codec_ctx) {
        LOG_OOM();
        goto end;
    }

    codec_ctx->flags |= AV_CODEC_FLAG_LOW_DELAY;

    uint8_t header[SC_PACKET_HEADER_SIZE];
    struct sc_stream_session session_data;

    struct sc_stream_session *session = NULL;
    if (codec->type == AVMEDIA_TYPE_VIDEO) {
        bool ok = sc_demuxer_recv_header(demuxer, header);
        if (!ok) {
            status = SC_DEMUXER_STATUS_EOS;
            goto finally_free_context;
        }

        if (!sc_demuxer_is_session(header)) {
            LOGE("Unexpected packet (not a session header)");
            status = SC_DEMUXER_STATUS_PROTOCOL_ERROR;
            goto finally_free_context;
        }

        session = &session_data;
        sc_demuxer_parse_session(header, session);

        // Reject invalid metadata before it reaches size-dependent rendering.
        if (!sc_demuxer_session_valid(header, &session_data)) {
            LOGE("Invalid session video size: %" PRIu32 "x%" PRIu32,
                 session_data.video.width, session_data.video.height);
            status = SC_DEMUXER_STATUS_PROTOCOL_ERROR;
            goto finally_free_context;
        }

        codec_ctx->width = session_data.video.width;
        codec_ctx->height = session_data.video.height;
        codec_ctx->pix_fmt = AV_PIX_FMT_YUV420P;

    } else {
        // Hardcoded audio properties
#ifdef SCRCPY_LAVU_HAS_CHLAYOUT
        codec_ctx->ch_layout = (AVChannelLayout) AV_CHANNEL_LAYOUT_STEREO;
#else
        codec_ctx->channel_layout = AV_CH_LAYOUT_STEREO;
        codec_ctx->channels = 2;
#endif
        codec_ctx->sample_rate = 48000;

        if (raw_codec_id == SC_CODEC_ID_FLAC) {
            // The sample_fmt is not set by the FLAC decoder
            codec_ctx->sample_fmt = AV_SAMPLE_FMT_S16;
        }
    }

#ifdef AV_CODEC_FLAG_COPY_OPAQUE
    if (demuxer->timestamp_packets) {
        codec_ctx->flags |= AV_CODEC_FLAG_COPY_OPAQUE;
    }
#endif

    int open_result = demuxer->hwdec != SC_HWDEC_DISABLED
                      && codec->type == AVMEDIA_TYPE_VIDEO
                    ? sc_hwdec_open_video(&codec_ctx, codec, demuxer->hwdec)
                    : avcodec_open2(codec_ctx, codec, NULL);

    if (open_result < 0) {
        LOGE("Demuxer '%s': could not open codec", demuxer->name);
        goto finally_free_context;
    }

    attempted_open = true;

    if (!sc_packet_source_sinks_open(&demuxer->packet_source, codec_ctx,
                                     session)) {
        status = SC_DEMUXER_STATUS_SINK_ERROR;
        goto finally_free_context;
    }

    // Config packets must be merged with the next non-config packet only for
    // H.26x
    bool must_merge_config_packet = raw_codec_id == SC_CODEC_ID_H264
                                 || raw_codec_id == SC_CODEC_ID_H265;

    struct sc_packet_merger merger;

    if (must_merge_config_packet) {
        sc_packet_merger_init(&merger);
    }

    AVPacket *packet = av_packet_alloc();
    if (!packet) {
        LOG_OOM();
        goto finally_close_sinks;
    }

    for (;;) {
        bool ok = sc_demuxer_recv_header(demuxer, header);
        if (!ok) {
            // end of stream
            status = SC_DEMUXER_STATUS_EOS;
            break;
        }

        if (sc_demuxer_is_session(header)) {
            sc_demuxer_parse_session(header, &session_data);

            if (codec->type != AVMEDIA_TYPE_VIDEO ||
                    !sc_demuxer_session_valid(header, &session_data)) {
                status = SC_DEMUXER_STATUS_PROTOCOL_ERROR;
                break;
            }

            ok = sc_packet_source_sinks_push_session(&demuxer->packet_source,
                                                     &session_data);
            if (!ok) {
                // The sink already logged its concrete error
                status = SC_DEMUXER_STATUS_SINK_ERROR;
                break;
            }
        } else {
            enum sc_demuxer_packet_result packet_status =
                sc_demuxer_recv_packet(demuxer, header, packet);

            if (packet_status != SC_DEMUXER_PACKET_OK) {
                status = packet_status == SC_DEMUXER_PACKET_EOS ? SC_DEMUXER_STATUS_EOS
                    : packet_status == SC_DEMUXER_PACKET_PROTOCOL_ERROR ? SC_DEMUXER_STATUS_PROTOCOL_ERROR
                    : SC_DEMUXER_STATUS_ERROR;
                break;
            }
            ++demuxer->packets_read;

            if (must_merge_config_packet) {
                // Prepend any config packet to the next media packet
                ok = sc_packet_merger_merge(&merger, packet);
                if (!ok) {
                    av_packet_unref(packet);
                    break;
                }
            }

            ok = sc_packet_source_sinks_push(&demuxer->packet_source, packet);
            av_packet_unref(packet);
            if (!ok) {
                // The sink already logged its concrete error
                status = SC_DEMUXER_STATUS_SINK_ERROR;
                break;
            }
        }
    }

    LOGD("Demuxer '%s': end of frames", demuxer->name);

    if (must_merge_config_packet) {
        sc_packet_merger_destroy(&merger);
    }

    av_packet_free(&packet);
finally_close_sinks:
    sc_packet_source_sinks_close(&demuxer->packet_source);
finally_free_context:
    avcodec_free_context(&codec_ctx);
end:
    if (!attempted_open) {
        sc_packet_source_sinks_disable(&demuxer->packet_source);
    }

    demuxer->cbs->on_ended(demuxer, status, demuxer->cbs_userdata);

    return 0;
}

void
sc_demuxer_init(struct sc_demuxer *demuxer, const char *name, sc_socket socket,
                const struct sc_demuxer_callbacks *cbs, void *cbs_userdata) {
    assert(socket != SC_SOCKET_NONE);

    demuxer->name = name; // statically allocated
    demuxer->socket = socket;
    demuxer->packets_read = 0;
    demuxer->hwdec = SC_HWDEC_DISABLED;
    demuxer->timestamp_packets = false;
    sc_packet_source_init(&demuxer->packet_source);

    assert(cbs && cbs->on_ended);

    demuxer->cbs = cbs;
    demuxer->cbs_userdata = cbs_userdata;
}

bool
sc_demuxer_start(struct sc_demuxer *demuxer) {
    LOGD("Demuxer '%s': starting thread", demuxer->name);

    bool ok = sc_thread_create(&demuxer->thread, run_demuxer, "scrcpy-demuxer",
                               demuxer);
    if (!ok) {
        LOGE("Demuxer '%s': could not start thread", demuxer->name);
        return false;
    }
    return true;
}

void
sc_demuxer_join(struct sc_demuxer *demuxer) {
    sc_thread_join(&demuxer->thread, NULL);
}
