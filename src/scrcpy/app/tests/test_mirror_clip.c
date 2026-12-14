#include <assert.h>
#include <stdlib.h>
#include <string.h>

#include "sys/win/mirror_clip.h"

int
main(int argc, char **argv) {
    assert(!sc_mirror_clip_create(0, 100));
    struct sc_mirror_clip *clip = sc_mirror_clip_create(960, 120);
    assert(clip && clip->width == 480 && clip->height == 60);
    SDL_Surface *frame = SDL_CreateSurface(960, 120, SDL_PIXELFORMAT_XRGB8888);
    SDL_IOStream *file = SDL_IOFromDynamicMem();
    assert(frame && file);
    assert(!sc_mirror_clip_write(clip, file));
    assert(!sc_mirror_clip_append(clip, NULL, 0));
    assert(SDL_FillSurfaceRect(frame, NULL, 0x00ff0000));
    assert(sc_mirror_clip_append(clip, frame, 100));
    assert(clip->pixels[0] == 0xe0);
    SDL_DestroySurface(frame);

    frame = SDL_CreateSurface(120, 960, SDL_PIXELFORMAT_XRGB8888);
    assert(frame && SDL_FillSurfaceRect(frame, NULL, 0x000000ff));
    assert(sc_mirror_clip_append(clip, frame, 300));
    unsigned offset = clip->width * clip->height;
    assert(clip->pixels[offset] == 0);
    assert(clip->pixels[offset + clip->width / 2] == 3);
    clip->times[2] = 550;
    assert(sc_mirror_clip_write(clip, file));
    Sint64 size = SDL_GetIOSize(file);
    const uint8_t *bytes = SDL_GetPointerProperty(SDL_GetIOProperties(file),
        SDL_PROP_IOSTREAM_DYNAMIC_MEMORY_POINTER, NULL);
    assert(size > 0 && bytes && !memcmp(bytes, "GIF89a", 6));
    assert(bytes[size - 1] == 0x3b);
    if (argc == 2) {
        assert(SDL_SaveFile(argv[1], bytes, size));
    }
    assert(SDL_CloseIO(file));
    uint8_t tiny[64];
    file = SDL_IOFromMem(tiny, sizeof(tiny));
    assert(file && !sc_mirror_clip_write(clip, file));
    assert(SDL_CloseIO(file));

    for (unsigned i = 2; i < SC_CLIP_FRAMES; ++i) {
        assert(sc_mirror_clip_append(clip, frame, i * 200 + 100));
    }
    assert(!sc_mirror_clip_append(clip, frame, SC_CLIP_SECONDS * 1000 + 100));
    SDL_DestroySurface(frame);
    free(clip);
    return 0;
}
