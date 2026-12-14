#include "term.h"

#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
# include <windows.h>
#else
# include <unistd.h>
# include <sys/ioctl.h>
#endif

static bool sc_title_active;

#ifdef _WIN32
static wchar_t sc_saved_title[1024];
#endif

bool
sc_term_get_size(unsigned *rows, unsigned *cols) {
#ifdef _WIN32
    CONSOLE_SCREEN_BUFFER_INFO csbi;

    bool ok =
        GetConsoleScreenBufferInfo(GetStdHandle(STD_OUTPUT_HANDLE), &csbi);
    if (!ok) {
        return false;
    }

    if (rows) {
        assert(csbi.srWindow.Bottom >= csbi.srWindow.Top);
        *rows = csbi.srWindow.Bottom - csbi.srWindow.Top + 1;
    }

    if (cols) {
        assert(csbi.srWindow.Right >= csbi.srWindow.Left);
        *cols = csbi.srWindow.Right - csbi.srWindow.Left + 1;
    }

    return true;
#else
    struct winsize ws;
    int r = ioctl(STDOUT_FILENO, TIOCGWINSZ, &ws);
    if (r == -1) {
        return false;
    }

    if (rows) {
        *rows = ws.ws_row;
    }

    if (cols) {
        *cols = ws.ws_col;
    }

    return true;
#endif
}

void
sc_term_title_begin(void) {
#ifdef _WIN32
    DWORD mode;

    if (!GetConsoleMode(GetStdHandle(STD_OUTPUT_HANDLE), &mode)) {
        return;
    }

    SetLastError(ERROR_SUCCESS);
    DWORD length = GetConsoleTitleW(sc_saved_title, ARRAY_LEN(sc_saved_title));
    sc_title_active = length < ARRAY_LEN(sc_saved_title) - 1
                   && (length || GetLastError() == ERROR_SUCCESS);
#else
    const char *term = getenv("TERM");
    sc_title_active = isatty(STDOUT_FILENO) && term && strcmp(term, "dumb");

    if (sc_title_active) {
        fputs("\033[22;2t", stdout);
        fflush(stdout);
    }
#endif
}

void
sc_term_title_set_device(const char *device_name) {
    if (!sc_title_active) {
        return;
    }

    static const char prefix[] = "scrcpy - ";
    char title[sizeof(prefix) + 64];
    memcpy(title, prefix, sizeof(prefix) - 1);
    size_t length = sizeof(prefix) - 1;

    for (const unsigned char *byte = (const unsigned char *) device_name;
         *byte && length < sizeof(title) - 1; ++byte) {
        title[length++] = *byte >= 0x20 && *byte <= 0x7e ? (char) *byte : '?';
    }

    title[length] = '\0';
#ifdef _WIN32
    SetConsoleTitleA(title);
#else
    printf("\033]0;%s\007", title);
    fflush(stdout);
#endif
}

void
sc_term_title_end(void) {
    if (!sc_title_active) {
        return;
    }

    sc_title_active = false;
#ifdef _WIN32
    SetConsoleTitleW(sc_saved_title);
#else
    fputs("\033[23;2t", stdout);
    fflush(stdout);
#endif
}
