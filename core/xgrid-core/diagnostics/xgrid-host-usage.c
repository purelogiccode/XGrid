/*
 * XGrid host load sampling for the core-drawn diagnostics overlay.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See diagnostics/xgrid-host-usage.h. The Windows path reads the process and
 * system times; the Linux path reads getrusage and /proc/stat. Other POSIX
 * hosts fall back to the process share of one wall-clock interval, which is a
 * conservative approximation.
 */

#include "qemu/osdep.h"

#if defined(_WIN32)
#include <windows.h>
#include <tlhelp32.h>
#else
#include <dirent.h>
#include <sys/resource.h>
#include <unistd.h>
#endif

#include "xgrid-host-usage.h"

static bool g_have_baseline;
static uint64_t g_baseline_process;
static uint64_t g_baseline_system;

#if defined(_WIN32)
static uint64_t filetime_value(const FILETIME *value)
{
    return ((uint64_t)value->dwHighDateTime << 32) | value->dwLowDateTime;
}

static uint64_t process_time_100ns(void)
{
    FILETIME creation;
    FILETIME exit;
    FILETIME kernel;
    FILETIME user;

    if (!GetProcessTimes(GetCurrentProcess(), &creation, &exit, &kernel,
                         &user)) {
        return 0;
    }

    return filetime_value(&kernel) + filetime_value(&user);
}

static uint64_t system_time_100ns(void)
{
    FILETIME idle;
    FILETIME kernel;
    FILETIME user;

    if (!GetSystemTimes(&idle, &kernel, &user)) {
        return 0;
    }

    /* Kernel time already contains idle time. */
    return filetime_value(&kernel) + filetime_value(&user);
}

static uint32_t sample_thread_count(void)
{
    HANDLE snapshot;
    THREADENTRY32 entry;
    DWORD process = GetCurrentProcessId();
    uint32_t count = 0;

    snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snapshot == INVALID_HANDLE_VALUE) {
        return 0;
    }

    memset(&entry, 0, sizeof(entry));
    entry.dwSize = sizeof(entry);
    if (Thread32First(snapshot, &entry)) {
        do {
            if (entry.th32OwnerProcessID == process) {
                count++;
            }
        } while (Thread32Next(snapshot, &entry));
    }

    CloseHandle(snapshot);
    return count;
}
#elif defined(__linux__)
static uint64_t process_time_us(void)
{
    struct rusage usage;

    if (getrusage(RUSAGE_SELF, &usage) != 0) {
        return 0;
    }

    return (uint64_t)usage.ru_utime.tv_sec * 1000000u +
           (uint64_t)usage.ru_utime.tv_usec +
           (uint64_t)usage.ru_stime.tv_sec * 1000000u +
           (uint64_t)usage.ru_stime.tv_usec;
}

static bool host_total_time_us(uint64_t *total_out)
{
    gchar *contents = NULL;
    gsize length = 0;

    if (!g_file_get_contents("/proc/stat", &contents, &length, NULL)) {
        return false;
    }

    const char *line = strstr(contents, "cpu ");
    if (line == NULL) {
        g_free(contents);
        return false;
    }

    line += 4;
    uint64_t total = 0;
    /*
     * /proc/stat reports USER_HZ ticks, not microseconds. Keep the first
     * eight fields (user..steal); guest and guest_nice are already included
     * in user and nice and must not be counted twice.
     */
    for (int field = 0; field < 8; field++) {
        char *end = NULL;
        guint64 value = g_ascii_strtoull(line, &end, 10);

        if (end == line) {
            break;
        }

        total += value;
        line = end;
    }

    long ticks_per_second = sysconf(_SC_CLK_TCK);
    g_free(contents);
    if (total == 0 || ticks_per_second <= 0) {
        return false;
    }

    *total_out = total * 1000000ULL / (uint64_t)ticks_per_second;
    return true;
}

static uint32_t sample_thread_count(void)
{
    DIR *tasks = opendir("/proc/self/task");
    uint32_t count = 0;

    if (tasks == NULL) {
        return 0;
    }

    for (struct dirent *entry = readdir(tasks); entry != NULL;
         entry = readdir(tasks)) {
        if (entry->d_name[0] != '.') {
            count++;
        }
    }

    closedir(tasks);
    return count;
}
#else
static uint64_t process_time_us(void)
{
    struct rusage usage;

    if (getrusage(RUSAGE_SELF, &usage) != 0) {
        return 0;
    }

    return (uint64_t)usage.ru_utime.tv_sec * 1000000u +
           (uint64_t)usage.ru_utime.tv_usec +
           (uint64_t)usage.ru_stime.tv_sec * 1000000u +
           (uint64_t)usage.ru_stime.tv_usec;
}

static uint32_t sample_thread_count(void)
{
    return 0;
}
#endif

bool xgrid_host_usage_sample(XGridHostUsage *usage)
{
    uint64_t process;
    uint64_t system;

    if (usage == NULL) {
        return false;
    }

    memset(usage, 0, sizeof(*usage));
    usage->thread_count = sample_thread_count();

#if defined(_WIN32)
    process = process_time_100ns();
    system = system_time_100ns();
#elif defined(__linux__)
    process = process_time_us();
    if (!host_total_time_us(&system)) {
        system = 0;
    }
#else
    process = process_time_us();
    system = (uint64_t)g_get_monotonic_time();
#endif

    if (process == 0 || system == 0) {
        return true;
    }

    if (!g_have_baseline) {
        g_have_baseline = true;
        g_baseline_process = process;
        g_baseline_system = system;
        return true;
    }

    if (process < g_baseline_process || system <= g_baseline_system) {
        g_baseline_process = process;
        g_baseline_system = system;
        return true;
    }

    uint64_t process_delta = process - g_baseline_process;
    uint64_t system_delta = system - g_baseline_system;
    g_baseline_process = process;
    g_baseline_system = system;

    /* Windows system times and /proc/stat both sum every CPU's time. */
    uint64_t percent = process_delta * 100u / system_delta;
#if !defined(_WIN32) && !defined(__linux__)
    /* The fallback measures against wall time, which is one CPU's worth. */
    percent /= g_get_num_processors();
#endif
    usage->cpu_percent = percent > 100u ? 100u : (uint32_t)percent;
    usage->valid = true;
    return true;
}
