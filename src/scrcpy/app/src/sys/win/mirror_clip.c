#include "mirror_clip.h"

#include <stdlib.h>

// Fixed canvas and palette keep memory independent of stream resolution.
struct sc_mirror_clip *
sc_mirror_clip_create(int w, int h) {
    if (w <= 0 || h <= 0) {
        return NULL;
    }

    int edge = SDL_max(SC_CLIP_EDGE, SDL_max(w, h));
    int width = SDL_max(1, (int) ((int64_t) w * SC_CLIP_EDGE / edge));
    int height = SDL_max(1, (int) ((int64_t) h * SC_CLIP_EDGE / edge));
    struct sc_mirror_clip *clip = malloc(sizeof(*clip)
                                        + width * height * SC_CLIP_FRAMES);
    if (clip) {
        clip->width = width;
        clip->height = height;
        clip->count = 0;
    }
    return clip;
}

bool
sc_mirror_clip_append(struct sc_mirror_clip *clip, const SDL_Surface *surface,
                      uint64_t now) {
    if (clip->count >= SC_CLIP_FRAMES || !surface || surface->w <= 0
            || surface->h <= 0 || surface->format != SDL_PIXELFORMAT_XRGB8888) {
        return false;
    }

    // Letterbox changes of size or orientation inside the initial canvas.
    int w = clip->width;
    int h = clip->height;
    int fw = SDL_min(w, (int64_t) h * surface->w / surface->h);
    int fh = SDL_min(h, (int64_t) w * surface->h / surface->w);
    if (!fw || !fh) {
        return false;
    }

    uint8_t *dst = clip->pixels + clip->count * w * h;
    SDL_memset(dst, 0, w * h);
    dst += (h - fh) / 2 * w + (w - fw) / 2;

    for (int y = 0; y < fh; ++y) {
        size_t row = (size_t) y * surface->h / fh;
        const uint8_t *src = (uint8_t *) surface->pixels + row * surface->pitch;
        for (int x = 0; x < fw; ++x) {
            const uint8_t *p = src + (size_t) x * surface->w / fw * 4;
            dst[y * w + x] = (p[2] & 0xe0) | ((p[1] >> 3) & 0x1c) | (p[0] >> 6);
        }
    }

    clip->times[clip->count++] = now;
    return true;
}

static bool
write_bytes(SDL_IOStream *file, const void *data, size_t size) {
    return SDL_WriteIO(file, data, size) == size;
}

// GIF LZW literal runs. Reset before the dictionary needs ten-bit codes.
// 216 pixels + one clear code fit in one 255-byte block with carry.
static bool
write_pixels(SDL_IOStream *file, const uint8_t *pixels, size_t count) {
    enum { RUN = 216, CLEAR = 256, END = 257 };
    uint8_t block[256];
    unsigned pending = 0;
    unsigned bits = 0;
    if (!SDL_WriteU8(file, 8)) {
        return false;
    }

    while (count) {
        unsigned n = SDL_min(count, RUN);
        unsigned len = 0;
        bool last = count == n;
        for (unsigned i = 0; i <= n + last; ++i) {
            unsigned code = i == 0 ? CLEAR : i > n ? END : *pixels++;
            pending |= code << bits;
            bits += 9;
            while (bits >= 8) {
                block[++len] = (uint8_t) pending;
                pending >>= 8;
                bits -= 8;
            }
        }

        if (last && bits) {
            block[++len] = (uint8_t) pending;
        }
        SDL_assert(len <= 255);
        block[0] = len;
        if (!write_bytes(file, block, len + 1)) {
            return false;
        }
        count -= n;
    }

    return SDL_WriteU8(file, 0);
}

bool
sc_mirror_clip_write(const struct sc_mirror_clip *clip, SDL_IOStream *file) {
    int w = clip->width;
    int h = clip->height;
    if (!clip->count || !write_bytes(file, "GIF89a", 6)
            || !SDL_WriteU16LE(file, w) || !SDL_WriteU16LE(file, h)
            || !SDL_WriteU8(file, 0xf7) || !SDL_WriteU16LE(file, 0)) {
        return false;
    }
    uint8_t palette[256][3];
    for (unsigned i = 0; i < 256; ++i) {
        palette[i][0] = (i >> 5) * 255 / 7;
        palette[i][1] = ((i >> 2) & 7) * 255 / 7;
        palette[i][2] = (i & 3) * 255 / 3;
    }
    static const char loop[] = "\x21\xff\x0b" "NETSCAPE2.0\x03\x01\0\0\0";
    if (!write_bytes(file, palette, sizeof(palette))
            || !write_bytes(file, loop, sizeof(loop) - 1)) {
        return false;
    }

    for (unsigned i = 0; i < clip->count; ++i) {
        uint64_t delay = (clip->times[i + 1] - clip->times[i]) / 10;
        uint16_t ticks = SDL_clamp(delay, 2, SC_CLIP_SECONDS * 100);
        if (!write_bytes(file, "\x21\xf9\x04\x04", 4)
                || !SDL_WriteU16LE(file, ticks) || !SDL_WriteU16LE(file, 0)
                || !SDL_WriteU8(file, 0x2c) || !SDL_WriteU32LE(file, 0)
                || !SDL_WriteU16LE(file, w) || !SDL_WriteU16LE(file, h)
                || !SDL_WriteU8(file, 0)
                || !write_pixels(file, clip->pixels + i * w * h, w * h)) {
            return false;
        }
    }

    return SDL_WriteU8(file, 0x3b);
}
