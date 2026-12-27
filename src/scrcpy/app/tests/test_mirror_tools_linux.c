#include "mirror_panel.h"

#include <assert.h>
#include <glob.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>
#include <xcb/xcb.h>

// Xvfb owns this isolated display. Replace only the phone and frame source.
static unsigned taps;
static uint64_t tapped_generation;
static enum sc_shortcut_action tapped_action;
static SDL_ClipboardDataCallback get_png;
static SDL_ClipboardCleanupCallback drop_png;
static void *png_state;

bool __wrap_SDL_SetClipboardData(SDL_ClipboardDataCallback callback,
                                SDL_ClipboardCleanupCallback cleanup,
                                void *userdata, const char *const *types,
                                size_t count);

bool
__wrap_SDL_SetClipboardData(SDL_ClipboardDataCallback callback,
                            SDL_ClipboardCleanupCallback cleanup,
                            void *userdata, const char *const *types,
                            size_t count) {
    assert(count == 1 && !strcmp(types[0], "image/png"));
    get_png = callback;
    drop_png = cleanup;
    png_state = userdata;
    return true;
}

bool
sc_input_manager_is_ready(const struct sc_input_manager *im) {
    return im->binding_state == SC_INPUT_READY;
}

void
sc_input_manager_tap(struct sc_input_manager *im, uint64_t generation,
                     enum sc_shortcut_action action) {
    assert(sc_input_manager_is_ready(im));
    ++taps;
    tapped_generation = generation;
    tapped_action = action;
}

SDL_Surface *
sc_screen_capture(struct sc_screen *screen) {
    assert(screen->window_shown);
    SDL_Surface *surface = SDL_CreateSurface(32, 24, SDL_PIXELFORMAT_XRGB8888);
    assert(surface && SDL_FillSurfaceRect(surface, NULL, 0x112233));
    return surface;
}

static uint32_t
property(xcb_connection_t *c, xcb_window_t window, xcb_atom_t key) {
    xcb_get_property_reply_t *reply = xcb_get_property_reply(c,
        xcb_get_property(c, false, window, key, XCB_ATOM_ANY, 0, 1), NULL);
    uint32_t value = 0;
    if (reply && xcb_get_property_value_length(reply) == sizeof(value)) {
        memcpy(&value, xcb_get_property_value(reply), sizeof(value));
    }
    free(reply);
    return value;
}

static xcb_window_t
find_panel(xcb_connection_t *c, xcb_window_t owner) {
    xcb_screen_t *screen = xcb_setup_roots_iterator(xcb_get_setup(c)).data;
    xcb_query_tree_reply_t *tree = xcb_query_tree_reply(c, xcb_query_tree(c, screen->root), NULL);
    assert(tree);
    xcb_window_t panel = XCB_NONE;
    xcb_window_t *children = xcb_query_tree_children(tree);
    for (int i = 0; i < xcb_query_tree_children_length(tree); ++i) {
        if (property(c, children[i], XCB_ATOM_WM_TRANSIENT_FOR) == owner) {
            assert(!panel);
            panel = children[i];
        }
    }
    free(tree);
    return panel;
}

static bool
mapped(xcb_connection_t *c, xcb_window_t window) {
    xcb_get_window_attributes_reply_t *attrs = xcb_get_window_attributes_reply(c,
        xcb_get_window_attributes(c, window), NULL);
    bool visible = attrs && attrs->map_state == XCB_MAP_STATE_VIEWABLE;
    free(attrs);
    return visible;
}

static xcb_window_t
wait_for_panel(xcb_connection_t *c, struct sc_mirror_tools **tools,
               struct sc_screen *screen, xcb_window_t owner, bool visible) {
    uint64_t start = SDL_GetTicks();
    do {
        sc_mirror_tools_poll(tools, screen, NULL);
        xcb_window_t panel = find_panel(c, owner);
        if (panel && mapped(c, panel) == visible) {
            return panel;
        }
    } while (SDL_GetTicks() - start < 2000);
    assert(!"Panel failed to reach the requested visibility");
    return XCB_NONE;
}

static void
mouse_gesture(xcb_connection_t *c, xcb_window_t panel, int x, int y,
              const SDL_Point *drag) {
    xcb_get_geometry_reply_t *geo = xcb_get_geometry_reply(c, xcb_get_geometry(c, panel), NULL);
    assert(geo);
    xcb_button_press_event_t button = {
        .response_type = XCB_BUTTON_PRESS,
        .detail = XCB_BUTTON_INDEX_1,
        .event = panel,
        .event_x = x * geo->width / (COL * 2 + GAP),
        .event_y = y * geo->width / (COL * 2 + GAP),
    };
    free(geo);
    xcb_send_event(c, false, panel, XCB_EVENT_MASK_BUTTON_PRESS, (char *) &button);
    if (drag) {
        xcb_motion_notify_event_t motion = {
            .response_type = XCB_MOTION_NOTIFY, .event = panel,
            .state = XCB_BUTTON_MASK_1,
            .root_x = drag->x + button.event_x, .root_y = drag->y + button.event_y,
        };
        xcb_send_event(c, false, panel, XCB_EVENT_MASK_BUTTON_1_MOTION, (char *) &motion);
    }
    button.response_type = XCB_BUTTON_RELEASE;
    xcb_void_cookie_t sent = xcb_send_event_checked(c, false, panel,
        XCB_EVENT_MASK_BUTTON_RELEASE, (char *) &button);
    assert(!xcb_request_check(c, sent));
}

static void
click_action(xcb_connection_t *c, xcb_window_t panel, enum action action) {
    mouse_gesture(c, panel, COL * (action % 2) + COL / 2,
                  HEADER + ROW * (action / 2) + ROW / 2, NULL);
}

static void
check_png(const void *png, size_t size) {
    SDL_IOStream *file = SDL_IOFromConstMem(png, size);
    SDL_Surface *image = SDL_LoadPNG_IO(file, true);
    assert(image && image->w == 32 && image->h == 24);
    SDL_DestroySurface(image);
}

int
main(void) {
    char home[] = "/tmp/seamless-panel-XXXXXX";
    assert(mkdtemp(home));
    assert(!setenv("HOME", home, 1) && !setenv("XDG_CONFIG_HOME", home, 1));
    assert(!setenv("SC_PANEL_back", "Назад", 1));
    assert(!setenv("SC_PANEL_home", "untrusted\nlabel", 1));
    assert(SDL_Init(SDL_INIT_VIDEO));
    struct sc_screen screen = {
        .window = SDL_CreateWindow("Synthetic mirror", 320, 460, SDL_WINDOW_RESIZABLE),
        .video = true, .window_shown = true, .generation = 7, .tools_hidden = true,
    };
    assert(screen.window);
    xcb_connection_t *c = xcb_connect(NULL, NULL);
    assert(!xcb_connection_has_error(c));
    xcb_window_t owner = SDL_GetNumberProperty(SDL_GetWindowProperties(screen.window),
                                               SDL_PROP_WINDOW_X11_WINDOW_NUMBER, 0);
    assert(owner);
    struct sc_mirror_tools *tools = NULL;
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(!tools && !find_panel(c, owner));

    screen.im.binding_state = SC_INPUT_READY;
    screen.im.sdl_shortcut_mods = SDL_KMOD_LALT;
    xcb_window_t panel = wait_for_panel(c, &tools, &screen, owner, false);
    assert(!strcmp(tools->labels[BACK], "Назад") && !strcmp(tools->labels[HOME], "Home"));
    const char marker[] = "_SCRCPY_SEAMLESS_MIRROR";
    xcb_intern_atom_reply_t *key = xcb_intern_atom_reply(c,
        xcb_intern_atom(c, true, strlen(marker), marker), NULL);
    assert(key && property(c, owner, key->atom) == (uint32_t) getpid());
    assert(!property(c, panel, key->atom));
    free(key);

    screen.tools_hidden = false;
    assert(panel == wait_for_panel(c, &tools, &screen, owner, true));
    click_action(c, panel, BACK);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(!taps);
    click_action(c, panel, FREEZE);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(taps == 1 && tapped_action == SC_SHORTCUT_ACTION_PAUSE && tapped_generation == 7);

    struct sc_controller controller;
    struct sc_key_processor keyboard;
    screen.im.binding.controller = &controller;
    screen.im.binding.kp = &keyboard;
    sc_panel_layout(tools, &screen);
    click_action(c, panel, HOME);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(taps == 2 && tapped_action == SC_SHORTCUT_ACTION_HOME && tapped_generation == 7);

    click_action(c, panel, EDIT);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(tools->editing);
    click_action(c, panel, BACK);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(tools->excluded[BACK] && taps == 2);
    click_action(c, panel, EDIT);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(!tools->editing);

    mouse_gesture(c, panel, COL * 2 - HEADER / 2, HEADER / 2, NULL);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(screen.tools_hidden && SDL_GetWindowID(screen.window));
    assert(panel == wait_for_panel(c, &tools, &screen, owner, false));
    screen.tools_hidden = false;
    assert(panel == wait_for_panel(c, &tools, &screen, owner, true));

    SDL_Point origin;
    assert(SDL_GetWindowPosition(screen.window, &origin.x, &origin.y));
    SDL_Point drag = {origin.x + 100, origin.y + 60};
    mouse_gesture(c, panel, 20, 10, &drag);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(tools->floating && tools->offset.x == 100 && tools->offset.y == 60);

    // Queue a click for a dying generation. Its connection must be closed
    // without replay, even when X11 reuses the utility window ID.
    click_action(c, panel, BACK);
    sc_mirror_tools_suspend(tools);
    ++screen.generation;
    panel = wait_for_panel(c, &tools, &screen, owner, true);
    assert(taps == 2 && tools->excluded[BACK]);
    xcb_get_geometry_reply_t *geo = xcb_get_geometry_reply(c, xcb_get_geometry(c, panel), NULL);
    assert(geo && geo->x == drag.x && geo->y == drag.y);
    free(geo);
    click_action(c, panel, BACK); // Home has moved to the first cell.
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(taps == 3 && tapped_action == SC_SHORTCUT_ACTION_HOME && tapped_generation == 8);

    // Reflow moved each later button back by one cell.
    click_action(c, panel, COPY_IMAGE - 1);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(get_png && drop_png && png_state);

    click_action(c, panel, SNAPSHOT - 1);
    sc_mirror_tools_poll(&tools, &screen, NULL);
    assert(tools->save.started);
    sc_mirror_tools_destroy(tools);
    size_t size;
    const void *clipboard = get_png(png_state, "image/png", &size);
    assert(clipboard);
    check_png(clipboard, size);
    drop_png(png_state);
    char path[128];
    SDL_snprintf(path, sizeof(path), "%s/Pictures/*.png", home);
    glob_t files;
    assert(!glob(path, 0, NULL, &files) && files.gl_pathc == 1);
    struct stat st;
    assert(!stat(files.gl_pathv[0], &st) && !(st.st_mode & 0077));
    void *png = SDL_LoadFile(files.gl_pathv[0], &size);
    assert(png);
    check_png(png, size);
    SDL_free(png);
    assert(!unlink(files.gl_pathv[0]));
    globfree(&files);
    SDL_snprintf(path, sizeof(path), "%s/Pictures", home);
    assert(!rmdir(path));
    xcb_disconnect(c);
    SDL_DestroyWindow(screen.window);
    SDL_Quit();
    assert(!rmdir(home));
    return 0;
}
