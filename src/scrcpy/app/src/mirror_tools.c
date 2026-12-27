#include "mirror_panel.h"

#include <assert.h>
#include <stdlib.h>
#include <string.h>

#include "util/log.h"

static const struct {
    const char *name;
    const char *fallback;
} messages[MESSAGE_COUNT] = {
    [BACK] = {"SC_PANEL_back", "Back"},
    [HOME] = {"SC_PANEL_home", "Home"},
    [RECENTS] = {"SC_PANEL_recent", "Recents"},
    [ROTATE] = {"SC_PANEL_rotate", "Rotate phone"},
    [QUIETER] = {"SC_PANEL_quieter", "Volume −"},
    [LOUDER] = {"SC_PANEL_louder", "Volume +"},
    [DISPLAY_OFF] = {"SC_PANEL_screenOff", "Screen off"},
    [DISPLAY_ON] = {"SC_PANEL_screenOn", "Screen on"},
    [FREEZE] = {"SC_PANEL_freeze", "Freeze view"},
    [PIN] = {"SC_PANEL_pin", "Pin on top"},
    [MINI] = {"SC_PANEL_mini", "Mini view"},
    [STATS] = {"SC_PANEL_stats", "Show FPS"},
    [SNAPSHOT] = {"SC_PANEL_png", "Save PNG"},
    [COPY_IMAGE] = {"SC_PANEL_copy", "Copy image"},
    [GIF] = {"SC_PANEL_gif", "GIF ≤ 15 s"},
    [MP4] = {"SC_PANEL_mp4", "Record MP4"},
    [DOCK] = {"SC_PANEL_dock", "Dock"},
    [EDIT] = {"SC_PANEL_edit", "Customize"},
    [HIDE] = {"SC_PANEL_hide", "Hide · ALT+F8"},
    [MSG_TITLE] = {"SC_PANEL_title", "Mirror tools"},
    [MSG_MOVE] = {"SC_PANEL_move", "Drag header to move"},
    [MSG_START_FAILED] = {"SC_PANEL_startFailed", "Could not start saving"},
    [MSG_SAVING] = {"SC_PANEL_saving", "Saving…"},
    [MSG_SAVE_FAILED] = {"SC_PANEL_saveFailed", "Save failed"},
    [MSG_GIF_SAVED] = {"SC_PANEL_gifSaved", "GIF saved to Videos"},
    [MSG_PNG_SAVED] = {"SC_PANEL_pngSaved", "PNG saved to Pictures"},
    [MSG_GIF_FAILED] = {"SC_PANEL_gifFailed", "GIF capture failed"},
    [MSG_MUTED] = {"SC_PANEL_muted", "no audio"},
    [MSG_WAIT] = {"SC_PANEL_wait", "Waiting for keyframe"},
    [MSG_CANCEL_MP4] = {"SC_PANEL_cancelMp4", "Cancel MP4"},
    [MSG_STOP_MP4] = {"SC_PANEL_stopMp4", "Stop MP4"},
    [MSG_SAVING_MP4] = {"SC_PANEL_savingMp4", "Saving MP4"},
    [MSG_STOP_GIF] = {"SC_PANEL_stopGif", "Stop GIF"},
    [MSG_RESUME] = {"SC_PANEL_resume", "Resume view"},
    [MSG_DONE] = {"SC_PANEL_done", "Done"},
    [MSG_RESTORE] = {"SC_PANEL_restore", "Restore size"},
    [MSG_HIDE_STATS] = {"SC_PANEL_hideStats", "Hide FPS"},
    [MSG_UNPIN] = {"SC_PANEL_unpin", "Unpin"},
    [MSG_CAPTURE_FAILED] = {"SC_PANEL_captureFailed", "Capture failed"},
    [MSG_COPIED] = {"SC_PANEL_copied", "Image copied"},
    [MSG_COPY_FAILED] = {"SC_PANEL_copyFailed", "Copy failed"},
    [MSG_MP4_FAILED] = {"SC_PANEL_mp4Failed", "MP4 failed"},
    [MSG_CHOOSE] = {"SC_PANEL_choose", "Select tools to show or hide"},
    [MSG_LAYOUT] = {"SC_PANEL_layout", "Layout set for this window"},
    [MSG_MP4_SAVED] = {"SC_PANEL_mp4Saved", "MP4 saved to Videos"},
    [MSG_CANCELLED] = {"SC_PANEL_cancelled", "MP4 cancelled"},
    [MSG_SKIPPED] = {"SC_PANEL_skipped", "skipped"},
};

static const enum sc_shortcut_action remote[] = {
    SC_SHORTCUT_ACTION_BACK, SC_SHORTCUT_ACTION_HOME, SC_SHORTCUT_ACTION_RECENT,
    SC_SHORTCUT_ACTION_ROTATE_DEVICE, SC_SHORTCUT_ACTION_VOLUME_DOWN,
    SC_SHORTCUT_ACTION_VOLUME_UP, SC_SHORTCUT_ACTION_SCREEN_OFF,
    SC_SHORTCUT_ACTION_SCREEN_ON,
};

static void
notice(struct sc_mirror_tools *tools, const char *message) {
    tools->notice = message;
    tools->notice_end = SDL_GetTicks() + NOTICE_MS;
    tools->dirty = true;
}

static int
save_worker(void *userdata) {
    struct save_job *job = userdata;
    SDL_IOStream *file = SDL_IOFromDynamicMem();
    bool ok = false;
    if (file) {
        bool encoded = job->clip ? sc_mirror_clip_write(job->clip, file)
                                 : SDL_SavePNG_IO(job->image, file, false);
        if (encoded) {
            void *bytes = SDL_GetPointerProperty(SDL_GetIOProperties(file),
                SDL_PROP_IOSTREAM_DYNAMIC_MEMORY_POINTER, NULL);
            Sint64 size = SDL_GetIOSize(file);
            ok = bytes && size > 0 && size <= UINT32_MAX
              && sc_panel_save_bytes(job->clip != NULL, bytes, (uint32_t) size);
        }
        SDL_CloseIO(file);
    }
    if (!ok) {
        LOGW("Could not save mirror capture");
    }
    atomic_store(&job->done, true);
    return ok;
}

static void
release_job(struct save_job *job) {
    SDL_DestroySurface(job->image);
    free(job->clip);
    job->image = NULL;
    job->clip = NULL;
    job->started = false;
}

static void
save_capture(struct sc_mirror_tools *tools, SDL_Surface *image,
             struct sc_mirror_clip *clip) {
    struct save_job *job = &tools->save;
    assert(!job->started);
    job->image = image;
    job->clip = clip;
    atomic_init(&job->done, false);
    if (!sc_thread_create(&job->thread, save_worker, "mirror-save", job)) {
        release_job(job);
        notice(tools, tools->labels[MSG_START_FAILED]);
        return;
    }
    job->started = true;
    notice(tools, tools->labels[MSG_SAVING]);
}

static void
check_job(struct sc_mirror_tools *tools, bool wait) {
    struct save_job *job = &tools->save;
    if (!job->started || (!wait && !atomic_load(&job->done))) {
        return;
    }

    int result;
    sc_thread_join(&job->thread, &result);
    if (tools->panel) {
        notice(tools, !result ? tools->labels[MSG_SAVE_FAILED]
                              : job->clip ? tools->labels[MSG_GIF_SAVED]
                                          : tools->labels[MSG_PNG_SAVED]);
    }
    release_job(job);
}

static void
finish_clip(struct sc_mirror_tools *tools, uint64_t now) {
    struct sc_mirror_clip *clip = tools->clip;
    tools->clip = NULL;
    clip->times[clip->count] = now;
    save_capture(tools, NULL, clip);
}

static void
sample_clip(struct sc_mirror_tools *tools, struct sc_screen *screen, uint64_t now) {
    if (tools->clip && now - tools->clip->times[0] >= SC_CLIP_SECONDS * 1000) {
        finish_clip(tools, now);
        return;
    }
    if (tools->clip && now < tools->next_sample) {
        return;
    }
    SDL_Surface *image = sc_screen_capture(screen);
    if (image && !tools->clip) {
        tools->clip = sc_mirror_clip_create(image->w, image->h);
    }
    bool ok = tools->clip && sc_mirror_clip_append(tools->clip, image, now);
    SDL_DestroySurface(image);
    if (!ok) {
        free(tools->clip);
        tools->clip = NULL;
        notice(tools, tools->labels[MSG_GIF_FAILED]);
        return;
    }
    tools->next_sample = now + 1000 / SC_CLIP_FPS;
    if (tools->clip->count == SC_CLIP_FRAMES) {
        finish_clip(tools, now + 1000 / SC_CLIP_FPS);
    }
}

const char *
sc_tools_status(const struct sc_mirror_tools *tools, char *timer,
                size_t capacity, bool *alert) {
    *alert = false;
    const char *info = tools->stats ? tools->rates : tools->labels[MSG_MOVE];
    uint64_t now = SDL_GetTicks();
    if (tools->mp4 == SC_QUICK_WAITING) {
        info = tools->labels[MSG_WAIT];
    } else if (tools->mp4 == SC_QUICK_RECORDING) {
        unsigned elapsed = (unsigned) ((now - tools->mp4_started) / 1000);
        SDL_snprintf(timer, capacity, "MP4  %02u:%02u  %s",
                 elapsed / 60, elapsed % 60,
                 tools->mp4_audio ? "" : tools->labels[MSG_MUTED]);
        info = timer;
        *alert = true;
    } else if (tools->clip) {
        unsigned elapsed = (unsigned) ((now - tools->clip->times[0]) / 1000);
        SDL_snprintf(timer, capacity, "GIF  %us / %us   %s",
                 elapsed, SC_CLIP_SECONDS, tools->labels[MSG_MUTED]);
        info = timer;
        *alert = true;
    } else if (now < tools->notice_end) {
        info = tools->notice;
    }
    return info;
}

bool
sc_tools_available(const struct sc_mirror_tools *tools,
                   const struct sc_screen *screen, enum action action) {
    bool recording = tools->mp4 == SC_QUICK_RECORDING || tools->mp4 == SC_QUICK_WAITING;
    if (action == HIDE) {
        if (recording) {
            return false;
        }
        const struct sc_input_manager *im = &screen->im;
        bool claimed;
        sc_shortcut_map_match(&im->shortcuts, SDLK_F8, im->sdl_shortcut_mods,
                              im->sdl_shortcut_mods, im->camera, 0, &claimed);
        return im->sdl_shortcut_mods && !claimed;
    }
    if (tools->editing) {
        return true;
    }
    if (action < EDIT && tools->excluded[action]) {
        return false;
    }
    if ((unsigned) action < ARRAY_LEN(remote)) {
        return !screen->paused && !screen->camera && screen->im.binding.controller
            && ((action == DISPLAY_ON || action == DISPLAY_OFF || action == ROTATE)
                 || screen->im.binding.kp);
    }
    if (action == MP4) {
        return !tools->clip && (tools->mp4 == SC_QUICK_READY || recording);
    }
    if (recording && (action == GIF || action == EDIT)) {
        return false;
    }
    if (action == MINI) {
        return !(SDL_GetWindowFlags(screen->window)
               & (SDL_WINDOW_MAXIMIZED | SDL_WINDOW_FULLSCREEN));
    }
    if (action == GIF || action == EDIT || action == SNAPSHOT) {
        return !tools->save.started && (!tools->clip || action == GIF);
    }
    return true;
}

const char *
sc_tools_label(const struct sc_mirror_tools *tools, const struct sc_screen *screen,
               enum action action) {
    switch (action) {
        case MP4:
            switch (tools->mp4) {
                case SC_QUICK_WAITING: return tools->labels[MSG_CANCEL_MP4];
                case SC_QUICK_RECORDING: return tools->labels[MSG_STOP_MP4];
                case SC_QUICK_SAVING: return tools->labels[MSG_SAVING_MP4];
                default: return tools->labels[action];
            }
        case GIF: return tools->clip ? tools->labels[MSG_STOP_GIF] : tools->labels[action];
        case FREEZE: return screen->paused ? tools->labels[MSG_RESUME] : tools->labels[action];
        case EDIT: return tools->editing ? tools->labels[MSG_DONE] : tools->labels[action];
        case MINI: return tools->mini ? tools->labels[MSG_RESTORE] : tools->labels[action];
        case STATS: return tools->stats ? tools->labels[MSG_HIDE_STATS] : tools->labels[action];
        case PIN:
            return SDL_GetWindowFlags(screen->window) & SDL_WINDOW_ALWAYS_ON_TOP
                 ? tools->labels[MSG_UNPIN] : tools->labels[action];
        default: return tools->labels[action];
    }
}

int
sc_tools_px(int dpi, int units) {
    return (units * dpi + 48) / 96;
}

void
sc_tools_compute_layout(const struct sc_mirror_tools *tools, SDL_Window *window,
                        SDL_Rect owner, SDL_Rect work, struct sc_tools_layout *layout) {
    float scale = SDL_GetWindowDisplayScale(window);
    int dpi = (int) (96 * (scale ? scale : 1));
    int max_h = HEADER + FOOTER + ROW * ((BUTTON_COUNT + 1) / 2);
    dpi = SDL_min(dpi, work.h * 96 / max_h);
    dpi = SDL_min(dpi, work.w * 96 / (COL * 2 + GAP));
    dpi = SDL_max(1, dpi);
    layout->dpi = dpi;

    int visible = 0;
    for (int i = 0; i < BUTTON_COUNT; ++i) {
        if (!tools->editing && i < EDIT && tools->excluded[i]) {
            layout->buttons[i] = (SDL_Rect) {0};
            continue;
        }
        bool span = i == HIDE && !(visible % 2);
        layout->buttons[i] = (SDL_Rect) {
            sc_tools_px(dpi, GAP + COL * (visible % 2)),
            sc_tools_px(dpi, HEADER + ROW * (visible / 2)),
            sc_tools_px(dpi, (span ? 2 : 1) * COL - GAP),
            sc_tools_px(dpi, ROW - GAP),
        };
        ++visible;
    }

    int w = sc_tools_px(dpi, COL * 2 + GAP);
    int h = sc_tools_px(dpi, HEADER + FOOTER + ROW * ((visible + 1) / 2));
    int side = sc_tools_px(dpi, HEADER);
    layout->cross = (SDL_Rect) {w - side, 0, side, side};

    int gap = sc_tools_px(dpi, GAP);
    int x = owner.x + owner.w + gap;
    int y = owner.y;
    if (tools->floating) {
        x = owner.x + tools->offset.x;
        y = owner.y + tools->offset.y;
    } else if (x + w > work.x + work.w) {
        x = owner.x - gap - w;
    }
    layout->bounds = (SDL_Rect) {
        SDL_clamp(x, work.x, work.x + work.w - w),
        SDL_clamp(y, work.y, work.y + work.h - h), w, h,
    };
}

static void
toggle_mini(struct sc_mirror_tools *tools, SDL_Window *window) {
    int w, h;
    if (!SDL_GetWindowSize(window, &w, &h) || w < 1 || h < 1) {
        return;
    }
    if (!tools->mini) {
        tools->original_w = w;
        tools->original_h = h;
        int edge = SDL_max(w, h);
        w = SDL_max(1, w * MINI_EDGE / edge);
        h = SDL_max(1, h * MINI_EDGE / edge);
    } else {
        w = tools->original_w;
        h = tools->original_h;
    }
    if (SDL_SetWindowSize(window, w, h)) {
        tools->mini = !tools->mini;
    }
}

static void
run_action(struct sc_mirror_tools *tools, struct sc_screen *screen,
           enum action action, struct sc_quick_record *capture) {
    if (!sc_tools_available(tools, screen, action)) {
        return;
    }
    if (tools->editing && action < EDIT) {
        tools->excluded[action] = !tools->excluded[action];
        return;
    }
    if ((unsigned) action < ARRAY_LEN(remote)) {
        sc_input_manager_tap(&screen->im, tools->generation, remote[action]);
        return;
    }

    switch (action) {
        case FREEZE:
            sc_input_manager_tap(&screen->im, tools->generation,
                screen->paused ? SC_SHORTCUT_ACTION_UNPAUSE : SC_SHORTCUT_ACTION_PAUSE);
            break;
        case SNAPSHOT:
        case COPY_IMAGE: {
            SDL_Surface *image = sc_screen_capture(screen);
            if (!image) {
                notice(tools, tools->labels[MSG_CAPTURE_FAILED]);
            } else if (action == SNAPSHOT) {
                save_capture(tools, image, NULL);
            } else {
                bool ok = sc_panel_copy_image(tools->panel, image);
                SDL_DestroySurface(image);
                notice(tools, ok ? tools->labels[MSG_COPIED] : tools->labels[MSG_COPY_FAILED]);
            }
            break;
        }
        case MP4:
            if (tools->mp4 == SC_QUICK_READY) {
                char *file = sc_panel_capture_path(SDL_FOLDER_VIDEOS, "mp4");
                if (!file || !sc_quick_record_start(capture, file)) {
                    notice(tools, tools->labels[MSG_MP4_FAILED]);
                }
                SDL_free(file);
            } else {
                sc_quick_record_stop(capture);
            }
            break;
        case GIF:
            if (tools->clip) {
                finish_clip(tools, SDL_GetTicks());
            } else {
                sample_clip(tools, screen, SDL_GetTicks());
            }
            break;
        case PIN:
            SDL_SetWindowAlwaysOnTop(screen->window,
                !(SDL_GetWindowFlags(screen->window) & SDL_WINDOW_ALWAYS_ON_TOP));
            break;
        case MINI:
            toggle_mini(tools, screen->window);
            break;
        case STATS:
            tools->stats = !tools->stats;
            break;
        case DOCK:
            tools->floating = false;
            break;
        case EDIT:
            tools->editing = !tools->editing;
            tools->reflow = true;
            notice(tools, tools->editing ? tools->labels[MSG_CHOOSE]
                                          : tools->labels[MSG_LAYOUT]);
            break;
        case HIDE:
            screen->tools_hidden = true;
            break;
        default:
            break;
    }
}

void
sc_mirror_tools_suspend(struct sc_mirror_tools *tools) {
    if (!tools) {
        return;
    }
    if (tools->clip) {
        finish_clip(tools, SDL_GetTicks());
    }

    // Drop the exact command target before retiring its input endpoints.
    if (tools->panel) {
        sc_panel_destroy(tools->panel);
        tools->panel = NULL;
    }
    tools->editing = false;
    tools->generation = 0;
    tools->mp4 = SC_QUICK_UNAVAILABLE;
    tools->pending = BUTTON_COUNT;
}

void
sc_mirror_tools_destroy(struct sc_mirror_tools *tools) {
    if (tools) {
        sc_mirror_tools_suspend(tools);
        check_job(tools, true);
        free(tools);
    }
}

void
sc_mirror_tools_poll(struct sc_mirror_tools **slot, struct sc_screen *screen,
                     struct sc_quick_record *capture) {
    if (!screen->video || !screen->window_shown || screen->reconnecting
            || !sc_input_manager_is_ready(&screen->im)) {
        return;
    }
    if (!*slot) {
        *slot = calloc(1, sizeof(**slot));
        if (!*slot) {
            return;
        }

        // Copy once. Localized text is always data, never a format string.
        for (size_t i = 0; i < MESSAGE_COUNT; ++i) {
            char *dest = (*slot)->labels[i];
            size_t capacity = sizeof((*slot)->labels[i]);
            const char *label = SDL_getenv(messages[i].name);
            if (!label || !*label || strlen(label) >= capacity || strpbrk(label, "\r\n\t")) {
                label = messages[i].fallback;
            }
            SDL_strlcpy(dest, label, capacity);
        }
    }

    struct sc_mirror_tools *tools = *slot;
    uint64_t now = SDL_GetTicks();
    if (tools->generation != screen->generation) {
        sc_mirror_tools_suspend(tools);
        tools->generation = screen->generation;
        tools->stats_start = now;
        tools->last_frames = screen->presented;
        tools->last_skipped = screen->skipped;
        tools->rates[0] = 0;
        tools->dirty = true;
        tools->reflow = true;
        if (!sc_panel_create(tools, screen->window)) {
            LOGW("Could not create mirror tools");
        }
    }
    check_job(tools, false);
    if (!tools->panel) {
        return;
    }

    bool hidden = SDL_GetWindowFlags(screen->window)
               & (SDL_WINDOW_HIDDEN | SDL_WINDOW_MINIMIZED | SDL_WINDOW_FULLSCREEN);
    if (!sc_panel_events(tools)) {
        hidden = true;
    }
    if (tools->pending != BUTTON_COUNT) {
        enum action action = tools->pending;
        tools->pending = BUTTON_COUNT;
        if (!hidden && !screen->tools_hidden) {
            run_action(tools, screen, action, capture);
            tools->dirty = true;
        }
    }
    enum sc_quick_state state = sc_quick_record_poll(capture, &tools->mp4_audio);
    if (tools->mp4 != state) {
        tools->mp4 = state;
        tools->dirty = true;
        switch (state) {
            case SC_QUICK_RECORDING: tools->mp4_started = SDL_GetTicks(); break;
            case SC_QUICK_SAVED: notice(tools, tools->labels[MSG_MP4_SAVED]); break;
            case SC_QUICK_CANCELLED: notice(tools, tools->labels[MSG_CANCELLED]); break;
            case SC_QUICK_FAILED: notice(tools, tools->labels[MSG_MP4_FAILED]); break;
            default: break;
        }
    }
    if (hidden || screen->tools_hidden) {
        if (tools->clip) {
            finish_clip(tools, SDL_GetTicks());
        }
        sc_panel_hide(tools->panel);
        return;
    }
    if (tools->clip) {
        sample_clip(tools, screen, SDL_GetTicks());
    }

    uint64_t elapsed = now - tools->stats_start;
    if (elapsed >= STATS_MS) {
        unsigned fps = (screen->presented - tools->last_frames) * 1000 / elapsed;
        unsigned skipped = screen->skipped - tools->last_skipped;
        SDL_snprintf(tools->rates, sizeof(tools->rates), "%u FPS   %u %s",
                 fps, skipped, tools->labels[MSG_SKIPPED]);
        tools->stats_start = now;
        tools->last_frames = screen->presented;
        tools->last_skipped = screen->skipped;
        tools->dirty = true;
    }
    if (tools->dirty || now - tools->last_layout >= LAYOUT_MS) {
        sc_panel_layout(tools, screen);
        tools->dirty = false;
        tools->reflow = false;
        tools->last_layout = now;
    }
}
