#include "common.h"
#ifdef HAVE_D3D11VA
# define COBJMACROS
# include <d3d11.h>
# include <libavutil/hwcontext.h>
# include <libavutil/hwcontext_d3d11va.h>
# include "hwdec.h"
#endif

#include "texture.h"

#include <assert.h>
#include <inttypes.h>
#include <string.h>
#include <libavutil/pixfmt.h>

#include "util/log.h"

bool
sc_texture_init(struct sc_texture *tex, SDL_Renderer *renderer, bool mipmaps) {
    const char *renderer_name = SDL_GetRendererName(renderer);
    LOGI("Renderer: %s", renderer_name ? renderer_name : "(unknown)");

    tex->mipmaps = false;

    // starts with "opengl"
    bool use_opengl = renderer_name && !strncmp(renderer_name, "opengl", 6);
    if (use_opengl) {
        struct sc_opengl *gl = &tex->gl;
        sc_opengl_init(gl);

        LOGI("OpenGL version: %s", gl->version);

        if (mipmaps) {
            bool supports_mipmaps =
                sc_opengl_version_at_least(gl, 3, 0, /* OpenGL 3.0+ */
                                               2, 0  /* OpenGL ES 2.0+ */);
            if (supports_mipmaps) {
                LOGI("Trilinear filtering enabled");
                tex->mipmaps = true;
            } else {
                LOGW("Trilinear filtering disabled "
                     "(OpenGL 3.0+ or ES 2.0+ required)");
            }
        } else {
            LOGI("Trilinear filtering disabled");
        }
    } else if (mipmaps) {
        LOGD("Trilinear filtering disabled (not an OpenGL renderer)");
    }

    tex->renderer = renderer;
    tex->texture = NULL;
    return true;
}

void
sc_texture_destroy(struct sc_texture *tex) {
    if (tex->texture) {
        SDL_DestroyTexture(tex->texture);
    }
}

static enum SDL_Colorspace
sc_texture_to_sdl_color_space(enum AVColorSpace color_space,
                              enum AVColorRange color_range) {
    bool full_range = color_range == AVCOL_RANGE_JPEG;

    switch (color_space) {
        case AVCOL_SPC_BT709:
        case AVCOL_SPC_RGB:
        case AVCOL_SPC_UNSPECIFIED:
        case AVCOL_SPC_YCGCO:
            return full_range ? SDL_COLORSPACE_BT709_FULL
                              : SDL_COLORSPACE_BT709_LIMITED;
        case AVCOL_SPC_BT470BG:
        case AVCOL_SPC_SMPTE170M:
            return full_range ? SDL_COLORSPACE_BT601_FULL
                              : SDL_COLORSPACE_BT601_LIMITED;
        case AVCOL_SPC_BT2020_NCL:
        case AVCOL_SPC_BT2020_CL:
            return full_range ? SDL_COLORSPACE_BT2020_FULL
                              : SDL_COLORSPACE_BT2020_LIMITED;
        default:
            return SDL_COLORSPACE_JPEG;
    }
}

static SDL_Texture *
sc_texture_create_frame_texture(struct sc_texture *tex,
                                struct sc_size size,
                                SDL_Colorspace colorspace, bool gpu) {
    SDL_PropertiesID props = SDL_CreateProperties();
    if (!props) {
        return NULL;
    }

    bool ok =
        SDL_SetNumberProperty(props, SDL_PROP_TEXTURE_CREATE_FORMAT_NUMBER,
                              gpu ? SDL_PIXELFORMAT_NV12 : SDL_PIXELFORMAT_YV12);
    ok &= SDL_SetNumberProperty(props, SDL_PROP_TEXTURE_CREATE_ACCESS_NUMBER,
                                gpu ? SDL_TEXTUREACCESS_STATIC
                                    : SDL_TEXTUREACCESS_STREAMING);
    ok &= SDL_SetNumberProperty(props, SDL_PROP_TEXTURE_CREATE_WIDTH_NUMBER,
                                size.width);
    ok &= SDL_SetNumberProperty(props, SDL_PROP_TEXTURE_CREATE_HEIGHT_NUMBER,
                                size.height);
    ok &= SDL_SetNumberProperty(props,
                                SDL_PROP_TEXTURE_CREATE_COLORSPACE_NUMBER,
                                colorspace);

    if (!ok) {
        LOGE("Could not set texture properties");
        SDL_DestroyProperties(props);
        return NULL;
    }

    SDL_Renderer *renderer = tex->renderer;
    SDL_Texture *texture = SDL_CreateTextureWithProperties(renderer, props);
    SDL_DestroyProperties(props);
    if (!texture) {
        LOGD("Could not create texture: %s", SDL_GetError());
        return NULL;
    }

    if (tex->mipmaps) {
        struct sc_opengl *gl = &tex->gl;

        SDL_PropertiesID props = SDL_GetTextureProperties(texture);
        if (!props) {
            LOGE("Could not get texture properties: %s", SDL_GetError());
            SDL_DestroyTexture(texture);
            return NULL;
        }

        // Texture properties are borrowed; only the texture releases them.
        static const char *const opengl_keys[] = {
            SDL_PROP_TEXTURE_OPENGL_TEXTURE_NUMBER,
            SDL_PROP_TEXTURE_OPENGL_TEXTURE_U_NUMBER,
            SDL_PROP_TEXTURE_OPENGL_TEXTURE_V_NUMBER,
        };
        static const char *const opengles2_keys[] = {
            SDL_PROP_TEXTURE_OPENGLES2_TEXTURE_NUMBER,
            SDL_PROP_TEXTURE_OPENGLES2_TEXTURE_U_NUMBER,
            SDL_PROP_TEXTURE_OPENGLES2_TEXTURE_V_NUMBER,
        };
        const char *renderer_name = SDL_GetRendererName(tex->renderer);
        const char *const *keys = !renderer_name
                               || !strcmp(renderer_name, "opengl")
                                ? opengl_keys : opengles2_keys;

        for (unsigned index = 0; index < ARRAY_LEN(tex->texture_ids); ++index) {
            int64_t texture_id = SDL_GetNumberProperty(props, keys[index], 0);

            if (!texture_id) {
                LOGE("Could not get texture id: %s", SDL_GetError());
                SDL_DestroyTexture(texture);
                return NULL;
            }
            assert(!(texture_id & ~0xFFFFFFFF)); // fits in uint32_t
            tex->texture_ids[index] = texture_id;
            gl->BindTexture(GL_TEXTURE_2D, tex->texture_ids[index]);

            // Enable trilinear filtering for each YV12 plane.
            gl->TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER,
                              GL_LINEAR_MIPMAP_LINEAR);
            gl->TexParameterf(GL_TEXTURE_2D, GL_TEXTURE_LOD_BIAS, -1.f);
            gl->BindTexture(GL_TEXTURE_2D, 0);
        }
    }

    return texture;
}

static bool
sc_texture_set_planar(struct sc_texture *tex, const AVFrame *frame) {

    struct sc_size size = {frame->width, frame->height};
    assert(size.width && size.height);
    enum AVColorRange range = frame->color_range;

    if (frame->format == AV_PIX_FMT_YUVJ420P && range == AVCOL_RANGE_UNSPECIFIED) {
        range = AVCOL_RANGE_JPEG;
    }

    SDL_Colorspace colorspace =
        sc_texture_to_sdl_color_space(frame->colorspace, range);

    if (!tex->texture
            || tex->texture_type != SC_TEXTURE_TYPE_FRAME
            || tex->texture_size.width != size.width
            || tex->texture_size.height != size.height
            || tex->frame_colorspace != colorspace) {

        if (tex->texture) {
            SDL_DestroyTexture(tex->texture);
        }

        tex->texture = sc_texture_create_frame_texture(tex, size, colorspace, false);
        if (!tex->texture) {
            return false;
        }

        tex->texture_size = size;
        tex->texture_type = SC_TEXTURE_TYPE_FRAME;
        tex->frame_colorspace = colorspace;

        LOGI("Texture: %" PRIu16 "x%" PRIu16, size.width, size.height);
    }

    assert(tex->texture);
    assert(tex->texture_type == SC_TEXTURE_TYPE_FRAME);

    bool ok = SDL_UpdateYUVTexture(tex->texture, NULL,
                                   frame->data[0], frame->linesize[0],
                                   frame->data[1], frame->linesize[1],
                                   frame->data[2], frame->linesize[2]);
    if (!ok) {
        LOGD("Could not update texture: %s", SDL_GetError());
        return false;
    }

    if (tex->mipmaps) {
        struct sc_opengl *gl = &tex->gl;

        for (unsigned index = 0; index < ARRAY_LEN(tex->texture_ids); ++index) {
            assert(tex->texture_ids[index]);
            gl->BindTexture(GL_TEXTURE_2D, tex->texture_ids[index]);
            gl->GenerateMipmap(GL_TEXTURE_2D);
        }
        gl->BindTexture(GL_TEXTURE_2D, 0);
    }

    return true;
}

#ifdef HAVE_D3D11VA
// As in scrcpy 5.1, decoder-bound array textures cannot be sampled directly.
// Copy one slice on the same GPU into SDL's shader-readable NV12 texture.
static bool
sc_texture_import_d3d11(struct sc_texture *tex, const AVFrame *frame) {
    const AVHWFramesContext *pool = (void *) frame->hw_frames_ctx->data;
    if (pool->sw_format != AV_PIX_FMT_NV12 || pool->width < frame->width ||
            pool->height < frame->height || pool->width > UINT16_MAX ||
            pool->height > UINT16_MAX || !pool->device_ctx ||
            pool->device_ctx->type != AV_HWDEVICE_TYPE_D3D11VA) {
        return false;
    }

    AVD3D11VADeviceContext *d3d = pool->device_ctx->hwctx;
    SDL_PropertiesID renderer_props = SDL_GetRendererProperties(tex->renderer);
    if (!d3d || !d3d->device_context || !d3d->device ||
            d3d->device != SDL_GetPointerProperty(renderer_props,
                            SDL_PROP_RENDERER_D3D11_DEVICE_POINTER, NULL)) {
        return false;
    }

    ID3D11Texture2D *source = (void *) frame->data[0];
    uintptr_t slice = (uintptr_t) frame->data[1];
    D3D11_TEXTURE2D_DESC desc;
    ID3D11Texture2D_GetDesc(source, &desc);
    struct sc_size size = {pool->width, pool->height};
    if (slice >= desc.ArraySize || desc.MipLevels != 1 ||
            desc.Format != DXGI_FORMAT_NV12 || desc.SampleDesc.Count != 1 ||
            desc.Width != size.width || desc.Height != size.height) {
        return false;
    }

    SDL_Colorspace color = sc_texture_to_sdl_color_space(frame->colorspace,
                                                         frame->color_range);
    bool replace = !tex->texture || tex->texture_type != SC_TEXTURE_TYPE_D3D11
                || tex->texture_size.width != size.width
                || tex->texture_size.height != size.height
                || tex->frame_colorspace != color;
    SDL_Texture *texture = replace
        ? sc_texture_create_frame_texture(tex, size, color, true)
        : tex->texture;
    if (!texture) {
        return false;
    }

    SDL_PropertiesID props = SDL_GetTextureProperties(texture);
    ID3D11Texture2D *target = SDL_GetPointerProperty(
        props, SDL_PROP_TEXTURE_D3D11_TEXTURE_POINTER, NULL);
    if (!target || !SDL_FlushRenderer(tex->renderer)) {
        if (replace) {
            SDL_DestroyTexture(texture);
        }
        return false;
    }

    // SDL and the decoder share a protected immediate context. Submit before
    // releasing the AVFrame; later slice reuse is ordered on the same context.
    ID3D11DeviceContext_CopySubresourceRegion(d3d->device_context,
        (ID3D11Resource *) target, 0, 0, 0, 0, (ID3D11Resource *) source,
        (UINT) slice, NULL);

    if (replace) {
        sc_texture_reset(tex);
        tex->texture = texture;
        tex->texture_type = SC_TEXTURE_TYPE_D3D11;
        tex->texture_size = size;
        tex->frame_colorspace = color;
        LOGI("D3D11VA: GPU presentation (NV12, no CPU download)");
    }

    tex->visible = (SDL_FRect) {0, 0, frame->width, frame->height};
    return true;
}
#endif

bool
sc_texture_set_from_frame(struct sc_texture *tex, const AVFrame *frame) {
#ifdef HAVE_D3D11VA
    if (frame->format == AV_PIX_FMT_D3D11) {
        if (!frame->hw_frames_ctx || !frame->data[0]) {
            return false;
        }
        if (sc_texture_import_d3d11(tex, frame)) {
            return true;
        }

        // Import can fail after decode (e.g. unavailable SDL NV12 surface).
        // Transfer this exact frame; never replay a compressed packet.
        AVFrame *download = av_frame_alloc();
        AVFrame *planar = av_frame_alloc();
        const AVFrame *cpu = download && planar
                ? sc_hwdec_download(frame, download, planar) : NULL;
        bool ok = cpu && sc_texture_set_planar(tex, cpu);
        av_frame_free(&planar);
        av_frame_free(&download);
        return ok;
    }
#endif
    return sc_texture_set_planar(tex, frame);
}

bool
sc_texture_set_from_surface(struct sc_texture *tex, SDL_Surface *surface) {
    if (tex->texture) {
        SDL_DestroyTexture(tex->texture);
    }

    tex->texture = SDL_CreateTextureFromSurface(tex->renderer, surface);
    if (!tex->texture) {
        LOGE("Could not create texture: %s", SDL_GetError());
        return false;
    }

    tex->texture_size.width = surface->w;
    tex->texture_size.height = surface->h;
    tex->texture_type = SC_TEXTURE_TYPE_ICON;

    return true;
}

void
sc_texture_reset(struct sc_texture *tex) {
    if (tex->texture) {
        SDL_DestroyTexture(tex->texture);
        tex->texture = NULL;
    }
}
