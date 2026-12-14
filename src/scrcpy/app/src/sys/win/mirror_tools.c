#include "mirror_tools.h"

#include <winsock2.h>
#include <windows.h>
#include <assert.h>
#include <stdatomic.h>
#include <stdlib.h>

#include "mirror_clip.h"
#include "quick_record.h"
#include "screen.h"
#include "util/log.h"
#include "util/str.h"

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

static const struct {
    const wchar_t *name;
    const wchar_t *fallback;
} messages[MESSAGE_COUNT] = {
    [BACK] = {L"SC_PANEL_back", L"Back"},
    [HOME] = {L"SC_PANEL_home", L"Home"},
    [RECENTS] = {L"SC_PANEL_recent", L"Recents"},
    [ROTATE] = {L"SC_PANEL_rotate", L"Rotate phone"},
    [QUIETER] = {L"SC_PANEL_quieter", L"Volume −"},
    [LOUDER] = {L"SC_PANEL_louder", L"Volume +"},
    [DISPLAY_OFF] = {L"SC_PANEL_screenOff", L"Screen off"},
    [DISPLAY_ON] = {L"SC_PANEL_screenOn", L"Screen on"},
    [FREEZE] = {L"SC_PANEL_freeze", L"Freeze view"},
    [PIN] = {L"SC_PANEL_pin", L"Pin on top"},
    [MINI] = {L"SC_PANEL_mini", L"Mini view"},
    [STATS] = {L"SC_PANEL_stats", L"Show FPS"},
    [SNAPSHOT] = {L"SC_PANEL_png", L"Save PNG"},
    [COPY_IMAGE] = {L"SC_PANEL_copy", L"Copy image"},
    [GIF] = {L"SC_PANEL_gif", L"GIF ≤ 15 s"},
    [MP4] = {L"SC_PANEL_mp4", L"Record MP4"},
    [DOCK] = {L"SC_PANEL_dock", L"Dock"},
    [EDIT] = {L"SC_PANEL_edit", L"Customize"},
    [HIDE] = {L"SC_PANEL_hide", L"Hide · ALT+F8"},
    [MSG_TITLE] = {L"SC_PANEL_title", L"Mirror tools"},
    [MSG_MOVE] = {L"SC_PANEL_move", L"Drag header to move"},
    [MSG_START_FAILED] = {L"SC_PANEL_startFailed", L"Could not start saving"},
    [MSG_SAVING] = {L"SC_PANEL_saving", L"Saving…"},
    [MSG_SAVE_FAILED] = {L"SC_PANEL_saveFailed", L"Save failed"},
    [MSG_GIF_SAVED] = {L"SC_PANEL_gifSaved", L"GIF saved to Videos"},
    [MSG_PNG_SAVED] = {L"SC_PANEL_pngSaved", L"PNG saved to Pictures"},
    [MSG_GIF_FAILED] = {L"SC_PANEL_gifFailed", L"GIF capture failed"},
    [MSG_MUTED] = {L"SC_PANEL_muted", L"no audio"},
    [MSG_WAIT] = {L"SC_PANEL_wait", L"Waiting for keyframe"},
    [MSG_CANCEL_MP4] = {L"SC_PANEL_cancelMp4", L"Cancel MP4"},
    [MSG_STOP_MP4] = {L"SC_PANEL_stopMp4", L"Stop MP4"},
    [MSG_SAVING_MP4] = {L"SC_PANEL_savingMp4", L"Saving MP4"},
    [MSG_STOP_GIF] = {L"SC_PANEL_stopGif", L"Stop GIF"},
    [MSG_RESUME] = {L"SC_PANEL_resume", L"Resume view"},
    [MSG_DONE] = {L"SC_PANEL_done", L"Done"},
    [MSG_RESTORE] = {L"SC_PANEL_restore", L"Restore size"},
    [MSG_HIDE_STATS] = {L"SC_PANEL_hideStats", L"Hide FPS"},
    [MSG_UNPIN] = {L"SC_PANEL_unpin", L"Unpin"},
    [MSG_CAPTURE_FAILED] = {L"SC_PANEL_captureFailed", L"Capture failed"},
    [MSG_COPIED] = {L"SC_PANEL_copied", L"Image copied"},
    [MSG_COPY_FAILED] = {L"SC_PANEL_copyFailed", L"Copy failed"},
    [MSG_MP4_FAILED] = {L"SC_PANEL_mp4Failed", L"MP4 failed"},
    [MSG_CHOOSE] = {L"SC_PANEL_choose", L"Select tools to show or hide"},
    [MSG_LAYOUT] = {L"SC_PANEL_layout", L"Layout set for this window"},
    [MSG_MP4_SAVED] = {L"SC_PANEL_mp4Saved", L"MP4 saved to Videos"},
    [MSG_CANCELLED] = {L"SC_PANEL_cancelled", L"MP4 cancelled"},
    [MSG_SKIPPED] = {L"SC_PANEL_skipped", L"skipped"},
};

static const enum sc_shortcut_action remote[] = {
    SC_SHORTCUT_ACTION_BACK, SC_SHORTCUT_ACTION_HOME, SC_SHORTCUT_ACTION_RECENT,
    SC_SHORTCUT_ACTION_ROTATE_DEVICE, SC_SHORTCUT_ACTION_VOLUME_DOWN,
    SC_SHORTCUT_ACTION_VOLUME_UP, SC_SHORTCUT_ACTION_SCREEN_OFF,
    SC_SHORTCUT_ACTION_SCREEN_ON,
};

enum {
    COL = 128, ROW = 34, GAP = 4, HEADER = 31, FOOTER = 30,
    HEADER_HIDE_ID = BUTTON_COUNT + 1,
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
    wchar_t labels[MESSAGE_COUNT][64];
    HWND owner;
    HWND panel;
    HWND header_hide;
    HWND buttons[BUTTON_COUNT];
    HFONT font;
    int dpi;
    bool editing;
    bool reflow;
    bool excluded[EDIT];
    bool stats;
    bool mini;
    int original_w;
    int original_h;
    bool dragging;
    bool floating;
    POINT offset;
    POINT grip;
    uint64_t generation;
    enum action pending;
    uint64_t last_layout;
    uint64_t stats_start;
    uint64_t last_frames;
    uint64_t last_skipped;
    wchar_t rates[96];
    const wchar_t *notice;
    uint64_t notice_end;
    struct save_job save;
    struct sc_mirror_clip *clip;
    uint64_t next_sample;
    enum sc_quick_state mp4;
    uint64_t mp4_started;
    bool mp4_audio;
};

static void
notice(struct sc_mirror_tools *tools, const wchar_t *message) {
    tools->notice = message;
    tools->notice_end = SDL_GetTicks() + NOTICE_MS;
    InvalidateRect(tools->panel, NULL, FALSE);
}

static char *
capture_path(SDL_Folder folder, const char *extension) {
    const char *dir = SDL_GetUserFolder(folder);
    if (!dir) {
        return NULL;
    }

    SYSTEMTIME time;
    GetLocalTime(&time);
    char *file;
    int len = SDL_asprintf(&file, "%sscrcpy-%04u%02u%02u-%02u%02u%02u-%03u-%lu.%s",
                           dir, time.wYear, time.wMonth, time.wDay,
                           time.wHour, time.wMinute, time.wSecond,
                           time.wMilliseconds, GetCurrentProcessId(),
                           extension);
    return len < 0 ? NULL : file;
}

// A job owns its immutable snapshot. No renderer, controller or session borrow.
static bool
save_bytes(bool gif, const void *bytes, DWORD size) {
    char *file = capture_path(gif ? SDL_FOLDER_VIDEOS : SDL_FOLDER_PICTURES,
                              gif ? "gif" : "png");
    if (!file) {
        return false;
    }
    wchar_t *path = sc_str_to_wchars(file);
    SDL_free(file);
    if (!path) {
        return false;
    }

    HANDLE handle = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_NEW,
                                FILE_ATTRIBUTE_NORMAL, NULL);
    bool ok = false;
    if (handle != INVALID_HANDLE_VALUE) {
        DWORD written;
        ok = WriteFile(handle, bytes, size, &written, NULL) && written == size;
        if (!CloseHandle(handle)) {
            ok = false;
        }
        if (!ok) {
            DeleteFileW(path);
        }
    }
    free(path);
    return ok;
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
              && save_bytes(job->clip != NULL, bytes, (DWORD) size);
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

static bool
copy_image(HWND owner, const SDL_Surface *image) {
    SIZE_T stride = image->w * 4;
    HGLOBAL data = GlobalAlloc(GMEM_MOVEABLE, sizeof(BITMAPINFOHEADER)
                                             + stride * image->h);
    if (!data) {
        return false;
    }
    BITMAPINFOHEADER *header = GlobalLock(data);
    if (!header) {
        GlobalFree(data);
        return false;
    }
    *header = (BITMAPINFOHEADER) {
        .biSize = sizeof(*header), .biWidth = image->w, .biHeight = image->h,
        .biPlanes = 1, .biBitCount = 32, .biCompression = BI_RGB,
    };

    for (int y = 0; y < image->h; ++y) {
        size_t src = (size_t) (image->h - y - 1) * image->pitch;
        memcpy((BYTE *) (header + 1) + y * stride, (BYTE *) image->pixels + src,
               stride);
    }
    GlobalUnlock(data);

    if (OpenClipboard(owner)) {
        bool copied = EmptyClipboard() && SetClipboardData(CF_DIB, data);
        CloseClipboard();
        if (copied) {
            return true;
        }
    }
    GlobalFree(data);
    return false;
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

static int
px(const struct sc_mirror_tools *tools, int units) {
    return MulDiv(units, tools->dpi, 96);
}

static void
draw_label(struct sc_mirror_tools *tools, HDC dc, RECT rect, const wchar_t *text,
           COLORREF color, COLORREF background) {
    SetDCBrushColor(dc, background);
    FillRect(dc, &rect, GetStockObject(DC_BRUSH));
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, color);
    HGDIOBJ previous = SelectObject(dc, tools->font);
    DrawTextW(dc, text, -1, &rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE
                                 | DT_END_ELLIPSIS | DT_NOPREFIX);
    SelectObject(dc, previous);
}

static void
paint(struct sc_mirror_tools *tools) {
    PAINTSTRUCT ps;
    HDC dc = BeginPaint(tools->panel, &ps);
    RECT client;
    GetClientRect(tools->panel, &client);
    COLORREF bg = RGB(26, 34, 45);
    SetDCBrushColor(dc, bg);
    FillRect(dc, &client, GetStockObject(DC_BRUSH));
    RECT header = client;
    header.bottom = px(tools, HEADER);
    header.right -= px(tools, HEADER);
    draw_label(tools, dc, header, tools->labels[MSG_TITLE], RGB(237, 241, 252), bg);

    client.top = client.bottom - px(tools, FOOTER);
    const wchar_t *info = tools->stats ? tools->rates : tools->labels[MSG_MOVE];
    COLORREF color = RGB(162, 214, 240);
    uint64_t now = SDL_GetTicks();
    wchar_t timer[64];
    if (tools->mp4 == SC_QUICK_WAITING) {
        info = tools->labels[MSG_WAIT];
    } else if (tools->mp4 == SC_QUICK_RECORDING) {
        unsigned elapsed = (unsigned) ((now - tools->mp4_started) / 1000);
        swprintf(timer, ARRAY_LEN(timer), L"MP4  %02u:%02u  %ls",
                 elapsed / 60, elapsed % 60,
                 tools->mp4_audio ? L"" : tools->labels[MSG_MUTED]);
        info = timer;
        color = RGB(255, 158, 158);
    } else if (tools->clip) {
        unsigned elapsed = (unsigned) ((now - tools->clip->times[0]) / 1000);
        swprintf(timer, ARRAY_LEN(timer), L"GIF  %us / %us   %ls",
                 elapsed, SC_CLIP_SECONDS, tools->labels[MSG_MUTED]);
        info = timer;
        color = RGB(255, 158, 158);
    } else if (now < tools->notice_end) {
        info = tools->notice;
    }
    draw_label(tools, dc, client, info, color, bg);
    EndPaint(tools->panel, &ps);
}

static LRESULT CALLBACK
panel_event(HWND window, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_NCCREATE) {
        CREATESTRUCTW *create = (CREATESTRUCTW *) lp;
        struct sc_mirror_tools *tools = create->lpCreateParams;
        tools->panel = window;
        SetWindowLongPtrW(window, GWLP_USERDATA, (LONG_PTR) tools);
    }
    struct sc_mirror_tools *tools =
        (struct sc_mirror_tools *) GetWindowLongPtrW(window, GWLP_USERDATA);
    if (!tools) {
        return DefWindowProcW(window, msg, wp, lp);
    }

    switch (msg) {
        case WM_MOUSEACTIVATE:
            return MA_NOACTIVATE;
        case WM_COMMAND: {
            unsigned index = LOWORD(wp) - 1;
            // Do not call into SDL or a controller from nested Win32 dispatch.
            if (tools->pending != BUTTON_COUNT || HIWORD(wp) != BN_CLICKED || !lp) {
                return 0;
            }
            if (LOWORD(wp) == HEADER_HIDE_ID && (HWND) lp == tools->header_hide) {
                tools->pending = HIDE;
            } else if (index < BUTTON_COUNT && (HWND) lp == tools->buttons[index]) {
                tools->pending = (enum action) index;
            }
            return 0;
        }
        case WM_LBUTTONDOWN:
            if (HIWORD(lp) < px(tools, HEADER)) {
                tools->dragging = true;
                tools->grip = (POINT) {LOWORD(lp), HIWORD(lp)};
                SetCapture(window);
            }
            return 0;
        case WM_MOUSEMOVE:
            if (tools->dragging) {
                RECT owner;
                POINT mouse;
                if (GetWindowRect(tools->owner, &owner) && GetCursorPos(&mouse)) {
                    tools->floating = true;
                    tools->offset.x = mouse.x - owner.left - tools->grip.x;
                    tools->offset.y = mouse.y - owner.top - tools->grip.y;
                    tools->last_layout = 0;
                }
            }
            return 0;
        case WM_LBUTTONUP:
            if (tools->dragging) {
                ReleaseCapture();
            }
            return 0;
        case WM_CAPTURECHANGED:
            tools->dragging = false;
            return 0;
        case WM_CLOSE:
            tools->pending = HIDE;
            return 0;
        case WM_PAINT:
            paint(tools);
            return 0;
        case WM_DRAWITEM: {
            DRAWITEMSTRUCT *item = (DRAWITEMSTRUCT *) lp;
            if (item->CtlID == HEADER_HIDE_ID) {
                bool disabled = item->itemState & ODS_DISABLED;
                bool pressed = item->itemState & ODS_SELECTED;
                draw_label(tools, item->hDC, item->rcItem, L"\u2715",
                           disabled ? RGB(119, 133, 149) : RGB(237, 241, 252),
                           pressed ? RGB(167, 47, 67) : RGB(26, 34, 45));
                return TRUE;
            }
            unsigned index = item->CtlID - 1;
            if (index >= BUTTON_COUNT) {
                break;
            }
            wchar_t label[64];
            GetWindowTextW(item->hwndItem, label, ARRAY_LEN(label));
            bool selected = item->itemState & ODS_SELECTED;
            bool muted = (item->itemState & ODS_DISABLED)
                      || (index < EDIT && tools->editing && tools->excluded[index]);
            COLORREF bg = selected ? RGB(37, 100, 145)
                        : (index == GIF && tools->clip)
                            || (index == MP4 && tools->mp4 == SC_QUICK_RECORDING)
                        ? RGB(167, 47, 67)
                        : RGB(49, 64, 81);
            draw_label(tools, item->hDC, item->rcItem, label,
                       muted ? RGB(152, 165, 176) : RGB(248, 250, 252), bg);
            return TRUE;
        }
    }
    return DefWindowProcW(window, msg, wp, lp);
}

static bool
create_panel(struct sc_mirror_tools *tools, SDL_Window *window) {
    tools->owner = SDL_GetPointerProperty(SDL_GetWindowProperties(window),
                                          SDL_PROP_WINDOW_WIN32_HWND_POINTER, NULL);
    if (!tools->owner) {
        return false;
    }

    WNDCLASSW cls = {
        .lpfnWndProc = panel_event,
        .hInstance = GetModuleHandleW(NULL),
        .hCursor = LoadCursorW(NULL, MAKEINTRESOURCEW(32512)),
        .lpszClassName = L"ScrcpySeamlessMirrorTools",
    };
    if (!RegisterClassW(&cls) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) {
        return false;
    }

    tools->pending = BUTTON_COUNT;
    tools->panel = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        cls.lpszClassName, tools->labels[MSG_TITLE], WS_POPUP | WS_CLIPCHILDREN,
        0, 0, 1, 1, tools->owner, NULL, cls.hInstance, tools);
    if (!tools->panel) {
        return false;
    }

    // Keep an accessible name on the owner-drawn cross. Its hit area is
    // separate from the draggable part of the header.
    tools->header_hide = CreateWindowExW(0, L"BUTTON", tools->labels[HIDE],
        WS_CHILD | BS_OWNERDRAW, 0, 0, 1, 1, tools->panel,
        (HMENU) (uintptr_t) HEADER_HIDE_ID, cls.hInstance, NULL);
    if (!tools->header_hide) {
        DestroyWindow(tools->panel);
        tools->panel = NULL;
        return false;
    }

    for (unsigned i = 0; i < BUTTON_COUNT; ++i) {
        tools->buttons[i] = CreateWindowExW(0, L"BUTTON", tools->labels[i],
            WS_CHILD | BS_OWNERDRAW, 0, 0, 1, 1, tools->panel,
            (HMENU) (uintptr_t) (i + 1), cls.hInstance, NULL);
        if (!tools->buttons[i]) {
            DestroyWindow(tools->panel);
            tools->panel = NULL;
            return false;
        }
    }
    return true;
}

static bool
available(const struct sc_mirror_tools *tools, const struct sc_screen *screen,
          enum action action) {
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

static const wchar_t *
button_label(const struct sc_mirror_tools *tools, const struct sc_screen *screen,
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

static void
layout(struct sc_mirror_tools *tools, struct sc_screen *screen) {
    RECT bounds;
    MONITORINFO monitor = {.cbSize = sizeof(monitor)};
    HMONITOR display = MonitorFromWindow(tools->owner, MONITOR_DEFAULTTONEAREST);
    if (!GetWindowRect(tools->owner, &bounds)
            || !GetMonitorInfoW(display, &monitor)) {
        return;
    }
    RECT work = monitor.rcWork;
    float scale = SDL_GetWindowDisplayScale(screen->window);
    int dpi = (int) (96 * (scale ? scale : 1));
    int max_h = HEADER + FOOTER + ROW * ((BUTTON_COUNT + 1) / 2);
    dpi = SDL_min(dpi, (work.bottom - work.top) * 96 / max_h);
    dpi = SDL_min(dpi, (work.right - work.left) * 96 / (COL * 2 + GAP));
    dpi = SDL_max(1, dpi);
    if (tools->dpi != dpi) {
        tools->dpi = dpi;
        tools->reflow = true;
        DeleteObject(tools->font);
        tools->font = CreateFontW(-px(tools, 13), 0, 0, 0, FW_MEDIUM,
            FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
    }

    int visible = 0;
    for (int i = 0; i < BUTTON_COUNT; ++i) {
        HWND button = tools->buttons[i];
        if (!tools->editing && i < EDIT && tools->excluded[i]) {
            if (tools->reflow) {
                ShowWindow(button, SW_HIDE);
            }
            continue;
        }
        wchar_t current[64], edit[64];
        const wchar_t *title = button_label(tools, screen, i);
        if (tools->editing && i < EDIT) {
            swprintf(edit, ARRAY_LEN(edit), L"%ls %ls",
                     tools->excluded[i] ? L"+" : L"-", tools->labels[i]);
            title = edit;
        }
        GetWindowTextW(button, current, ARRAY_LEN(current));
        if (wcscmp(title, current)) {
            SetWindowTextW(button, title);
            InvalidateRect(button, NULL, FALSE);
        }
        bool enabled = available(tools, screen, i);
        if (i == HIDE && enabled != !!IsWindowEnabled(tools->header_hide)) {
            EnableWindow(tools->header_hide, enabled);
        }
        if (enabled != !!IsWindowEnabled(button)) {
            EnableWindow(button, enabled);
        }
        if (tools->reflow) {
            bool span = i == HIDE && !(visible % 2);
            int x = GAP + COL * (visible % 2);
            int y = HEADER + ROW * (visible / 2);
            SetWindowPos(button, NULL, px(tools, x), px(tools, y),
                         px(tools, (span ? 2 : 1) * COL - GAP), px(tools, ROW - GAP),
                         SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        ++visible;
    }
    int w = px(tools, COL * 2 + GAP);
    if (tools->reflow) {
        int side = px(tools, HEADER);
        SetWindowPos(tools->header_hide, NULL, w - side, 0, side, side,
                     SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
    int h = px(tools, HEADER + FOOTER + ROW * ((visible + 1) / 2));
    int gap = px(tools, GAP);
    int x = bounds.right + gap;
    int y = bounds.top;
    if (tools->floating) {
        x = bounds.left + tools->offset.x;
        y = bounds.top + tools->offset.y;
    } else if (x + w > work.right) {
        x = bounds.left - gap - w;
    }
    x = SDL_clamp(x, work.left, work.right - w);
    y = SDL_clamp(y, work.top, work.bottom - h);
    RECT current;
    if (tools->reflow || !IsWindowVisible(tools->panel)
            || !GetWindowRect(tools->panel, &current)
            || x != current.left || y != current.top
            || w != current.right - current.left || h != current.bottom - current.top) {
        SetWindowPos(tools->panel, NULL, x, y, w, h,
                     SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InvalidateRect(tools->panel, NULL, FALSE);
        tools->reflow = false;
    }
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
    if (!available(tools, screen, action)) {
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
                bool ok = copy_image(tools->owner, image);
                SDL_DestroySurface(image);
                notice(tools, ok ? tools->labels[MSG_COPIED] : tools->labels[MSG_COPY_FAILED]);
            }
            break;
        }
        case MP4:
            if (tools->mp4 == SC_QUICK_READY) {
                char *file = capture_path(SDL_FOLDER_VIDEOS, "mp4");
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
        DestroyWindow(tools->panel);
        tools->panel = NULL;
    }
    if (tools->font) {
        DeleteObject(tools->font);
        tools->font = NULL;
    }
    tools->dpi = 0;
    tools->editing = false;
    tools->dragging = false;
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
            wchar_t *dest = (*slot)->labels[i];
            DWORD capacity = ARRAY_LEN((*slot)->labels[i]);
            DWORD n = GetEnvironmentVariableW(messages[i].name, dest, capacity);
            if (!n || n >= capacity || wcspbrk(dest, L"\r\n\t")) {
                wcscpy(dest, messages[i].fallback);
            }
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
        if (!create_panel(tools, screen->window)) {
            LOGW("Could not create mirror tools");
        }
    }
    check_job(tools, false);
    if (!tools->panel) {
        return;
    }

    bool hidden = IsIconic(tools->owner) || !IsWindowVisible(tools->owner)
               || (SDL_GetWindowFlags(screen->window) & SDL_WINDOW_FULLSCREEN);
    if (tools->pending != BUTTON_COUNT) {
        enum action action = tools->pending;
        tools->pending = BUTTON_COUNT;
        if (!hidden && !screen->tools_hidden) {
            run_action(tools, screen, action, capture);
            tools->last_layout = 0;
            InvalidateRect(tools->panel, NULL, FALSE);
        }
    }
    enum sc_quick_state state = sc_quick_record_poll(capture, &tools->mp4_audio);
    if (tools->mp4 != state) {
        tools->mp4 = state;
        tools->last_layout = 0;
        InvalidateRect(tools->panel, NULL, FALSE);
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
        if (IsWindowVisible(tools->panel)) {
            ShowWindow(tools->panel, SW_HIDE);
        }
        return;
    }
    if (tools->clip) {
        sample_clip(tools, screen, SDL_GetTicks());
    }

    uint64_t elapsed = now - tools->stats_start;
    if (elapsed >= STATS_MS) {
        unsigned fps = (screen->presented - tools->last_frames) * 1000 / elapsed;
        unsigned skipped = screen->skipped - tools->last_skipped;
        swprintf(tools->rates, ARRAY_LEN(tools->rates), L"%u FPS   %u %ls",
                 fps, skipped, tools->labels[MSG_SKIPPED]);
        tools->stats_start = now;
        tools->last_frames = screen->presented;
        tools->last_skipped = screen->skipped;
        InvalidateRect(tools->panel, NULL, FALSE);
    }
    if (now - tools->last_layout >= LAYOUT_MS) {
        layout(tools, screen);
        tools->last_layout = now;
    }
}
