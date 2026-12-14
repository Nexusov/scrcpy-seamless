#include "common.h"
#ifdef HAVE_D3D11VA
# define INITGUID
# define COBJMACROS
# include <d3d11.h>
# include <libavutil/hwcontext_d3d11va.h>
# include <SDL3/SDL.h>
#endif

#include "hwdec.h"

#include <errno.h>
#include <libavutil/error.h>

#include "util/log.h"

#ifdef HAVE_D3D11VA
#include <string.h>
#include <libavutil/hwcontext.h>
#include <libavutil/pixfmt.h>

#if defined(__SSE2__) || (defined(_MSC_VER) && defined(_M_X64))
# include <emmintrin.h>
# define SC_HWDEC_SSE2
#endif

// Shared-device interop follows scrcpy 5.1 (Apache-2.0). Never hand a
// single-threaded SDL device to FFmpeg, even if a driver ignores our hint.
AVBufferRef *
sc_hwdec_renderer_device(SDL_Renderer *renderer) {
    SDL_PropertiesID props = SDL_GetRendererProperties(renderer);
    ID3D11Device *device = SDL_GetPointerProperty(
        props, SDL_PROP_RENDERER_D3D11_DEVICE_POINTER, NULL);
    if (!device || (ID3D11Device_GetCreationFlags(device)
                       & D3D11_CREATE_DEVICE_SINGLETHREADED)) {
        return NULL;
    }

    ID3D10Multithread *guard;
    if (FAILED(ID3D11Device_QueryInterface(device, &IID_ID3D10Multithread,
                                          (void **) &guard))) {
        return NULL;
    }
    ID3D10Multithread_SetMultithreadProtected(guard, TRUE);
    bool protected = ID3D10Multithread_GetMultithreadProtected(guard);
    ID3D10Multithread_Release(guard);
    if (!protected) {
        return NULL;
    }

    AVBufferRef *ref = av_hwdevice_ctx_alloc(AV_HWDEVICE_TYPE_D3D11VA);
    if (ref) {
        AVHWDeviceContext *ctx = (AVHWDeviceContext *) ref->data;
        AVD3D11VADeviceContext *d3d = ctx->hwctx;
        ID3D11Device_AddRef(device);
        d3d->device = device;
        if (av_hwdevice_ctx_init(ref) < 0) {
            av_buffer_unref(&ref);
        }
    }
    return ref;
}

static bool
sc_hwdec_is_planar(enum AVPixelFormat format) {
    return format == AV_PIX_FMT_YUV420P || format == AV_PIX_FMT_YUVJ420P;
}

static bool
sc_hwdec_has_d3d11va(const AVCodec *codec) {
    const AVCodecHWConfig *config;
    for (int index = 0; (config = avcodec_get_hw_config(codec, index)); ++index) {
        if (config->device_type == AV_HWDEVICE_TYPE_D3D11VA
                && config->pix_fmt == AV_PIX_FMT_D3D11
                && (config->methods & AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX)) {
            return true;
        }
    }

    return false;
}

static enum AVPixelFormat
sc_hwdec_select_format(AVCodecContext *ctx, const enum AVPixelFormat *formats,
                       bool forced) {
    bool can_publish = sc_hwdec_is_planar(ctx->sw_pix_fmt)
                    || ctx->sw_pix_fmt == AV_PIX_FMT_NV12
                    || ctx->sw_pix_fmt == AV_PIX_FMT_NONE;
    enum AVPixelFormat software = AV_PIX_FMT_NONE;

    for (const enum AVPixelFormat *format = formats; *format != AV_PIX_FMT_NONE;
         ++format) {
        if (can_publish && *format == AV_PIX_FMT_D3D11) {
            return *format;
        }

        if (!forced && software == AV_PIX_FMT_NONE && sc_hwdec_is_planar(*format)) {
            software = *format;
        }
    }

    if (software == AV_PIX_FMT_NONE) {
        LOGE("No compatible video format for D3D11VA presentation");
    } else {
        LOGI("Video decoding: software fallback");
    }

    return software;
}

static enum AVPixelFormat
sc_hwdec_get_format_auto(AVCodecContext *ctx, const enum AVPixelFormat *formats) {
    return sc_hwdec_select_format(ctx, formats, false);
}

static enum AVPixelFormat
sc_hwdec_get_format_forced(AVCodecContext *ctx,
                           const enum AVPixelFormat *formats) {
    return sc_hwdec_select_format(ctx, formats, true);
}

#endif

AVCodecContext *
sc_hwdec_clone_unopened_video(const AVCodecContext *original) {
    const AVCodec *codec = original->codec;
    AVCodecContext *copy = avcodec_alloc_context3(codec);

    if (copy) {
        // These are the demuxer's video configuration before decoder opening.
        copy->width = original->width;
        copy->height = original->height;
        copy->pix_fmt = original->pix_fmt;
        copy->flags = original->flags;
        copy->flags2 = original->flags2;
        copy->pkt_timebase = original->pkt_timebase;
        copy->time_base = original->time_base;
    }

    return copy;
}

#ifdef HAVE_D3D11VA
static void
sc_hwdec_split_uv(const uint8_t *uv, uint8_t *u, uint8_t *v, int pairs) {
    int col = 0;
#ifdef SC_HWDEC_SSE2
    // Each little-endian word contains one U/V pair. Never load row padding.
    const __m128i mask = _mm_set1_epi16(0xff);
    for (; col + 16 <= pairs; col += 16) {
        const uint8_t *src = uv + 2 * col;
        __m128i lo = _mm_loadu_si128((const void *) src);
        __m128i hi = _mm_loadu_si128((const void *) (src + 16));
        __m128i us = _mm_packus_epi16(_mm_and_si128(lo, mask),
                                       _mm_and_si128(hi, mask));
        __m128i vs = _mm_packus_epi16(_mm_srli_epi16(lo, 8),
                                       _mm_srli_epi16(hi, 8));
        _mm_storeu_si128((void *) (u + col), us);
        _mm_storeu_si128((void *) (v + col), vs);
    }
#endif
    for (; col < pairs; ++col) {
        u[col] = uv[2 * col];
        v[col] = uv[2 * col + 1];
    }
}

const AVFrame *
sc_hwdec_to_planar(const AVFrame *downloaded, AVFrame *scratch) {
    if (sc_hwdec_is_planar(downloaded->format)) {
        return downloaded;
    }

    int width = downloaded->width;
    int height = downloaded->height;

    if (downloaded->format != AV_PIX_FMT_NV12 || width <= 0 || height <= 0
            || width > UINT16_MAX || height > UINT16_MAX
            || !downloaded->data[0] || !downloaded->data[1]
            || downloaded->linesize[0] < width
            || downloaded->linesize[1] < ((width + 1) / 2) * 2) {
        return NULL;
    }

    scratch->format = AV_PIX_FMT_YUV420P;
    scratch->width = width;
    scratch->height = height;

    if (av_frame_get_buffer(scratch, 0) < 0
            || av_frame_copy_props(scratch, downloaded) < 0) {
        av_frame_unref(scratch);
        return NULL;
    }

    // Keep an independent planar buffer: borrowing Y could pin the entire
    // downloaded NV12 buffer, including interleaved chroma, in every sink.
    if (downloaded->linesize[0] == width && scratch->linesize[0] == width) {
        memcpy(scratch->data[0], downloaded->data[0], (size_t) width * height);
    } else {
        for (int row = 0; row < height; ++row) {
            memcpy(scratch->data[0] + (size_t) row * scratch->linesize[0],
                   downloaded->data[0] + (size_t) row * downloaded->linesize[0],
                   width);
        }
    }

    int chroma_width = (width + 1) / 2;
    int chroma_height = (height + 1) / 2;
    for (int row = 0; row < chroma_height; ++row) {
        const uint8_t *uv = downloaded->data[1]
                          + (size_t) row * downloaded->linesize[1];
        uint8_t *u = scratch->data[1] + (size_t) row * scratch->linesize[1];
        uint8_t *v = scratch->data[2] + (size_t) row * scratch->linesize[2];

        sc_hwdec_split_uv(uv, u, v, chroma_width);
    }

    return scratch;
}

const AVFrame *
sc_hwdec_download(const AVFrame *frame, AVFrame *downloaded, AVFrame *planar) {
    int result = av_hwframe_transfer_data(downloaded, frame, 0);
    if (result < 0 || av_frame_copy_props(downloaded, frame) < 0) {
        LOGE("Could not download D3D11VA frame and metadata");
        return NULL;
    }
    return sc_hwdec_to_planar(downloaded, planar);
}
#endif

int
sc_hwdec_open_video(AVCodecContext **ctx, const AVCodec *codec,
                    enum sc_hwdec_mode mode) {
#ifdef HAVE_D3D11VA
    bool forced = mode == SC_HWDEC_D3D11VA;

    // Seamless currently supports only software AV1.
    if (codec->id == AV_CODEC_ID_AV1) {
        if (forced) {
            LOGE("D3D11VA is unavailable for AV1 with Seamless stream sessions");
            return AVERROR(ENOSYS);
        }

        mode = SC_HWDEC_DISABLED;
    }

    if (mode != SC_HWDEC_DISABLED && sc_hwdec_has_d3d11va(codec)) {
        AVBufferRef *device = (*ctx)->hw_device_ctx;
        (*ctx)->hw_device_ctx = NULL;
        int result = device ? 0 : av_hwdevice_ctx_create(&device, AV_HWDEVICE_TYPE_D3D11VA,
                                            NULL, NULL, 0);

        if (result >= 0) {
            AVCodecContext *software = forced ? NULL
                : sc_hwdec_clone_unopened_video(*ctx);

            if (!forced && !software) {
                av_buffer_unref(&device);
                return AVERROR(ENOMEM);
            }

            (*ctx)->hw_device_ctx = device;
            (*ctx)->get_format = forced ? sc_hwdec_get_format_forced
                                       : sc_hwdec_get_format_auto;
            // Upstream v5.0.1 f6dce15: do not accept H.265 profile mismatch.
            if (codec->id == AV_CODEC_ID_H264) {
                (*ctx)->hwaccel_flags |= AV_HWACCEL_FLAG_ALLOW_PROFILE_MISMATCH;
            }

            result = avcodec_open2(*ctx, codec, NULL);

            if (result >= 0 || forced) {
                avcodec_free_context(&software);
                return result;
            }

            avcodec_free_context(ctx);
            *ctx = software;
        } else if (forced) {
            LOGE("Could not create D3D11VA device: %s", av_err2str(result));
            return result;
        }
    } else if (forced) {
        LOGE("The selected codec does not support D3D11VA in this build");
        return AVERROR(ENOSYS);
    }
    av_buffer_unref(&(*ctx)->hw_device_ctx);
#else
    if (mode == SC_HWDEC_D3D11VA) {
        LOGE("D3D11VA is unavailable in this build");
        return AVERROR(ENOSYS);
    }
#endif

    LOGI("Video decoding: software");
    return avcodec_open2(*ctx, codec, NULL);
}
