#include "mirror_tools.h"

#include <winsock2.h>
#include <windows.h>
#include <assert.h>
#include <stdatomic.h>
#include <stdlib.h>

#include "mirror_clip.h"
#include "screen.h"
#include "util/log.h"
#include "util/str.h"

enum action {
    BACK, HOME, RECENTS, ROTATE, QUIETER, LOUDER, DISPLAY_OFF, DISPLAY_ON,
    FREEZE, PIN, MINI, STATS, SNAPSHOT, COPY_IMAGE, GIF, DOCK,
    EDIT, HIDE, BUTTON_COUNT,
};

static const wchar_t *const labels[BUTTON_COUNT] = {
    L"Back", L"Home", L"Recents", L"Rotate phone", L"Volume -", L"Volume +",
    L"Screen off", L"Screen on", L"Freeze view", L"Pin on top",
    L"Mini view", L"Show FPS", L"Save PNG", L"Copy image", L"GIF 15s max",
    L"Dock", L"Customize", L"Hide  MOD+F8",
};

static const enum sc_shortcut_action remote[] = {
    SC_SHORTCUT_ACTION_BACK, SC_SHORTCUT_ACTION_HOME, SC_SHORTCUT_ACTION_RECENT,
    SC_SHORTCUT_ACTION_ROTATE_DEVICE, SC_SHORTCUT_ACTION_VOLUME_DOWN,
    SC_SHORTCUT_ACTION_VOLUME_UP, SC_SHORTCUT_ACTION_SCREEN_OFF,
    SC_SHORTCUT_ACTION_SCREEN_ON,
};

enum {
    COL = 106, ROW = 34, GAP = 4, HEADER = 31, FOOTER = 30,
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
    HWND owner;
    HWND panel;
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
    wchar_t rates[64];
    const wchar_t *notice;
    uint64_t notice_end;
    struct save_job save;
    struct sc_mirror_clip *clip;
    uint64_t next_sample;
};

static void
notice(struct sc_mirror_tools *tools, const wchar_t *message) {
    tools->notice = message;
    tools->notice_end = SDL_GetTicks() + NOTICE_MS;
    InvalidateRect(tools->panel, NULL, FALSE);
}

// A job owns its immutable snapshot. No renderer, controller or session borrow.
static bool
save_bytes(bool gif, const void *bytes, DWORD size) {
    const char *dir = SDL_GetUserFolder(gif ? SDL_FOLDER_VIDEOS : SDL_FOLDER_PICTURES);
    if (!dir) {
        return false;
    }

    SYSTEMTIME time;
    GetLocalTime(&time);
    char *file;
    int len = SDL_asprintf(&file, "%sscrcpy-%04u%02u%02u-%02u%02u%02u-%03u-%lu.%s",
                           dir, time.wYear, time.wMonth, time.wDay,
                           time.wHour, time.wMinute, time.wSecond,
                           time.wMilliseconds, GetCurrentProcessId(),
                           gif ? "gif" : "png");
    if (len < 0) {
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
        notice(tools, L"Could not start saving");
        return;
    }
    job->started = true;
    notice(tools, L"Saving...");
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
        notice(tools, !result ? L"Save failed"
                              : job->clip ? L"GIF saved to Videos"
                                          : L"PNG saved to Pictures");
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
        notice(tools, L"GIF capture failed");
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
    draw_label(tools, dc, header, L"::  Mirror tools  ::", RGB(237, 241, 252), bg);

    client.top = client.bottom - px(tools, FOOTER);
    const wchar_t *info = tools->stats ? tools->rates : L"Drag header to move";
    COLORREF color = RGB(162, 214, 240);
    uint64_t now = SDL_GetTicks();
    wchar_t timer[48];
    if (tools->clip) {
        unsigned elapsed = (unsigned) ((now - tools->clip->times[0]) / 1000);
        swprintf(timer, ARRAY_LEN(timer), L"GIF  %us / %us   (no audio)",
                 elapsed, SC_CLIP_SECONDS);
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
            if (index < BUTTON_COUNT && tools->pending == BUTTON_COUNT
                    && HIWORD(wp) == BN_CLICKED && lp
                    && (HWND) lp == tools->buttons[index]) {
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
                        : index == GIF && tools->clip ? RGB(167, 47, 67)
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
        cls.lpszClassName, L"Mirror tools", WS_POPUP | WS_CLIPCHILDREN,
        0, 0, 1, 1, tools->owner, NULL, cls.hInstance, tools);
    if (!tools->panel) {
        return false;
    }

    for (unsigned i = 0; i < BUTTON_COUNT; ++i) {
        tools->buttons[i] = CreateWindowExW(0, L"BUTTON", labels[i],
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
    if (action == HIDE) {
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
        case GIF: return tools->clip ? L"Stop GIF" : labels[action];
        case FREEZE: return screen->paused ? L"Resume view" : labels[action];
        case EDIT: return tools->editing ? L"Done" : labels[action];
        case MINI: return tools->mini ? L"Restore size" : labels[action];
        case STATS: return tools->stats ? L"Hide FPS" : labels[action];
        case PIN:
            return SDL_GetWindowFlags(screen->window) & SDL_WINDOW_ALWAYS_ON_TOP
                 ? L"Unpin" : labels[action];
        default: return labels[action];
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
    int max_h = HEADER + FOOTER + ROW * (BUTTON_COUNT / 2);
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
                     tools->excluded[i] ? L"+" : L"-", labels[i]);
            title = edit;
        }
        GetWindowTextW(button, current, ARRAY_LEN(current));
        if (wcscmp(title, current)) {
            SetWindowTextW(button, title);
            InvalidateRect(button, NULL, FALSE);
        }
        bool enabled = available(tools, screen, i);
        if (enabled != !!IsWindowEnabled(button)) {
            EnableWindow(button, enabled);
        }
        if (tools->reflow) {
            int x = GAP + COL * (visible % 2);
            int y = HEADER + ROW * (visible / 2);
            SetWindowPos(button, NULL, px(tools, x), px(tools, y),
                         px(tools, COL - GAP), px(tools, ROW - GAP),
                         SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        ++visible;
    }
    int w = px(tools, COL * 2 + GAP);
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
           enum action action) {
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
                notice(tools, L"Capture failed");
            } else if (action == SNAPSHOT) {
                save_capture(tools, image, NULL);
            } else {
                bool ok = copy_image(tools->owner, image);
                SDL_DestroySurface(image);
                notice(tools, ok ? L"Image copied" : L"Copy failed");
            }
            break;
        }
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
            notice(tools, tools->editing ? L"Select tools to show or hide"
                                          : L"Layout set for this window");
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
sc_mirror_tools_poll(struct sc_mirror_tools **slot, struct sc_screen *screen) {
    if (!screen->video || !screen->window_shown || screen->reconnecting
            || !sc_input_manager_is_ready(&screen->im)) {
        return;
    }
    if (!*slot) {
        *slot = calloc(1, sizeof(**slot));
        if (!*slot) {
            return;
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
            run_action(tools, screen, action);
            tools->last_layout = 0;
            InvalidateRect(tools->panel, NULL, FALSE);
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
        swprintf(tools->rates, ARRAY_LEN(tools->rates), L"%u FPS   %u skipped",
                 fps, skipped);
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
