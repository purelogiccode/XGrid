/*
 * XGrid core diagnostics snapshot.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 */

#include "qemu/osdep.h"

#include "glib/gstdio.h"
#include "xemu-version.h"
#include "ui/xemu-os-utils.h"
#include "../events/xgrid-events.h"
#include "xgrid-crash.h"
#include "xgrid-diagnostics.h"

/* The snapshot is written on the control thread and renderer strings are set
 * from the render thread, so the strings are copied under one lock. */
static GMutex g_lock;
static char *g_renderer;
static char *g_backend;
static char *g_vendor;
static char *g_device;
static char *g_graphics_version;

static void replace_string(char **slot, const char *value)
{
    g_free(*slot);
    *slot = g_strdup(value != NULL ? value : "");
}

void xgrid_diagnostics_set_renderer(const char *renderer)
{
    g_mutex_lock(&g_lock);
    replace_string(&g_renderer, renderer);
    g_mutex_unlock(&g_lock);
}

void xgrid_diagnostics_set_graphics(const char *backend, const char *vendor,
                                    const char *device, const char *version)
{
    g_mutex_lock(&g_lock);
    replace_string(&g_backend, backend);
    replace_string(&g_vendor, vendor);
    replace_string(&g_device, device);
    replace_string(&g_graphics_version, version);
    g_mutex_unlock(&g_lock);
}

static void append_json_string(GString *out, const char *text)
{
    const unsigned char *p = (const unsigned char *)text;

    g_string_append_c(out, '"');
    if (p == NULL) {
        g_string_append_c(out, '"');
        return;
    }

    for (; *p != '\0'; p++) {
        switch (*p) {
        case '"':
            g_string_append(out, "\\\"");
            break;
        case '\\':
            g_string_append(out, "\\\\");
            break;
        case '\b':
            g_string_append(out, "\\b");
            break;
        case '\f':
            g_string_append(out, "\\f");
            break;
        case '\n':
            g_string_append(out, "\\n");
            break;
        case '\r':
            g_string_append(out, "\\r");
            break;
        case '\t':
            g_string_append(out, "\\t");
            break;
        default:
            if (*p < 0x20) {
                g_string_append_printf(out, "\\u%04x", (unsigned int)*p);
            } else {
                g_string_append_c(out, (char)*p);
            }
            break;
        }
    }
    g_string_append_c(out, '"');
}

static char *newest_crash_report(void)
{
    const char *directory = xgrid_crash_directory();
    GDir *dir;
    const char *name;
    char *newest = NULL;
    char *newest_stem = NULL;
    gint64 newest_mtime = 0;
    int newest_rank = 0;

    if (directory == NULL || directory[0] == '\0') {
        return g_strdup("");
    }

    dir = g_dir_open(directory, 0, NULL);
    if (dir == NULL) {
        return g_strdup("");
    }

    while ((name = g_dir_read_name(dir)) != NULL) {
        const char *extension = strrchr(name, '.');
        char *stem;
        int rank;
        GStatBuf status;
        char *path;

        if (extension == NULL) {
            continue;
        }
        if (g_ascii_strcasecmp(extension, ".json") == 0) {
            rank = 3;
        } else if (g_ascii_strcasecmp(extension, ".txt") == 0) {
            rank = 2;
        } else if (g_ascii_strcasecmp(extension, ".dmp") == 0) {
            rank = 1;
        } else {
            continue;
        }

        stem = g_strndup(name, (gsize)(extension - name));
        path = g_build_filename(directory, name, NULL);
        if (g_stat(path, &status) == 0 &&
            (newest == NULL ||
             (strcmp(stem, newest_stem) == 0
                  ? rank > newest_rank
                  : (status.st_mtime > newest_mtime ||
                     (status.st_mtime == newest_mtime &&
                      rank > newest_rank))))) {
            g_free(newest);
            g_free(newest_stem);
            newest = path;
            newest_stem = stem;
            newest_mtime = status.st_mtime;
            newest_rank = rank;
        } else {
            g_free(path);
            g_free(stem);
        }
    }

    g_dir_close(dir);
    g_free(newest_stem);
    return newest != NULL ? newest : g_strdup("");
}

char *xgrid_diagnostics_to_json(size_t *length)
{
    GString *out = g_string_new("{");
    char *renderer;
    char *backend;
    char *vendor;
    char *device;
    char *graphics_version;
    char *crash_report;
    const char *os = xemu_get_os_info();
    const char *cpu = xemu_get_cpu_info();
    uint32_t current;
    uint32_t sequence;
    bool first_log = true;

    g_mutex_lock(&g_lock);
    renderer = g_strdup(g_renderer != NULL ? g_renderer : "");
    backend = g_strdup(g_backend != NULL ? g_backend : "");
    vendor = g_strdup(g_vendor != NULL ? g_vendor : "");
    device = g_strdup(g_device != NULL ? g_device : "");
    graphics_version =
        g_strdup(g_graphics_version != NULL ? g_graphics_version : "");
    g_mutex_unlock(&g_lock);

    g_string_append(out, "\"version\":1,\"coreVersion\":");
    append_json_string(out, xemu_version);
    g_string_append(out, ",\"coreCommit\":");
    append_json_string(out, xemu_commit);
    g_string_append(out, ",\"coreDate\":");
    append_json_string(out, xemu_date);
    g_string_append(out, ",\"os\":");
    append_json_string(out, os);
    g_string_append(out, ",\"cpu\":");
    append_json_string(out, cpu);
    g_string_append(out, ",\"renderer\":");
    append_json_string(out, renderer);
    g_string_append(out, ",\"graphics\":{\"backend\":");
    append_json_string(out, backend);
    g_string_append(out, ",\"vendor\":");
    append_json_string(out, vendor);
    g_string_append(out, ",\"device\":");
    append_json_string(out, device);
    g_string_append(out, ",\"version\":");
    append_json_string(out, graphics_version);
    g_string_append_c(out, '}');

    crash_report = newest_crash_report();
    g_string_append(out, ",\"crashReport\":");
    append_json_string(out, crash_report);
    g_string_append(out, ",\"events\":[");

    current = xgrid_event_sequence();
    for (sequence = current > 24 ? current - 23 : 1;
         sequence != 0 && sequence <= current; sequence++) {
        XGridEvent event;

        if (!xgrid_event_get(sequence, &event)) {
            continue;
        }

        if (!first_log) {
            g_string_append_c(out, ',');
        }
        first_log = false;
        g_string_append_printf(out, "{\"level\":%u,\"code\":%u,\"subsystem\":",
                               event.level, event.code);
        append_json_string(out, event.subsystem);
        g_string_append(out, ",\"message\":");
        append_json_string(out, event.message);
        g_string_append_c(out, '}');
    }

    g_string_append(out, "]}");

    g_free(renderer);
    g_free(backend);
    g_free(vendor);
    g_free(device);
    g_free(graphics_version);
    g_free(crash_report);

    if (length != NULL) {
        *length = out->len;
    }
    return g_string_free(out, false);
}
