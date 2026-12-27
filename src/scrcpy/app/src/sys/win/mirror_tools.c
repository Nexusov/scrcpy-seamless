#include <winsock2.h>
#include <windows.h>
#include <stdlib.h>

#include "mirror_panel.h"
#include "util/str.h"

enum { HEADER_HIDE_ID = BUTTON_COUNT + 1 };

struct sc_mirror_panel {
    HWND owner;
    HWND window;
    HWND header_hide;
    HWND buttons[BUTTON_COUNT];
    HFONT font;
    int dpi;
    bool dragging;
    POINT grip;
};

char *
sc_panel_capture_path(SDL_Folder folder, const char *extension) {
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
bool
sc_panel_save_bytes(bool gif, const void *bytes, uint32_t size) {
    char *file = sc_panel_capture_path(gif ? SDL_FOLDER_VIDEOS : SDL_FOLDER_PICTURES,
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

bool
sc_panel_copy_image(struct sc_mirror_panel *panel, SDL_Surface *image) {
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

    if (OpenClipboard(panel->owner)) {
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
wide(wchar_t *dest, int capacity, const char *label) {
    if (!MultiByteToWideChar(CP_UTF8, 0, label, -1, dest, capacity)) {
        *dest = 0;
    }
}

static int
px(const struct sc_mirror_tools *tools, int units) {
    return sc_tools_px(tools->panel->dpi, units);
}

static void
draw_label(struct sc_mirror_tools *tools, HDC dc, RECT rect, const wchar_t *text,
           COLORREF color, COLORREF background) {
    SetDCBrushColor(dc, background);
    FillRect(dc, &rect, GetStockObject(DC_BRUSH));
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, color);
    HGDIOBJ previous = SelectObject(dc, tools->panel->font);
    DrawTextW(dc, text, -1, &rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE
                                 | DT_END_ELLIPSIS | DT_NOPREFIX);
    SelectObject(dc, previous);
}

static void
paint(struct sc_mirror_tools *tools) {
    PAINTSTRUCT ps;
    HDC dc = BeginPaint(tools->panel->window, &ps);
    RECT client;
    GetClientRect(tools->panel->window, &client);
    COLORREF bg = RGB(26, 34, 45);
    SetDCBrushColor(dc, bg);
    FillRect(dc, &client, GetStockObject(DC_BRUSH));
    RECT header = client;
    header.bottom = px(tools, HEADER);
    header.right -= px(tools, HEADER);
    wchar_t text[320];
    wide(text, ARRAY_LEN(text), tools->labels[MSG_TITLE]);
    draw_label(tools, dc, header, text, RGB(237, 241, 252), bg);

    client.top = client.bottom - px(tools, FOOTER);
    char timer[320];
    bool alert;
    const char *info = sc_tools_status(tools, timer, sizeof(timer), &alert);
    wide(text, ARRAY_LEN(text), info);
    COLORREF color = alert ? RGB(255, 158, 158) : RGB(162, 214, 240);
    draw_label(tools, dc, client, text, color, bg);
    EndPaint(tools->panel->window, &ps);
}

static LRESULT CALLBACK
panel_event(HWND window, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_NCCREATE) {
        CREATESTRUCTW *create = (CREATESTRUCTW *) lp;
        struct sc_mirror_tools *tools = create->lpCreateParams;
        tools->panel->window = window;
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
            if (LOWORD(wp) == HEADER_HIDE_ID && (HWND) lp == tools->panel->header_hide) {
                tools->pending = HIDE;
            } else if (index < BUTTON_COUNT && (HWND) lp == tools->panel->buttons[index]) {
                tools->pending = (enum action) index;
            }
            return 0;
        }
        case WM_LBUTTONDOWN:
            if (HIWORD(lp) < px(tools, HEADER)) {
                tools->panel->dragging = true;
                tools->panel->grip = (POINT) {LOWORD(lp), HIWORD(lp)};
                SetCapture(window);
            }
            return 0;
        case WM_MOUSEMOVE:
            if (tools->panel->dragging) {
                RECT owner;
                POINT mouse;
                if (GetWindowRect(tools->panel->owner, &owner) && GetCursorPos(&mouse)) {
                    tools->floating = true;
                    tools->offset.x = mouse.x - owner.left - tools->panel->grip.x;
                    tools->offset.y = mouse.y - owner.top - tools->panel->grip.y;
                    tools->dirty = true;
                }
            }
            return 0;
        case WM_LBUTTONUP:
            if (tools->panel->dragging) {
                ReleaseCapture();
            }
            return 0;
        case WM_CAPTURECHANGED:
            tools->panel->dragging = false;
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
            wchar_t label[260];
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
create_window(struct sc_mirror_tools *tools, SDL_Window *window) {
    tools->panel->owner = SDL_GetPointerProperty(SDL_GetWindowProperties(window),
                                          SDL_PROP_WINDOW_WIN32_HWND_POINTER, NULL);
    if (!tools->panel->owner) {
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

    wchar_t text[256];
    wide(text, ARRAY_LEN(text), tools->labels[MSG_TITLE]);
    tools->panel->window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        cls.lpszClassName, text, WS_POPUP | WS_CLIPCHILDREN,
        0, 0, 1, 1, tools->panel->owner, NULL, cls.hInstance, tools);
    if (!tools->panel->window) {
        return false;
    }

    // Keep an accessible name on the owner-drawn cross. Its hit area is
    // separate from the draggable part of the header.
    wide(text, ARRAY_LEN(text), tools->labels[HIDE]);
    tools->panel->header_hide = CreateWindowExW(0, L"BUTTON", text,
        WS_CHILD | BS_OWNERDRAW, 0, 0, 1, 1, tools->panel->window,
        (HMENU) (uintptr_t) HEADER_HIDE_ID, cls.hInstance, NULL);
    if (!tools->panel->header_hide) {
        DestroyWindow(tools->panel->window);
        tools->panel->window = NULL;
        return false;
    }

    for (unsigned i = 0; i < BUTTON_COUNT; ++i) {
        wide(text, ARRAY_LEN(text), tools->labels[i]);
        tools->panel->buttons[i] = CreateWindowExW(0, L"BUTTON", text,
            WS_CHILD | BS_OWNERDRAW, 0, 0, 1, 1, tools->panel->window,
            (HMENU) (uintptr_t) (i + 1), cls.hInstance, NULL);
        if (!tools->panel->buttons[i]) {
            DestroyWindow(tools->panel->window);
            tools->panel->window = NULL;
            return false;
        }
    }
    return true;
}

bool
sc_panel_create(struct sc_mirror_tools *tools, SDL_Window *window) {
    tools->panel = calloc(1, sizeof(*tools->panel));
    if (!tools->panel) {
        return false;
    }

    if (!create_window(tools, window)) {
        free(tools->panel);
        tools->panel = NULL;
        return false;
    }
    return true;
}

void
sc_panel_destroy(struct sc_mirror_panel *panel) {
    DestroyWindow(panel->window);
    if (panel->font) {
        DeleteObject(panel->font);
    }
    free(panel);
}

bool
sc_panel_events(struct sc_mirror_tools *tools) {
    // SDL already dispatched Win32 callbacks while polling its own window.
    HWND owner = tools->panel->owner;
    return !IsIconic(owner) && IsWindowVisible(owner);
}

void
sc_panel_hide(struct sc_mirror_panel *panel) {
    if (IsWindowVisible(panel->window)) {
        ShowWindow(panel->window, SW_HIDE);
    }
}

void
sc_panel_layout(struct sc_mirror_tools *tools, struct sc_screen *screen) {
    struct sc_mirror_panel *panel = tools->panel;
    RECT bounds;
    MONITORINFO monitor = {.cbSize = sizeof(monitor)};
    HMONITOR display = MonitorFromWindow(panel->owner, MONITOR_DEFAULTTONEAREST);
    if (!GetWindowRect(panel->owner, &bounds)
            || !GetMonitorInfoW(display, &monitor)) {
        return;
    }
    RECT area = monitor.rcWork;
    SDL_Rect work = {area.left, area.top, area.right - area.left, area.bottom - area.top};
    SDL_Rect owner = {bounds.left, bounds.top,
                      bounds.right - bounds.left, bounds.bottom - bounds.top};
    struct sc_tools_layout layout;
    sc_tools_compute_layout(tools, screen->window, owner, work, &layout);
    int dpi = layout.dpi;
    if (panel->dpi != dpi) {
        panel->dpi = dpi;
        tools->reflow = true;
        DeleteObject(panel->font);
        panel->font = CreateFontW(-px(tools, 13), 0, 0, 0, FW_MEDIUM,
            FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
            CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY, DEFAULT_PITCH, L"Segoe UI");
    }

    for (int i = 0; i < BUTTON_COUNT; ++i) {
        HWND button = panel->buttons[i];
        SDL_Rect rect = layout.buttons[i];
        if (!rect.w) {
            if (tools->reflow) {
                ShowWindow(button, SW_HIDE);
            }
            continue;
        }
        wchar_t current[260], title[260];
        if (tools->editing && i < EDIT) {
            title[0] = tools->excluded[i] ? L'+' : L'-';
            title[1] = L' ';
            wide(title + 2, ARRAY_LEN(title) - 2, tools->labels[i]);
        } else {
            wide(title, ARRAY_LEN(title), sc_tools_label(tools, screen, i));
        }
        GetWindowTextW(button, current, ARRAY_LEN(current));
        if (wcscmp(title, current)) {
            SetWindowTextW(button, title);
            InvalidateRect(button, NULL, FALSE);
        }
        bool enabled = sc_tools_available(tools, screen, i);
        if (i == HIDE && enabled != !!IsWindowEnabled(panel->header_hide)) {
            EnableWindow(panel->header_hide, enabled);
        }
        if (enabled != !!IsWindowEnabled(button)) {
            EnableWindow(button, enabled);
        }
        if (tools->reflow) {
            SetWindowPos(button, NULL, rect.x, rect.y, rect.w, rect.h,
                         SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }
    if (tools->reflow) {
        SDL_Rect cross = layout.cross;
        SetWindowPos(panel->header_hide, NULL, cross.x, cross.y, cross.w, cross.h,
                     SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
    SDL_Rect rect = layout.bounds;
    RECT current;
    if (tools->reflow || !IsWindowVisible(panel->window)
            || !GetWindowRect(panel->window, &current)
            || rect.x != current.left || rect.y != current.top
            || rect.w != current.right - current.left
            || rect.h != current.bottom - current.top) {
        SetWindowPos(panel->window, NULL, rect.x, rect.y, rect.w, rect.h,
                     SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        tools->dirty = true;
    }
    if (tools->dirty) {
        InvalidateRect(panel->window, NULL, FALSE);
    }
}
