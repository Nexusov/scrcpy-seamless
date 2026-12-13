#include "common.h"

#include <assert.h>
#include <stdio.h>
#include <string.h>
#include <libavutil/intreadwrite.h>
#include <libavcodec/avcodec.h>
#include <SDL3/SDL.h>

#include "sys/win/quick_record.h"
#include "trait/packet_source.h"
#include "util/tick.h"

static sc_tick now;
sc_tick __wrap_sc_tick_now(void);

sc_tick
__wrap_sc_tick_now(void) {
    return now;
}

static const uint8_t h264_config[] = {
    0, 0, 0, 1, 0x67, 0x42, 0xc0, 0x0a, 0xda, 0x79,
    0, 0, 0, 1, 0x68, 0xce, 0x3c, 0x80,
};
// A baseline H.264 IDR containing one 16x16 I_PCM macroblock.
static uint8_t idr[9 + 384 + 1] = {0, 0, 0, 1, 0x65, 0xb8, 0x4a, 0x0d, 0};
static const uint8_t opus_config[] = {
    'O', 'p', 'u', 's', 'H', 'e', 'a', 'd', 1, 2, 0, 0, 0x80, 0xbb, 0, 0, 0, 0, 0,
};
static const uint8_t silence[] = {0xf8, 0xff, 0xfe};

static void
push_packet(struct sc_packet_source *source, const uint8_t *data,
            int size, int64_t pts, bool key) {
    AVPacket *packet = av_packet_alloc();
    assert(packet && av_new_packet(packet, size) == 0);
    memcpy(packet->data, data, size);
    packet->pts = packet->dts = pts;
    packet->flags = key ? AV_PKT_FLAG_KEY : 0;
    assert(sc_packet_source_sinks_push(source, packet));
    av_packet_free(&packet);
}

static bool
contains(const uint8_t *buffer, size_t size, const char *tag) {
    for (size_t i = 0; i + 4 <= size; ++i) {
        if (!memcmp(buffer + i, tag, 4)) {
            return true;
        }
    }
    return false;
}

static void
check_file(const char *file, bool audio) {
    // The pinned runtime includes the MP4 muxer but no MOV/MP4 demuxer.
    // Check the finalized boxes and the exact samples written to mdat.
    size_t size;
    uint8_t *bytes = SDL_LoadFile(file, &size);
    assert(bytes && size >= 8 && !memcmp(bytes + 4, "ftyp", 4));
    bool media = false, trailer = false;
    size_t pos = 0;
    while (pos < size) {
        assert(size - pos >= 8);
        const uint8_t *box = bytes + pos;
        size_t len = AV_RB32(box);
        assert(len >= 8 && len <= size - pos);
        if (!memcmp(box + 4, "mdat", 4)) {
            assert(!media && len == 8 + sizeof(idr) + (audio ? sizeof(silence) : 0));
            assert(AV_RB32(box + 8) == sizeof(idr) - 4);
            assert(!memcmp(box + 12, idr + 4, sizeof(idr) - 4));
            if (audio) {
                assert(!memcmp(box + 8 + sizeof(idr), silence, sizeof(silence)));
            }
            media = true;
        } else if (!memcmp(box + 4, "moov", 4)) {
            assert(!trailer && contains(box, len, "avcC"));
            if (!audio) {
                // A static screen kept its last frame for 30 seconds before EOS.
                bool checked = false;
                for (size_t i = 8; i + 24 <= len; ++i) {
                    if (!memcmp(box + i, "mdhd", 4)) {
                        assert(box[i + 4] == 0);
                        uint32_t scale = AV_RB32(box + i + 16);
                        uint32_t duration = AV_RB32(box + i + 20);
                        assert(scale && duration == scale * 30);
                        checked = true;
                        break;
                    }
                }
                assert(checked);
            }
            assert(contains(box, len, "Opus") == audio);
            assert(contains(box, len, "dOps") == audio);
            trailer = true;
        }
        pos += len;
    }
    assert(media && trailer);
    SDL_free(bytes);
    assert(!remove(file));
}

int
main(void) {
    memset(idr + 9, 0x80, sizeof(idr) - 9);
    char path[80];
    snprintf(path, sizeof(path), "quick-%llu.mp4",
             (unsigned long long) SDL_GetPerformanceCounter());
    struct sc_packet_source video, audio;
    sc_packet_source_init(&video);
    sc_packet_source_init(&audio);
    struct sc_quick_record *capture = sc_quick_record_create(&video, &audio);
    assert(capture && !sc_quick_record_busy(capture));
    AVCodecContext *ctx = avcodec_alloc_context3(NULL);
    assert(ctx);
    ctx->codec_type = AVMEDIA_TYPE_VIDEO;
    ctx->codec_id = AV_CODEC_ID_H264;
    ctx->width = ctx->height = 16;
    ctx->pix_fmt = AV_PIX_FMT_YUV420P;
    assert(sc_packet_source_sinks_open(&video, ctx, NULL));
    avcodec_free_context(&ctx);
    assert(!sc_quick_record_start(capture, path));
    push_packet(&video, h264_config, sizeof(h264_config), AV_NOPTS_VALUE, false);

    bool has_audio;
    assert(sc_quick_record_start(capture, path));
    assert(!sc_quick_record_start(capture, path));
    assert(sc_quick_record_busy(capture));
    push_packet(&video, idr, sizeof(idr), 1000, false);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_WAITING);
    sc_quick_record_stop(capture);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_CANCELLED);
    assert(!fopen(path, "rb"));

    ctx = avcodec_alloc_context3(NULL);
    assert(ctx);
    ctx->codec_type = AVMEDIA_TYPE_AUDIO;
    ctx->codec_id = AV_CODEC_ID_OPUS;
    ctx->sample_rate = 48000;
    ctx->frame_size = 960;
    ctx->ch_layout = (AVChannelLayout) AV_CHANNEL_LAYOUT_STEREO;
    assert(sc_packet_source_sinks_open(&audio, ctx, NULL));
    avcodec_free_context(&ctx);
    push_packet(&audio, opus_config, sizeof(opus_config), AV_NOPTS_VALUE, false);
    assert(sc_quick_record_start(capture, path));
    push_packet(&audio, silence, sizeof(silence), 500, true);
    push_packet(&video, idr, sizeof(idr), 1000, false);
    push_packet(&video, idr, sizeof(idr), 2000, true);
    push_packet(&audio, silence, sizeof(silence), 1500, true);
    push_packet(&audio, silence, sizeof(silence), 2000, true);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_RECORDING);
    assert(has_audio && sc_quick_record_busy(capture));
    sc_quick_record_stop(capture);
    sc_quick_record_join(capture);
    assert(!sc_quick_record_busy(capture));
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_SAVED);
    // A conflicting path must not truncate the existing file or reject any
    // packets from the source, even if the worker has already failed.
    assert(sc_quick_record_start(capture, path));
    push_packet(&video, idr, sizeof(idr), 2500, true);
    push_packet(&audio, silence, sizeof(silence), 2500, true);
    sc_quick_record_stop(capture);
    sc_quick_record_join(capture);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_FAILED);
    check_file(path, true);

    sc_packet_source_sinks_close(&audio);
    assert(sc_quick_record_start(capture, path));
    // A new stream session invalidates the previous codec header. An armed
    // request must wait for the new configuration and another keyframe.
    const struct sc_stream_session session = {.video = {.width = 16, .height = 16}};
    assert(sc_packet_source_sinks_push_session(&video, &session));
    push_packet(&video, idr, sizeof(idr), 2900, true);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_WAITING);
    push_packet(&video, h264_config, sizeof(h264_config), AV_NOPTS_VALUE, false);
    push_packet(&video, idr, sizeof(idr), 3000, true);
    assert(sc_quick_record_poll(capture, &has_audio) == SC_QUICK_RECORDING);
    assert(!has_audio);
    now += SC_TICK_FROM_SEC(30);
    sc_packet_source_sinks_close(&video);
    sc_quick_record_join(capture);
    sc_quick_record_destroy(capture);
    check_file(path, false);
    return 0;
}
