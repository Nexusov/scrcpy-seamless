#ifndef SC_MIRROR_TOOLS_H
#define SC_MIRROR_TOOLS_H

struct sc_mirror_tools;
struct sc_screen;
struct sc_quick_record;

// All entry points run on the SDL main thread. The panel never owns the screen.
void
sc_mirror_tools_poll(struct sc_mirror_tools **tools, struct sc_screen *screen,
                     struct sc_quick_record *capture);

void
sc_mirror_tools_suspend(struct sc_mirror_tools *tools);

void
sc_mirror_tools_destroy(struct sc_mirror_tools *tools);

#endif
