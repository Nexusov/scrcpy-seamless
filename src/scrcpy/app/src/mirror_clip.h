#ifndef SC_MIRROR_CLIP_H
#define SC_MIRROR_CLIP_H

#include <SDL3/SDL.h>

// A 15-second, 5 fps silent preview. At most 17,280,000 indexed pixels.
#define SC_CLIP_SECONDS 15
#define SC_CLIP_FPS 5
#define SC_CLIP_FRAMES (SC_CLIP_SECONDS * SC_CLIP_FPS)
#define SC_CLIP_EDGE 480

struct sc_mirror_clip {
    int width;
    int height;
    unsigned count;
    uint64_t times[SC_CLIP_FRAMES + 1];
    uint8_t pixels[];
};

struct sc_mirror_clip *
sc_mirror_clip_create(int w, int h);

bool
sc_mirror_clip_append(struct sc_mirror_clip *clip, const SDL_Surface *surface,
                      uint64_t now);

bool
sc_mirror_clip_write(const struct sc_mirror_clip *clip, SDL_IOStream *file);

#endif
