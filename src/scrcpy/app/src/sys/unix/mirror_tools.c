#include "mirror_panel.h"

#include <errno.h>
#include <fcntl.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>
#include <cairo-xcb.h>
#include <pango/pangocairo.h>
#include <xcb/xcb.h>

// A separate connection keeps panel input and WM_DELETE_WINDOW out of the
// mirror's SDL event stream. Disconnect discards any pending old button events.
struct sc_mirror_panel {
    xcb_connection_t *connection;
    xcb_window_t window;
    xcb_atom_t protocols;
    xcb_atom_t close;
    cairo_surface_t *surface;
    struct sc_tools_layout layout;
    SDL_Point grip;
    SDL_Point origin;
    bool dragging;
    bool mapped;
    enum action pressed;
    const char *labels[BUTTON_COUNT];
    bool enabled[BUTTON_COUNT];
};

char *
sc_panel_capture_path(SDL_Folder folder, const char *extension) {
    const char *dir = SDL_GetUserFolder(folder);
    char *fallback = NULL;
    if (!dir) {
        const char *home = SDL_GetUserFolder(SDL_FOLDER_HOME);
        const char *name = folder == SDL_FOLDER_VIDEOS ? "Videos" : "Pictures";
        if (!home || SDL_asprintf(&fallback, "%s%s/", home, name) < 0) {
            return NULL;
        }
        dir = fallback;
    }

    char *file = NULL;
    SDL_Time now;
    SDL_DateTime date;
    if (*dir == '/' && (!mkdir(dir, 0700) || errno == EEXIST)
            && SDL_GetCurrentTime(&now) && SDL_TimeToDateTime(now, &date, true)) {
        SDL_asprintf(&file, "%sscrcpy-%04d%02d%02d-%02d%02d%02d-%03d-%ld.%s",
                     dir, date.year, date.month, date.day, date.hour, date.minute,
                     date.second, date.nanosecond / 1000000, (long) getpid(), extension);
    }
    SDL_free(fallback);
    return file;
}

bool
sc_panel_save_bytes(bool gif, const void *bytes, uint32_t size) {
    char *path = sc_panel_capture_path(gif ? SDL_FOLDER_VIDEOS : SDL_FOLDER_PICTURES,
                                       gif ? "gif" : "png");
    if (!path) {
        return false;
    }

    int fd = open(path, O_WRONLY | O_CLOEXEC | O_CREAT | O_EXCL, 0600);
    if (fd < 0) {
        SDL_free(path);
        return false;
    }

    const uint8_t *next = bytes;
    while (size) {
        ssize_t written = write(fd, next, size);
        if (written < 0 && errno == EINTR) {
            continue;
        }
        if (written <= 0) {
            break;
        }
        next += written;
        size -= written;
    }

    bool ok = !close(fd) && !size;
    if (!ok) {
        unlink(path);
    }
    SDL_free(path);
    return ok;
}

static const void *SDLCALL
provide_png(void *userdata, const char *type, size_t *size) {
    SDL_IOStream *file = userdata;
    Sint64 length = SDL_GetIOSize(file);
    if (strcmp(type, "image/png") || length <= 0) {
        return NULL;
    }
    *size = (size_t) length;
    return SDL_GetPointerProperty(SDL_GetIOProperties(file),
                                  SDL_PROP_IOSTREAM_DYNAMIC_MEMORY_POINTER, NULL);
}

static void SDLCALL
release_png(void *userdata) {
    SDL_CloseIO(userdata);
}

bool
sc_panel_copy_image(struct sc_mirror_panel *panel, SDL_Surface *image) {
    (void) panel;
    SDL_IOStream *file = SDL_IOFromDynamicMem();
    if (!file) {
        return false;
    }
    if (!SDL_SavePNG_IO(image, file, false)) {
        SDL_CloseIO(file);
        return false;
    }

    // SDL takes the callbacks before publishing the offer. The immutable
    // stream can outlive the panel without retaining the screen or the app.
    static const char *types[] = {"image/png"};
    return SDL_SetClipboardData(provide_png, release_png, file, types, 1);
}

static xcb_atom_t
atom(xcb_connection_t *c, const char *name) {
    xcb_intern_atom_cookie_t cookie = xcb_intern_atom(c, false, strlen(name), name);
    xcb_intern_atom_reply_t *reply = xcb_intern_atom_reply(c, cookie, NULL);
    if (!reply) {
        return XCB_NONE;
    }
    xcb_atom_t value = reply->atom;
    free(reply);
    return value;
}

static xcb_visualtype_t *
root_visual(xcb_screen_t *screen) {
    xcb_depth_iterator_t depth = xcb_screen_allowed_depths_iterator(screen);
    for (; depth.rem; xcb_depth_next(&depth)) {
        xcb_visualtype_iterator_t visual = xcb_depth_visuals_iterator(depth.data);
        for (; visual.rem; xcb_visualtype_next(&visual)) {
            if (visual.data->visual_id == screen->root_visual) {
                return visual.data;
            }
        }
    }
    return NULL;
}

static void
window_hints(struct sc_mirror_panel *panel, xcb_window_t owner, const char *title) {
    xcb_connection_t *c = panel->connection;
    xcb_window_t window = panel->window;
    uint32_t pid = getpid();
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, owner,
                        atom(c, "_SCRCPY_SEAMLESS_MIRROR"), XCB_ATOM_CARDINAL,
                        32, 1, &pid);

    panel->protocols = atom(c, "WM_PROTOCOLS");
    panel->close = atom(c, "WM_DELETE_WINDOW");
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, panel->protocols,
                        XCB_ATOM_ATOM, 32, 1, &panel->close);
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, XCB_ATOM_WM_TRANSIENT_FOR,
                        XCB_ATOM_WINDOW, 32, 1, &owner);
    const char cls[] = "scrcpy-seamless-tools\0ScrcpySeamlessTools";
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, XCB_ATOM_WM_CLASS,
                        XCB_ATOM_STRING, 8, sizeof(cls), cls);
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, atom(c, "_NET_WM_NAME"),
                        atom(c, "UTF8_STRING"), 8, strlen(title), title);
    xcb_atom_t type = atom(c, "_NET_WM_WINDOW_TYPE_UTILITY");
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, atom(c, "_NET_WM_WINDOW_TYPE"),
                        XCB_ATOM_ATOM, 32, 1, &type);
    xcb_atom_t states[] = {
        atom(c, "_NET_WM_STATE_SKIP_TASKBAR"), atom(c, "_NET_WM_STATE_SKIP_PAGER"),
    };
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, atom(c, "_NET_WM_STATE"),
                        XCB_ATOM_ATOM, 32, ARRAY_LEN(states), states);

    // ICCCM InputHint=false and EWMH user time 0 keep focus on the mirror.
    uint32_t hints[9] = {1, 0};
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, XCB_ATOM_WM_HINTS,
                        XCB_ATOM_WM_HINTS, 32, ARRAY_LEN(hints), hints);
    uint32_t time = 0;
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, atom(c, "_NET_WM_USER_TIME"),
                        XCB_ATOM_CARDINAL, 32, 1, &time);
    xcb_atom_t motif = atom(c, "_MOTIF_WM_HINTS");
    uint32_t decorations[] = {2, 0, 0, 0, 0};
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, window, motif, motif,
                        32, ARRAY_LEN(decorations), decorations);
}

void
sc_panel_destroy(struct sc_mirror_panel *panel) {
    if (panel->surface) {
        // Release Cairo's connection-specific font and drawable caches before
        // xcb_disconnect. A later generation may reuse the connection address.
        cairo_device_t *device = cairo_surface_get_device(panel->surface);
        if (device) {
            cairo_device_finish(device);
        }
        cairo_surface_destroy(panel->surface);
    }
    if (panel->connection) {
        xcb_disconnect(panel->connection);
    }
    free(panel);
}

bool
sc_panel_create(struct sc_mirror_tools *tools, SDL_Window *window) {
    SDL_PropertiesID props = SDL_GetWindowProperties(window);
    xcb_window_t owner = SDL_GetNumberProperty(props, SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0);
    if (!owner) {
        return false;
    }

    struct sc_mirror_panel *panel = calloc(1, sizeof(*panel));
    if (!panel) {
        return false;
    }
    int screen_index;
    xcb_connection_t *c = xcb_connect(NULL, &screen_index);
    panel->connection = c;
    if (!c || xcb_connection_has_error(c)) {
        goto fail;
    }
    xcb_screen_iterator_t iter = xcb_setup_roots_iterator(xcb_get_setup(c));
    while (iter.rem && screen_index-- > 0) {
        xcb_screen_next(&iter);
    }
    if (!iter.rem) {
        goto fail;
    }

    xcb_screen_t *screen = iter.data;
    xcb_visualtype_t *visual = root_visual(screen);
    if (!visual) {
        goto fail;
    }
    panel->window = xcb_generate_id(c);
    panel->pressed = BUTTON_COUNT;
    const uint32_t events = XCB_EVENT_MASK_EXPOSURE | XCB_EVENT_MASK_BUTTON_PRESS
                          | XCB_EVENT_MASK_BUTTON_RELEASE | XCB_EVENT_MASK_BUTTON_1_MOTION;
    xcb_void_cookie_t create = xcb_create_window_checked(c, screen->root_depth,
        panel->window, screen->root, 0, 0, 1, 1, 0, XCB_WINDOW_CLASS_INPUT_OUTPUT,
        screen->root_visual, XCB_CW_EVENT_MASK, &events);
    xcb_generic_error_t *error = xcb_request_check(c, create);
    if (error) {
        free(error);
        goto fail;
    }

    panel->surface = cairo_xcb_surface_create(c, panel->window, visual, 1, 1);
    if (cairo_surface_status(panel->surface) != CAIRO_STATUS_SUCCESS) {
        goto fail;
    }
    window_hints(panel, owner, tools->labels[MSG_TITLE]);
    xcb_flush(c);
    tools->panel = panel;
    return true;

fail:
    sc_panel_destroy(panel);
    return false;
}

void
sc_panel_hide(struct sc_mirror_panel *panel) {
    if (panel->mapped) {
        xcb_unmap_window(panel->connection, panel->window);
        xcb_flush(panel->connection);
        panel->mapped = false;
        panel->dragging = false;
        panel->pressed = BUTTON_COUNT;
    }
}

static enum action
hit_test(struct sc_mirror_panel *panel, int x, int y) {
    SDL_Point mouse = {x, y};
    if (SDL_PointInRect(&mouse, &panel->layout.cross)) {
        return HIDE;
    }
    for (int i = 0; i < BUTTON_COUNT; ++i) {
        if (SDL_PointInRect(&mouse, &panel->layout.buttons[i])) {
            return i;
        }
    }
    return BUTTON_COUNT;
}

static void
button_event(struct sc_mirror_tools *tools, xcb_button_press_event_t *event) {
    struct sc_mirror_panel *panel = tools->panel;
    if (event->detail != XCB_BUTTON_INDEX_1 || !panel->mapped) {
        return;
    }
    enum action key = hit_test(panel, event->event_x, event->event_y);
    if ((event->response_type & 0x7f) == XCB_BUTTON_PRESS) {
        if (event->event_y < panel->layout.cross.h && key != HIDE) {
            panel->dragging = true;
            panel->grip = (SDL_Point) {event->event_x, event->event_y};
        }
        panel->pressed = key != BUTTON_COUNT && panel->enabled[key] ? key : BUTTON_COUNT;
    } else {
        if (panel->pressed == key) {
            tools->pending = key;
        }
        panel->dragging = false;
        panel->pressed = BUTTON_COUNT;
    }
    tools->dirty = true;
}

bool
sc_panel_events(struct sc_mirror_tools *tools) {
    struct sc_mirror_panel *panel = tools->panel;
    // Keep an event flood from delaying app Stop or generation revocation.
    enum { EVENTS_PER_POLL = 32 };
    for (int i = 0; i < EVENTS_PER_POLL && tools->pending == BUTTON_COUNT; ++i) {
        xcb_generic_event_t *event = xcb_poll_for_event(panel->connection);
        if (!event) {
            break;
        }
        switch (event->response_type & 0x7f) {
            case XCB_EXPOSE:
                tools->dirty = true;
                break;
            case XCB_BUTTON_PRESS:
            case XCB_BUTTON_RELEASE:
                button_event(tools, (xcb_button_press_event_t *) event);
                break;
            case XCB_MOTION_NOTIFY:
                if (panel->dragging) {
                    xcb_motion_notify_event_t *motion = (xcb_motion_notify_event_t *) event;
                    tools->floating = true;
                    tools->offset.x = motion->root_x - panel->origin.x - panel->grip.x;
                    tools->offset.y = motion->root_y - panel->origin.y - panel->grip.y;
                    tools->dirty = true;
                }
                break;
            case XCB_CLIENT_MESSAGE: {
                xcb_client_message_event_t *msg = (xcb_client_message_event_t *) event;
                if (msg->window == panel->window && msg->type == panel->protocols
                        && msg->format == 32 && msg->data.data32[0] == panel->close) {
                    tools->pending = HIDE;
                }
                break;
            }
        }
        free(event);
    }
    return !xcb_connection_has_error(panel->connection);
}

static int
px(const struct sc_mirror_panel *panel, int units) {
    return sc_tools_px(panel->layout.dpi, units);
}

static void
color(cairo_t *cr, uint32_t rgb) {
    cairo_set_source_rgb(cr, ((rgb >> 16) & 255) / 255.0,
                            ((rgb >> 8) & 255) / 255.0,
                            (rgb & 255) / 255.0);
}

static void
draw_label(cairo_t *cr, PangoLayout *layout, SDL_Rect rect,
           const char *text, uint32_t rgb) {
    pango_layout_set_width(layout, SDL_max(0, rect.w - 6) * PANGO_SCALE);
    pango_layout_set_text(layout, text, -1);
    int h;
    pango_layout_get_pixel_size(layout, NULL, &h);
    color(cr, rgb);
    cairo_move_to(cr, rect.x + 3, rect.y + (rect.h - h) / 2);
    pango_cairo_show_layout(cr, layout);
}

static void
paint(struct sc_mirror_tools *tools) {
    struct sc_mirror_panel *panel = tools->panel;
    cairo_t *cr = cairo_create(panel->surface);
    cairo_push_group(cr);
    color(cr, 0x1a222d);
    cairo_paint(cr);

    PangoLayout *layout = pango_cairo_create_layout(cr);
    PangoFontDescription *font = pango_font_description_from_string("Sans Medium");
    pango_font_description_set_absolute_size(font, px(panel, 13) * PANGO_SCALE);
    pango_layout_set_font_description(layout, font);
    pango_font_description_free(font);
    pango_layout_set_ellipsize(layout, PANGO_ELLIPSIZE_END);
    pango_layout_set_alignment(layout, PANGO_ALIGN_CENTER);
    pango_layout_set_single_paragraph_mode(layout, true);

    SDL_Rect header = {0, 0, panel->layout.cross.x, panel->layout.cross.h};
    draw_label(cr, layout, header, tools->labels[MSG_TITLE], 0xedf1fc);
    draw_label(cr, layout, panel->layout.cross, "✕", panel->enabled[HIDE] ? 0xedf1fc : 0x778595);

    for (unsigned i = 0; i < BUTTON_COUNT; ++i) {
        SDL_Rect rect = panel->layout.buttons[i];
        if (!rect.w) {
            continue;
        }
        bool recording = (i == GIF && tools->clip)
                      || (i == MP4 && tools->mp4 == SC_QUICK_RECORDING);
        uint32_t bg = panel->pressed == i ? 0x256491 : recording ? 0xa72f43 : 0x314051;
        color(cr, bg);
        cairo_rectangle(cr, rect.x, rect.y, rect.w, rect.h);
        cairo_fill(cr);
        bool edit = tools->editing && i < EDIT;
        bool muted = !panel->enabled[i] || (edit && tools->excluded[i]);
        char label[260];
        if (edit) {
            SDL_snprintf(label, sizeof(label), "%c %s", tools->excluded[i] ? '+' : '-',
                         tools->labels[i]);
        }
        draw_label(cr, layout, rect, edit ? label : panel->labels[i],
                   muted ? 0x98a5b0 : 0xf8fafc);
    }

    char timer[320];
    bool alert;
    const char *info = sc_tools_status(tools, timer, sizeof(timer), &alert);
    int footer_h = px(panel, FOOTER);
    SDL_Rect footer = {0, panel->layout.bounds.h - footer_h, panel->layout.bounds.w, footer_h};
    draw_label(cr, layout, footer, info, alert ? 0xff9e9e : 0xa2d6f0);
    g_object_unref(layout);
    cairo_pop_group_to_source(cr);
    cairo_paint(cr);
    cairo_destroy(cr);
    cairo_surface_flush(panel->surface);
}

static void
update_buttons(struct sc_mirror_tools *tools, struct sc_screen *screen) {
    struct sc_mirror_panel *panel = tools->panel;
    for (int i = 0; i < BUTTON_COUNT; ++i) {
        if (!panel->layout.buttons[i].w) {
            continue;
        }
        const char *title = sc_tools_label(tools, screen, i);
        bool enabled = sc_tools_available(tools, screen, i);
        if (panel->labels[i] != title || panel->enabled[i] != enabled) {
            panel->labels[i] = title;
            panel->enabled[i] = enabled;
            tools->dirty = true;
        }
    }
}

static void
position_panel(struct sc_mirror_panel *panel, SDL_Rect bounds) {
    xcb_connection_t *c = panel->connection;
    // Fixed-size utility with an explicit initial position (ICCCM WM_SIZE_HINTS).
    uint32_t hints[18] = {
        (1 << 2) | (1 << 4) | (1 << 5), bounds.x, bounds.y, bounds.w, bounds.h,
        bounds.w, bounds.h, bounds.w, bounds.h,
    };
    xcb_change_property(c, XCB_PROP_MODE_REPLACE, panel->window,
                        XCB_ATOM_WM_NORMAL_HINTS, XCB_ATOM_WM_SIZE_HINTS,
                        32, ARRAY_LEN(hints), hints);
    uint32_t values[] = {bounds.x, bounds.y, bounds.w, bounds.h};
    xcb_configure_window(c, panel->window, XCB_CONFIG_WINDOW_X | XCB_CONFIG_WINDOW_Y
                         | XCB_CONFIG_WINDOW_WIDTH | XCB_CONFIG_WINDOW_HEIGHT, values);
    if (!panel->mapped) {
        xcb_map_window(c, panel->window);
        panel->mapped = true;
    }
    if (panel->layout.bounds.w != bounds.w || panel->layout.bounds.h != bounds.h) {
        cairo_xcb_surface_set_size(panel->surface, bounds.w, bounds.h);
    }
}

void
sc_panel_layout(struct sc_mirror_tools *tools, struct sc_screen *screen) {
    struct sc_mirror_panel *panel = tools->panel;
    SDL_Window *window = screen->window;
    SDL_Rect work, owner;
    if (!SDL_GetWindowPosition(window, &owner.x, &owner.y)
            || !SDL_GetWindowSize(window, &owner.w, &owner.h)
            || !SDL_GetDisplayUsableBounds(SDL_GetDisplayForWindow(window), &work)) {
        return;
    }
    int top, left, bottom, right;
    if (SDL_GetWindowBordersSize(window, &top, &left, &bottom, &right)) {
        owner.x -= left;
        owner.y -= top;
        owner.w += left + right;
    }
    panel->origin = (SDL_Point) {owner.x, owner.y};
    struct sc_tools_layout layout;
    sc_tools_compute_layout(tools, window, owner, work, &layout);
    if (!panel->mapped || !SDL_RectsEqual(&layout.bounds, &panel->layout.bounds)) {
        position_panel(panel, layout.bounds);
        tools->dirty = true;
    }
    panel->layout = layout;
    update_buttons(tools, screen);
    if (tools->dirty) {
        paint(tools);
        xcb_flush(panel->connection);
    }
}
