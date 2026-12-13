#include "hwdec.h"
#include "decoder.h"

#include <assert.h>
#include <errno.h>
#include <string.h>
#include <libavutil/hwcontext.h>
#include <libavutil/mem.h>

int
__wrap_av_hwdevice_ctx_create(AVBufferRef **device, enum AVHWDeviceType type,
                             const char *name, AVDictionary *options, int flags);
const AVCodecHWConfig *
__wrap_avcodec_get_hw_config(const AVCodec *codec, int index);
int
__wrap_avcodec_open2(AVCodecContext *current, const AVCodec *codec,
                     AVDictionary **options);
int
__wrap_avcodec_send_packet(AVCodecContext *ctx, const AVPacket *packet);
int
__wrap_avcodec_receive_frame(AVCodecContext *ctx, AVFrame *frame);
int
__wrap_av_hwframe_transfer_data(AVFrame *dst, const AVFrame *src, int flags);

static bool device_available;
static bool codec_supported;
static bool reject_hardware_open;
static unsigned device_calls;
static unsigned open_calls;
static unsigned released_devices;
static const AVPacket *pending_packet;
static bool reject_download;
static bool reject_hardware_packet;
static AVBufferRef *shared_pool;
static unsigned downloads;

static void
release_device(void *unused, uint8_t *data) {
    (void) unused;
    ++released_devices;
    av_free(data);
}

int
__wrap_av_hwdevice_ctx_create(AVBufferRef **device, enum AVHWDeviceType type,
                             const char *name, AVDictionary *options, int flags) {
    assert(type == AV_HWDEVICE_TYPE_D3D11VA && !name && !options && !flags);
    ++device_calls;

    if (!device_available) {
        return AVERROR(ENODEV);
    }

    uint8_t *marker = av_malloc(1);
    assert(marker);
    *device = av_buffer_create(marker, 1, release_device, NULL, 0);
    assert(*device);
    return 0;
}

const AVCodecHWConfig *
__wrap_avcodec_get_hw_config(const AVCodec *codec, int index) {
    assert(codec && index >= 0);
    static const AVCodecHWConfig config = {
        .pix_fmt = AV_PIX_FMT_D3D11,
        .methods = AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX,
        .device_type = AV_HWDEVICE_TYPE_D3D11VA,
    };
    return codec_supported && index == 0 ? &config : NULL;
}

int
__wrap_avcodec_open2(AVCodecContext *current, const AVCodec *codec,
                     AVDictionary **options) {
    assert(current->codec == codec && !options);
    assert((current->width == 320 && current->height == 240)
        || (current->width == 240 && current->height == 320));
    assert(current->pix_fmt == AV_PIX_FMT_YUV420P);
    assert(current->pkt_timebase.num == 1 && current->pkt_timebase.den == 1000000);
    assert(current->flags & AV_CODEC_FLAG_LOW_DELAY);
    ++open_calls;
    return current->hw_device_ctx && reject_hardware_open ? AVERROR(EIO) : 0;
}

int
__wrap_avcodec_send_packet(AVCodecContext *ctx, const AVPacket *packet) {
    assert(packet->opaque_ref && !pending_packet);
    if (reject_hardware_packet && ctx->hw_device_ctx) {
        return AVERROR(EIO);
    }

    pending_packet = packet;
    return 0;
}

int
__wrap_avcodec_receive_frame(AVCodecContext *ctx, AVFrame *frame) {
    if (!pending_packet) {
        return AVERROR(EAGAIN);
    }

    frame->width = ctx->width;
    frame->height = ctx->height;
    frame->format = ctx->hw_device_ctx ? AV_PIX_FMT_D3D11 : AV_PIX_FMT_YUV420P;
    if (!ctx->hw_device_ctx) {
        int result = av_frame_get_buffer(frame, 0);
        assert(!result);
    }
    if (shared_pool && ctx->hw_device_ctx) {
        frame->hw_frames_ctx = av_buffer_ref(shared_pool);
        frame->buf[0] = av_buffer_alloc(1);
        // The shipped decoder can return another reference after the slice.
        frame->buf[1] = av_buffer_alloc(1);
        assert(frame->hw_frames_ctx && frame->buf[0] && frame->buf[1]);
        frame->buf[1]->data[0] = 51;
        frame->data[0] = frame->buf[0]->data;
        frame->data[1] = (uint8_t *) (uintptr_t) 3;
    }
    frame->pts = pending_packet->pts;
    frame->color_range = AVCOL_RANGE_JPEG;
    frame->opaque_ref = av_buffer_ref(pending_packet->opaque_ref);
    assert(frame->opaque_ref);
    pending_packet = NULL;
    return 0;
}

int
__wrap_av_hwframe_transfer_data(AVFrame *dst, const AVFrame *src, int flags) {
    assert(src->format == AV_PIX_FMT_D3D11 && !flags);

    ++downloads;
    if (reject_download) {
        return AVERROR(EIO);
    }

    dst->width = src->width;
    dst->height = src->height;
    dst->format = AV_PIX_FMT_NV12;
    int result = av_frame_get_buffer(dst, 0);
    assert(result >= 0);
    memset(dst->data[0], 16, (size_t) dst->linesize[0] * dst->height);
    memset(dst->data[1], 128, (size_t) dst->linesize[1] * ((dst->height + 1) / 2));
    return result;
}

static AVCodecContext *
video_parameters(enum AVCodecID id) {
    const AVCodec *codec = avcodec_find_decoder(id);
    assert(codec);
    AVCodecContext *ctx = avcodec_alloc_context3(codec);
    assert(ctx);
    ctx->width = 320;
    ctx->height = 240;
    ctx->pix_fmt = AV_PIX_FMT_YUV420P;
    ctx->pkt_timebase = (AVRational) {1, 1000000};
    ctx->flags = AV_CODEC_FLAG_LOW_DELAY;
#ifdef AV_CODEC_FLAG_COPY_OPAQUE
    ctx->flags |= AV_CODEC_FLAG_COPY_OPAQUE;
#endif
    return ctx;
}

static AVCodecContext *
open_video(enum AVCodecID id, enum sc_hwdec_mode mode, bool expected_success) {
    AVCodecContext *ctx = video_parameters(id);
    int result = sc_hwdec_open_video(&ctx, ctx->codec, mode);
    assert((result >= 0) == expected_success);
    return ctx;
}

static void
test_decoder_selection(void) {
    AVCodecContext *ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_DISABLED, true);
    assert(!ctx->hw_device_ctx && !device_calls && open_calls == 1);
    avcodec_free_context(&ctx);

    codec_supported = true;
    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_AUTO, true);
    assert(!ctx->hw_device_ctx && device_calls == 1 && open_calls == 2);
    avcodec_free_context(&ctx);

    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_D3D11VA, false);
    assert(!ctx->hw_device_ctx && device_calls == 2 && open_calls == 2);
    avcodec_free_context(&ctx);

    device_available = true;
    reject_hardware_open = true;
    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_AUTO, true);
    assert(!ctx->hw_device_ctx && device_calls == 3 && open_calls == 4);
    assert(released_devices == 1);
    avcodec_free_context(&ctx);

    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_D3D11VA, false);
    assert(ctx->hw_device_ctx && device_calls == 4 && open_calls == 5);
    avcodec_free_context(&ctx);
    assert(released_devices == 2);

    reject_hardware_open = false;
    static const enum AVPixelFormat hardware_and_software[] = {
        AV_PIX_FMT_YUV420P, AV_PIX_FMT_D3D11, AV_PIX_FMT_NONE,
    };
    static const enum AVPixelFormat software_only[] = {
        AV_PIX_FMT_YUV420P, AV_PIX_FMT_NONE,
    };
    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_AUTO, true);
    ctx->sw_pix_fmt = AV_PIX_FMT_YUV420P;
    assert(ctx->hwaccel_flags & AV_HWACCEL_FLAG_ALLOW_PROFILE_MISMATCH);
    assert(ctx->get_format(ctx, hardware_and_software) == AV_PIX_FMT_D3D11);
    assert(ctx->get_format(ctx, software_only) == AV_PIX_FMT_YUV420P);
    avcodec_free_context(&ctx);

    ctx = open_video(AV_CODEC_ID_HEVC, SC_HWDEC_D3D11VA, true);
    ctx->sw_pix_fmt = AV_PIX_FMT_YUV420P;
    assert(!(ctx->hwaccel_flags & AV_HWACCEL_FLAG_ALLOW_PROFILE_MISMATCH));
    assert(ctx->get_format(ctx, hardware_and_software) == AV_PIX_FMT_D3D11);
    assert(ctx->get_format(ctx, software_only) == AV_PIX_FMT_NONE);
    ctx->sw_pix_fmt = AV_PIX_FMT_YUV420P10LE;
    assert(ctx->get_format(ctx, hardware_and_software) == AV_PIX_FMT_NONE);
    avcodec_free_context(&ctx);
    assert(released_devices == 4);

    codec_supported = false;
    ctx = open_video(AV_CODEC_ID_H264, SC_HWDEC_D3D11VA, false);
    assert(!ctx->hw_device_ctx && device_calls == 6 && open_calls == 7);
    avcodec_free_context(&ctx);

    codec_supported = true;
    ctx = open_video(AV_CODEC_ID_AV1, SC_HWDEC_AUTO, true);
    assert(!ctx->hw_device_ctx && device_calls == 6 && open_calls == 8);
    avcodec_free_context(&ctx);

    ctx = open_video(AV_CODEC_ID_AV1, SC_HWDEC_D3D11VA, false);
    assert(!ctx->hw_device_ctx && device_calls == 6 && open_calls == 8);
    avcodec_free_context(&ctx);
}

// Exercise short rows, full SSE2 groups and tails, including offset input
// planes and nonzero row padding. Check against NV12's byte layout directly.
static void
test_nv12_rows(int width, int height, int padding) {
    AVFrame *nv12 = av_frame_alloc();
    AVFrame *scratch = av_frame_alloc();
    assert(nv12 && scratch);
    nv12->format = AV_PIX_FMT_NV12;
    nv12->width = width;
    nv12->height = height;
    int cw = (width + 1) / 2;
    int ch = (height + 1) / 2;
    nv12->linesize[0] = width + padding;
    nv12->linesize[1] = 2 * cw + padding;
    int luma = height * nv12->linesize[0];
    int chroma = ch * nv12->linesize[1];
    nv12->buf[0] = av_buffer_alloc(luma + chroma + 2);
    assert(nv12->buf[0]);
    nv12->data[0] = nv12->buf[0]->data + 1;
    nv12->data[1] = nv12->data[0] + luma + 1;
    for (int i = 0; i < luma; ++i) {
        nv12->data[0][i] = (uint8_t) (i * 43);
    }
    for (int i = 0; i < chroma; ++i) {
        nv12->data[1][i] = (uint8_t) (255 - i * 19);
    }

    assert(sc_hwdec_to_planar(nv12, scratch) == scratch);
    assert(av_buffer_get_ref_count(nv12->buf[0]) == 1);
    for (int y = 0; y < height; ++y) {
        assert(!memcmp(scratch->data[0] + y * scratch->linesize[0],
                       nv12->data[0] + y * nv12->linesize[0], width));
    }
    for (int y = 0; y < ch; ++y) {
        const uint8_t *uv = nv12->data[1] + y * nv12->linesize[1];
        for (int x = 0; x < cw; ++x) {
            assert(scratch->data[1][y * scratch->linesize[1] + x] == uv[2 * x]);
            assert(scratch->data[2][y * scratch->linesize[2] + x] == uv[2 * x + 1]);
        }
    }
    av_frame_free(&nv12);
    av_frame_free(&scratch);
}

static void
test_conversion_owns_visible_frame_and_metadata(void) {
    AVFrame *nv12 = av_frame_alloc();
    AVFrame *scratch = av_frame_alloc();
    assert(nv12 && scratch);
    nv12->width = 3;
    nv12->height = 3;
    nv12->format = AV_PIX_FMT_NV12;
    nv12->pts = 456;
    nv12->colorspace = AVCOL_SPC_BT709;
    nv12->color_range = AVCOL_RANGE_JPEG;
    assert(av_frame_get_buffer(nv12, 0) == 0);
    nv12->opaque_ref = av_buffer_alloc(1);
    assert(nv12->opaque_ref);
    nv12->opaque_ref->data[0] = 42;

    for (int row = 0; row < 3; ++row) {
        for (int col = 0; col < 3; ++col) {
            nv12->data[0][row * nv12->linesize[0] + col] = row * 3 + col;
        }
    }

    for (int row = 0; row < 2; ++row) {
        uint8_t *uv = nv12->data[1] + row * nv12->linesize[1];
        uv[0] = 11 + row;
        uv[1] = 21 + row;
        uv[2] = 31 + row;
        uv[3] = 41 + row;
    }

    assert(sc_hwdec_to_planar(nv12, scratch) == scratch);
    assert(scratch->format == AV_PIX_FMT_YUV420P);
    assert(scratch->width == 3 && scratch->height == 3 && scratch->pts == 456);
    assert(scratch->colorspace == AVCOL_SPC_BT709 && scratch->color_range == AVCOL_RANGE_JPEG);
    assert(scratch->data[0][2 * scratch->linesize[0] + 2] == 8);
    assert(scratch->data[1][scratch->linesize[1] + 1] == 32);
    assert(scratch->data[2][scratch->linesize[2] + 1] == 42);
    assert(scratch->opaque_ref && scratch->opaque_ref->data[0] == 42);
    AVFrame *published = av_frame_clone(scratch);
    assert(published);
    av_frame_unref(scratch);
    nv12->linesize[1] = 3;
    assert(!sc_hwdec_to_planar(nv12, scratch));
    av_frame_free(&nv12);
    assert(published->data[0][2 * published->linesize[0] + 2] == 8);
    assert(published->opaque_ref->data[0] == 42);
    assert(sc_hwdec_to_planar(published, scratch) == published);
    av_frame_free(&published);
    av_frame_free(&scratch);
}

struct frame_observer {
    struct sc_frame_sink sink;
    AVFrame *current;
    unsigned closes;
};

static bool
open_observer(struct sc_frame_sink *sink, const AVCodecContext *ctx,
              const struct sc_stream_session *session) {
    (void) sink;
    assert(!ctx->hw_device_ctx && session->video.width == 320);
    return true;
}

static bool
push_observer(struct sc_frame_sink *sink, const AVFrame *frame) {
    struct frame_observer *observer = container_of(sink, struct frame_observer, sink);
    assert(!observer->current && frame->format == AV_PIX_FMT_YUV420P);
    observer->current = av_frame_clone(frame);
    return !!observer->current;
}

static void
close_observer(struct sc_frame_sink *sink) {
    struct frame_observer *observer = container_of(sink, struct frame_observer, sink);
    ++observer->closes;
}

static const struct sc_frame_sink_ops sink_ops = {
    .open = open_observer,
    .push = push_observer,
    .close = close_observer,
};

static void
test_fallback_per_video_session(void) {
    codec_supported = device_available = true;
    unsigned released_before = released_devices;
    AVCodecContext *ctx = video_parameters(AV_CODEC_ID_H264);
    struct sc_decoder decoder;
    sc_decoder_init(&decoder, "video");
    decoder.hwdec = SC_HWDEC_AUTO;
    struct frame_observer observer = {.sink = {.ops = &sink_ops}};
    sc_frame_source_add_sink(&decoder.frame_source, &observer.sink);
    struct sc_packet_sink *sink = &decoder.packet_sink;
    const struct sc_stream_session first = {.video = {.width = 320, .height = 240}};
    const struct sc_stream_session rotated = {.video = {.width = 240, .height = 320}};
    assert(sink->ops->open(sink, ctx, &first));
    assert(decoder.ctx->hw_device_ctx && decoder.ctx != ctx);
    AVPacket *packet = av_packet_alloc();
    assert(packet);
    packet->pts = 44;
    packet->opaque_ref = av_buffer_alloc(1);
    assert(packet->opaque_ref);
    assert(sink->ops->push(sink, packet));
    av_frame_free(&observer.current);

    reject_hardware_packet = true;
    assert(sink->ops->push_session(sink, &rotated));
    assert(decoder.ctx->hw_device_ctx);
    assert(sink->ops->push(sink, packet));
    assert(!decoder.ctx->hw_device_ctx);
#ifdef AV_CODEC_FLAG_COPY_OPAQUE
    assert(decoder.ctx->flags & AV_CODEC_FLAG_COPY_OPAQUE);
#endif
    assert(ctx->width == 320 && ctx->height == 240);
    assert(observer.current->width == 240 && observer.current->height == 320);
    assert(observer.current->opaque_ref->data == packet->opaque_ref->data);
    av_frame_free(&observer.current);

    reject_hardware_packet = false;
    assert(sink->ops->push_session(sink, &first));
    assert(decoder.ctx->hw_device_ctx);
    assert(sink->ops->push(sink, packet));
    assert(observer.current->width == 320 && observer.current->height == 240);
    assert(decoder.frames_decoded == 3);
    av_frame_free(&observer.current);
    reject_hardware_packet = true;
    assert(!sink->ops->push(sink, packet)); // no replay after decoding a frame
    reject_hardware_packet = false;
    av_packet_free(&packet);
    sink->ops->close(sink);
    avcodec_free_context(&ctx);
    assert(observer.closes == 1 && released_devices == released_before + 3);
}

static void
test_forced_video_failures(void) {
    codec_supported = device_available = true;
    unsigned released_before = released_devices;
    AVCodecContext *ctx = video_parameters(AV_CODEC_ID_H264);
    struct sc_decoder decoder;
    sc_decoder_init(&decoder, "video");
    decoder.hwdec = SC_HWDEC_D3D11VA;
    struct frame_observer observer = {.sink = {.ops = &sink_ops}};
    sc_frame_source_add_sink(&decoder.frame_source, &observer.sink);
    struct sc_packet_sink *sink = &decoder.packet_sink;
    const struct sc_stream_session first = {.video = {.width = 320, .height = 240}};
    const struct sc_stream_session rotated = {.video = {.width = 240, .height = 320}};
    reject_hardware_open = true;
    assert(!sink->ops->open(sink, ctx, &first));
    assert(!decoder.frame && !decoder.ctx && !observer.closes);

    reject_hardware_open = false;
    assert(sink->ops->open(sink, ctx, &first));
    reject_hardware_open = true;
    assert(!sink->ops->push_session(sink, &rotated));
    assert(decoder.session.video.width == 320);
    sink->ops->close(sink);
    assert(!decoder.ctx && !decoder.frame && observer.closes == 1);

    reject_hardware_open = false;
    assert(sink->ops->open(sink, ctx, &first));
    reject_hardware_packet = true;
    AVPacket *packet = av_packet_alloc();
    assert(packet);
    packet->pts = 123;
    packet->opaque_ref = av_buffer_alloc(1);
    assert(packet->opaque_ref);
    assert(!sink->ops->push(sink, packet));
    assert(!observer.current && decoder.ctx->hw_device_ctx);
    reject_hardware_packet = false;
    av_packet_free(&packet);
    sink->ops->close(sink);
    avcodec_free_context(&ctx);
    assert(observer.closes == 2 && released_devices == released_before + 4);
}

static void
test_decoder_publishes_only_owned_software_frames(void) {
    codec_supported = true;
    AVCodecContext *ctx = video_parameters(AV_CODEC_ID_H264);
    struct sc_decoder decoder;
    sc_decoder_init(&decoder, "video");
    decoder.hwdec = SC_HWDEC_AUTO;
    struct frame_observer observer = {.sink = {.ops = &sink_ops}};
    sc_frame_source_add_sink(&decoder.frame_source, &observer.sink);
    const struct sc_stream_session session = {.video = {.width = 320, .height = 240}};
    struct sc_packet_sink *sink = &decoder.packet_sink;
    assert(sink->ops->open(sink, ctx, &session));
    assert(decoder.ctx->hw_device_ctx);

    AVPacket *packet = av_packet_alloc();
    assert(packet);
    packet->pts = 1234;
    packet->opaque_ref = av_buffer_alloc(1);
    assert(packet->opaque_ref);
    packet->opaque_ref->data[0] = 73;
    assert(sink->ops->push(sink, packet));
    assert(!decoder.downloaded->buf[0] && !decoder.planar->buf[0]);

    unsigned opened_before_transfer_error = open_calls;
    reject_download = true;
    assert(!sink->ops->push(sink, packet));
    assert(!decoder.frame->opaque_ref && open_calls == opened_before_transfer_error);
    av_packet_free(&packet);
    sink->ops->close(sink);
    avcodec_free_context(&ctx);

    assert(observer.closes == 1 && observer.current->pts == 1234);
    assert(observer.current->color_range == AVCOL_RANGE_JPEG);
    assert(observer.current->opaque_ref->data[0] == 73);
    assert(!observer.current->hw_frames_ctx && observer.current->buf[0]);
    av_frame_free(&observer.current);
}

static bool
accept_surface(struct sc_frame_sink *sink, const AVFrame *frame) {
    struct frame_observer *observer = container_of(sink, struct frame_observer, sink);
    assert(!observer->current);
    observer->current = av_frame_clone(frame);
    return !!observer->current;
}

// Retain decoded references after publication, simulate delay pressure and
// change frame pools while the application's previous image is still visible.
static void
test_shared_decoder_surfaces(void) {
    static const struct sc_frame_sink_ops display = {
        .open = open_observer,
        .push = accept_surface,
        .close = close_observer,
    };
    codec_supported = true;
    device_available = false;
    reject_download = false;
    AVCodecContext *ctx = video_parameters(AV_CODEC_ID_H264);
    struct sc_decoder decoder;
    sc_decoder_init(&decoder, "video");
    decoder.hwdec = SC_HWDEC_AUTO;
    decoder.renderer_device = av_buffer_alloc(1);
    shared_pool = av_buffer_allocz(sizeof(AVHWFramesContext));
    assert(shared_pool && decoder.renderer_device);
    ((AVHWFramesContext *) shared_pool->data)->sw_format = AV_PIX_FMT_NV12;
    struct frame_observer observer = {.sink = {.ops = &display}};
    sc_frame_source_add_sink(&decoder.frame_source, &observer.sink);
    struct sc_packet_sink *sink = &decoder.packet_sink;
    const struct sc_stream_session first = {.video = {.width = 320, .height = 240}};
    assert(sink->ops->open(sink, ctx, &first));
    assert(decoder.ctx->hw_device_ctx->data == decoder.renderer_device->data);
    assert(decoder.ctx->extra_hw_frames > 0 && decoder.ctx->extra_hw_frames <= 32);
    AVPacket *packet = av_packet_alloc();
    assert(packet);
    packet->pts = 123;
    packet->opaque_ref = av_buffer_alloc(1);
    assert(packet->opaque_ref);
    unsigned before = downloads;
    AVFrame *retained[32];
    int count = decoder.ctx->extra_hw_frames;
    for (int i = 0; i < count; ++i) {
        assert(sink->ops->push(sink, packet));
        retained[i] = observer.current;
        observer.current = NULL;
        assert(retained[i]->format == AV_PIX_FMT_D3D11);
        assert(retained[i]->opaque_ref->data == packet->opaque_ref->data);
        assert((uintptr_t) retained[i]->data[1] == 3);
        assert(retained[i]->buf[1]->data[0] == 51);
    }
    assert(downloads == before);
    assert(sink->ops->push(sink, packet));
    assert(observer.current->format == AV_PIX_FMT_YUV420P);
    assert(downloads == before + 1);
    av_frame_free(&observer.current);
    for (int i = 1; i < count; ++i) {
        av_frame_free(&retained[i]);
    }

    av_buffer_unref(&shared_pool);
    shared_pool = av_buffer_allocz(sizeof(AVHWFramesContext));
    assert(shared_pool);
    ((AVHWFramesContext *) shared_pool->data)->sw_format = AV_PIX_FMT_NV12;
    assert(sink->ops->push_session(sink, &first));
    assert(sink->ops->push(sink, packet));
    assert(observer.current->format == AV_PIX_FMT_YUV420P);
    av_frame_free(&observer.current);
    av_frame_free(&retained[0]);
    assert(sink->ops->push(sink, packet));
    assert(observer.current->format == AV_PIX_FMT_D3D11);
    assert(downloads == before + 2);
    av_packet_free(&packet);
    sink->ops->close(sink);
    avcodec_free_context(&ctx);
    av_buffer_unref(&decoder.renderer_device);
    assert(observer.closes == 1 && av_buffer_get_ref_count(shared_pool) == 2);
    assert(observer.current->pts == 123 && observer.current->buf[0]);
    av_frame_free(&observer.current);
    assert(av_buffer_get_ref_count(shared_pool) == 1);
    av_buffer_unref(&shared_pool);
}

int
main(void) {
    test_decoder_selection();
    test_conversion_owns_visible_frame_and_metadata();
    test_nv12_rows(1, 1, 0);
    test_nv12_rows(30, 5, 5);   // 15 UV pairs
    test_nv12_rows(31, 7, 0);   // 16 UV pairs
    test_nv12_rows(33, 3, 5);   // 16 + 1
    test_nv12_rows(93, 13, 3);  // 32 + 15
    test_nv12_rows(1920, 8, 0);
    test_nv12_rows(1919, 9, 7);
    test_fallback_per_video_session();
    test_forced_video_failures();
    test_decoder_publishes_only_owned_software_frames();
    test_shared_decoder_surfaces();
    return 0;
}
