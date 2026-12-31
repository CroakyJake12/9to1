/* Compiled against the pinned libvterm header. Only fixed-width values cross
 * into managed code. No donor struct or bitfield layout is assumed there. */
#define _GNU_SOURCE
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <vterm.h>
#ifdef __linux__
#include <fcntl.h>
#include <signal.h>
#include <unistd.h>
#include <pty.h>
#include <errno.h>
#include <sys/prctl.h>

/* Never return into the CLR from the forked child. All memory and the
 * environment have been prepared in the parent. */
int nine_spawn(int *master, const struct winsize *size, const char *directory,
               const char *file, char **argv, char **env) {
    pid_t parent = getpid();
    int pid = forkpty(master, NULL, NULL, size);
    if (!pid) {
        if (prctl(PR_SET_PDEATHSIG, SIGHUP) || getppid() != parent ||
            close_range(3, ~0U, 0) || chdir(directory)) _exit(126);
        sigset_t empty;
        sigemptyset(&empty);
        sigprocmask(SIG_SETMASK, &empty, NULL);
        signal(SIGPIPE, SIG_DFL);
        execve(file, argv, env);
        _exit(127);
    }
    return pid;
}
#endif

typedef struct {
    VTerm *term;
    VTermScreen *screen;
    void (*history)(const uint32_t *, int);
    int visible;
} Display;

static int line(int count, const VTermScreenCell *cells, void *context) {
    uint32_t text[512 * VTERM_MAX_CHARS_PER_CELL];
    int n = 0;
    for (int i = 0; i < count && i < 512; i++) {
        if (cells[i].chars[0] == UINT32_MAX) continue;
        if (!cells[i].chars[0]) text[n++] = ' ';
        else for (int j = 0; j < VTERM_MAX_CHARS_PER_CELL && cells[i].chars[j]; j++)
            text[n++] = cells[i].chars[j];
    }
    ((Display *)context)->history(text, n);
    return 1;
}

static int property(VTermProp prop, VTermValue *value, void *context) {
    if (prop == VTERM_PROP_CURSORVISIBLE) ((Display *)context)->visible = value->boolean;
    return 1;
}

static const VTermScreenCallbacks callbacks = {
    .sb_pushline = line,
    .settermprop = property
};

Display *nine_open(void (*history)(const uint32_t *, int)) {
    Display *d = calloc(1, sizeof *d);
    if (!d) return NULL;
    d->history = history;
    d->visible = 1;
    d->term = vterm_new(25, 80);
    if (!d->term) { free(d); return NULL; }
    vterm_set_utf8(d->term, 1);
    d->screen = vterm_obtain_screen(d->term);
    vterm_screen_enable_altscreen(d->screen, 1);
    vterm_screen_set_callbacks(d->screen, &callbacks, d);
    vterm_screen_reset(d->screen, 1);
    return d;
}

void nine_close(Display *d) { vterm_free(d->term); free(d); }
void nine_resize(Display *d, int rows, int cols) { vterm_set_size(d->term, rows, cols); }
void nine_feed(Display *d, const char *bytes, int len) {
    vterm_input_write(d->term, bytes, len);
    vterm_screen_flush_damage(d->screen);
}
int nine_read(Display *d, char *bytes, int size) {
    return (int)vterm_output_read(d->term, bytes, size);
}
void nine_key(Display *d, int key, int mod) {
    vterm_keyboard_key(d->term, (VTermKey)key, (VTermModifier)mod);
}

void nine_paste(Display *d, int begin) {
    if (begin) vterm_keyboard_start_paste(d->term);
    else vterm_keyboard_end_paste(d->term);
}

static uint32_t colour(Display *d, VTermColor c) {
    if (VTERM_COLOR_IS_DEFAULT_FG(&c) || VTERM_COLOR_IS_DEFAULT_BG(&c)) return 0;
    vterm_screen_convert_color_to_rgb(d->screen, &c);
    return 0xff000000u | (c.rgb.red << 16) | (c.rgb.green << 8) | c.rgb.blue;
}

int nine_frame(Display *d, uint32_t *out, int capacity) {
    int rows, cols;
    VTermPos cursor;
    vterm_get_size(d->term, &rows, &cols);
    if (capacity / 9 < rows * cols) return -1;
    vterm_state_get_cursorpos(vterm_obtain_state(d->term), &cursor);
    for (int r = 0; r < rows; ++r) for (int c = 0; c < cols; ++c) {
        VTermScreenCell cell = {0};
        vterm_screen_get_cell(d->screen, (VTermPos){r,c}, &cell);
        for (int j = 0; j < 6; j++) *out++ = cell.chars[j];
        *out++ = colour(d, cell.fg);
        *out++ = colour(d, cell.bg);
        *out++ = cell.attrs.reverse | (cell.attrs.bold << 1) |
            (!!cell.attrs.underline << 2) | (cell.attrs.italic << 3) |
            (cell.attrs.strike << 4);
    }
    return d->visible ? cursor.row * cols + cursor.col : -1;
}
