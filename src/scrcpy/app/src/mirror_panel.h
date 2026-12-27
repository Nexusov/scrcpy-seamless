#ifndef SC_MIRROR_PANEL_H
#define SC_MIRROR_PANEL_H

#include <stdatomic.h>

#include "mirror_tools.h"
#include "mirror_clip.h"
#include "quick_record.h"
#include "screen.h"

enum action {
    BACK, HOME, RECENTS, ROTATE, QUIETER, LOUDER, DISPLAY_OFF, DISPLAY_ON,
    FREEZE, PIN, MINI, STATS, SNAPSHOT, COPY_IMAGE, GIF, MP4, DOCK,
    EDIT, HIDE, BUTTON_COUNT,
};

enum message {
    MSG_TITLE = BUTTON_COUNT,
    MSG_MOVE,
    MSG_START_FAILED,
    MSG_SAVING,
    MSG_SAVE_FAILED,
    MSG_GIF_SAVED,
    MSG_PNG_SAVED,
    MSG_GIF_FAILED,
    MSG_MUTED,
    MSG_WAIT,
    MSG_CANCEL_MP4,
    MSG_STOP_MP4,
    MSG_SAVING_MP4,
    MSG_STOP_GIF,
    MSG_RESUME,
    MSG_DONE,
    MSG_RESTORE,
    MSG_HIDE_STATS,
    MSG_UNPIN,
    MSG_CAPTURE_FAILED,
    MSG_COPIED,
    MSG_COPY_FAILED,
    MSG_MP4_FAILED,
    MSG_CHOOSE,
    MSG_LAYOUT,
    MSG_MP4_SAVED,
    MSG_CANCELLED,
    MSG_SKIPPED,
    MESSAGE_COUNT,
};

enum {
    COL = 128, ROW = 34, GAP = 4, HEADER = 31, FOOTER = 30,
    STATS_MS = 1000, NOTICE_MS = 3500, LAYOUT_MS = 50, MINI_EDGE = 360,
};

struct save_job {
    sc_thread thread;
    atomic_bool done;
    bool started;
    SDL_Surface *image;
    struct sc_mirror_clip *clip;
};

struct sc_mirror_tools {
    char labels[MESSAGE_COUNT][256];
    struct sc_mirror_panel *panel;
    bool dirty;
    bool editing;
    bool reflow;
    bool excluded[EDIT];
    bool stats;
    bool mini;
    int original_w;
    int original_h;
    bool floating;
    SDL_Point offset;
    uint64_t generation;
    enum action pending;
    uint64_t last_layout;
    uint64_t stats_start;
    uint64_t last_frames;
    uint64_t last_skipped;
    char rates[320];
    const char *notice;
    uint64_t notice_end;
    struct save_job save;
    struct sc_mirror_clip *clip;
    uint64_t next_sample;
    enum sc_quick_state mp4;
    uint64_t mp4_started;
    bool mp4_audio;
};

struct sc_tools_layout {
    int dpi;
    SDL_Rect bounds;
    SDL_Rect cross;
    SDL_Rect buttons[BUTTON_COUNT];
};

int
sc_tools_px(int dpi, int units);

void
sc_tools_compute_layout(const struct sc_mirror_tools *tools, SDL_Window *window,
                        SDL_Rect owner, SDL_Rect work, struct sc_tools_layout *layout);

// Both frontends render the same action state. They publish one pending
// action on the main thread, never a borrowed input or recording endpoint.
bool
sc_tools_available(const struct sc_mirror_tools *tools,
                   const struct sc_screen *screen, enum action action);

const char *
sc_tools_label(const struct sc_mirror_tools *tools, const struct sc_screen *screen,
               enum action action);

const char *
sc_tools_status(const struct sc_mirror_tools *tools, char *timer,
                size_t capacity, bool *alert);

bool
sc_panel_create(struct sc_mirror_tools *tools, SDL_Window *window);

void
sc_panel_destroy(struct sc_mirror_panel *panel);

bool
sc_panel_events(struct sc_mirror_tools *tools);

void
sc_panel_hide(struct sc_mirror_panel *panel);

void
sc_panel_layout(struct sc_mirror_tools *tools, struct sc_screen *screen);

bool
sc_panel_copy_image(struct sc_mirror_panel *panel, SDL_Surface *image);

char *
sc_panel_capture_path(SDL_Folder folder, const char *extension);

bool
sc_panel_save_bytes(bool gif, const void *bytes, uint32_t size);

#endif
