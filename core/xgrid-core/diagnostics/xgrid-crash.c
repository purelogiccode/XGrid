/*
 * XGrid core crash reports.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See diagnostics/xgrid-crash.h. The handler must not allocate through the
 * QEMU heap or touch any lock: it runs after the machine may already be
 * corrupt, possibly on a render thread holding the BQL.
 */

#include "xgrid-crash.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifndef XGRID_CRASH_DEFAULT_DIR
#define XGRID_CRASH_DEFAULT_DIR "dumps"
#endif

/* Host-supplied directory, plus room for the report name and extension. */
#define XGRID_CRASH_DIR_MAX 900
#define XGRID_CRASH_PATH_MAX (XGRID_CRASH_DIR_MAX + 124)

static char g_crash_dir[XGRID_CRASH_DIR_MAX];
static int g_installed;

/* Set while a report is being written, so a fault inside the handler stops. */
static volatile int g_writing;

static void xgrid_crash_resolve_dir(void)
{
    if (g_crash_dir[0] != '\0') {
        return;
    }

    const char *from_env = getenv("XGRID_CRASH_DIR");
    const char *dir = from_env != NULL && from_env[0] != '\0'
                          ? from_env
                          : XGRID_CRASH_DEFAULT_DIR;

    snprintf(g_crash_dir, sizeof(g_crash_dir), "%s", dir);
}

const char *xgrid_crash_directory(void)
{
    xgrid_crash_resolve_dir();
    return g_crash_dir;
}

static void xgrid_crash_stamp(char *buffer, size_t size)
{
    time_t now = time(NULL);
    struct tm parts;

#ifdef _WIN32
    localtime_s(&parts, &now);
#else
    localtime_r(&now, &parts);
#endif

    strftime(buffer, size, "%Y%m%d-%H%M%S", &parts);
}

/*
 * Deliberate fault used by the crash-report check. The pointer comes from a
 * global so the compiler cannot fold the write away.
 */
static volatile int *g_crash_test_target;

static void xgrid_crash_trigger_test(void)
{
    g_crash_test_target = NULL;
    *g_crash_test_target = 1;
}

#ifdef _WIN32

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <dbghelp.h>

typedef BOOL(WINAPI *XGridMiniDumpWriteDump)(
    HANDLE process, DWORD process_id, HANDLE file, MINIDUMP_TYPE type,
    PMINIDUMP_EXCEPTION_INFORMATION exception,
    PMINIDUMP_USER_STREAM_INFORMATION user_stream,
    PMINIDUMP_CALLBACK_INFORMATION callback);

static LPTOP_LEVEL_EXCEPTION_FILTER g_previous_filter;

static void xgrid_crash_create_dir(void)
{
    CreateDirectoryA(g_crash_dir, NULL);
}

static LONG WINAPI xgrid_crash_filter(EXCEPTION_POINTERS *info)
{
    char stamp[32];
    char dump_path[XGRID_CRASH_PATH_MAX];
    char text_path[XGRID_CRASH_PATH_MAX];
    char summary[512];
    DWORD written = 0;

    if (InterlockedExchange((LONG *)&g_writing, 1) != 0) {
        return g_previous_filter != NULL ? g_previous_filter(info)
                                         : EXCEPTION_EXECUTE_HANDLER;
    }

    xgrid_crash_create_dir();
    xgrid_crash_stamp(stamp, sizeof(stamp));
    snprintf(dump_path, sizeof(dump_path), "%s\\xgrid-crash-%s-%lu.dmp",
             g_crash_dir, stamp, (unsigned long)GetCurrentProcessId());
    snprintf(text_path, sizeof(text_path), "%s\\xgrid-crash-%s-%lu.txt",
             g_crash_dir, stamp, (unsigned long)GetCurrentProcessId());

    HANDLE file = CreateFileA(dump_path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, NULL);
    if (file != INVALID_HANDLE_VALUE) {
        HMODULE dbghelp = LoadLibraryA("dbghelp.dll");
        XGridMiniDumpWriteDump write_dump = dbghelp != NULL
            ? (XGridMiniDumpWriteDump)(void *)GetProcAddress(dbghelp,
                                                             "MiniDumpWriteDump")
            : NULL;
        MINIDUMP_EXCEPTION_INFORMATION exception;
        PMINIDUMP_EXCEPTION_INFORMATION exception_ptr = NULL;
        BOOL ok = FALSE;

        if (info != NULL && info->ExceptionRecord != NULL) {
            exception.ThreadId = GetCurrentThreadId();
            exception.ExceptionPointers = info;
            exception.ClientPointers = FALSE;
            exception_ptr = &exception;
        }

        if (write_dump != NULL) {
            ok = write_dump(GetCurrentProcess(), GetCurrentProcessId(), file,
                            MiniDumpWithThreadInfo |
                                MiniDumpWithIndirectlyReferencedMemory,
                            exception_ptr, NULL, NULL);
        }

        FlushFileBuffers(file);
        CloseHandle(file);

        if (!ok) {
            DeleteFileA(dump_path);
            dump_path[0] = '\0';
        }
        if (dbghelp != NULL) {
            FreeLibrary(dbghelp);
        }
    } else {
        dump_path[0] = '\0';
    }

    if (info != NULL && info->ExceptionRecord != NULL) {
        snprintf(summary, sizeof(summary),
                 "xgrid-core crash\r\n"
                 "exception: 0x%08lx at 0x%p\r\n"
                 "thread: %lu\r\n"
                 "dump: %s\r\n",
                 (unsigned long)info->ExceptionRecord->ExceptionCode,
                 info->ExceptionRecord->ExceptionAddress,
                 (unsigned long)GetCurrentThreadId(),
                 dump_path[0] != '\0' ? dump_path : "(not written)");
    } else {
        snprintf(summary, sizeof(summary), "xgrid-core crash\r\ndump: %s\r\n",
                 dump_path[0] != '\0' ? dump_path : "(not written)");
    }

    file = CreateFileA(text_path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                       FILE_ATTRIBUTE_NORMAL, NULL);
    if (file != INVALID_HANDLE_VALUE) {
        WriteFile(file, summary, (DWORD)strlen(summary), &written, NULL);
        CloseHandle(file);
    }

    /*
     * A durable event: the in-memory ring dies with the process, so the crash
     * is written as one JSON object beside the dump for the shell and tools.
     */
    {
        char json_path[XGRID_CRASH_PATH_MAX];
        char json[2048];
        char dump_json[XGRID_CRASH_PATH_MAX];
        size_t out = 0;
        unsigned long code = 0;
        const void *address = NULL;

        if (info != NULL && info->ExceptionRecord != NULL) {
            code = (unsigned long)info->ExceptionRecord->ExceptionCode;
            address = info->ExceptionRecord->ExceptionAddress;
        }

        /* Backslashes become slashes so the path needs no JSON escaping. */
        for (const char *p = dump_path; *p != '\0' && out + 2 < sizeof(dump_json);
             p++) {
            dump_json[out++] = *p == '\\' ? '/' : *p;
        }
        dump_json[out] = '\0';

        snprintf(json_path, sizeof(json_path), "%s\\xgrid-crash-%s-%lu.json",
                 g_crash_dir, stamp, (unsigned long)GetCurrentProcessId());
        snprintf(json, sizeof(json),
                 "{\"version\":1,\"type\":3,\"level\":2,\"code\":8,\"sequence\":0,"
                 "\"timestampMs\":%llu,\"value\":%lu,\"subsystem\":\"core\","
                 "\"message\":\"unexpected exit\",\"dump\":\"%s\","
                 "\"exception\":\"0x%08lx\",\"address\":\"%p\"}\n",
                 (unsigned long long)time(NULL) * 1000, code, dump_json, code,
                 address);

        file = CreateFileA(json_path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, NULL);
        if (file != INVALID_HANDLE_VALUE) {
            WriteFile(file, json, (DWORD)strlen(json), &written, NULL);
            CloseHandle(file);
        }
    }

    fprintf(stderr, "xgrid-core: unexpected exit; %s\n", summary);
    fflush(stderr);

    /* Let the host's own filter (for example .NET's) decide what happens. */
    return g_previous_filter != NULL ? g_previous_filter(info)
                                     : EXCEPTION_EXECUTE_HANDLER;
}

static void xgrid_crash_install_platform(void)
{
    g_previous_filter = SetUnhandledExceptionFilter(xgrid_crash_filter);
}

#else /* POSIX */

#include <execinfo.h>
#include <fcntl.h>
#include <signal.h>
#include <sys/stat.h>
#include <unistd.h>

static void xgrid_crash_create_dir(void)
{
    mkdir(g_crash_dir, 0700);
}

static void xgrid_crash_write_summary(int signal_number)
{
    char stamp[32];
    char path[XGRID_CRASH_PATH_MAX];
    char header[256];
    int fd;
    void *frames[64];
    int frame_count;

    xgrid_crash_create_dir();
    xgrid_crash_stamp(stamp, sizeof(stamp));
    snprintf(path, sizeof(path), "%s/xgrid-crash-%s-%ld.txt", g_crash_dir,
             stamp, (long)getpid());

    /* The shell supplies this directory for the same user; it is not a
     * privilege boundary, and the report name is generated here. */
    // codeql[cpp/path-injection]
    fd = open(path, O_WRONLY | O_CREAT | O_TRUNC, 0600);
    if (fd < 0) {
        return;
    }

    snprintf(header, sizeof(header),
             "xgrid-core crash\n"
             "signal: %d (%s)\n"
             "pid: %ld\n"
             "backtrace:\n",
             signal_number,
             signal_number == SIGSEGV ? "SIGSEGV"
             : signal_number == SIGBUS ? "SIGBUS"
             : signal_number == SIGILL ? "SIGILL"
             : signal_number == SIGFPE ? "SIGFPE"
             : signal_number == SIGABRT ? "SIGABRT"
                                        : "signal",
             (long)getpid());
    (void)!write(fd, header, strlen(header));

    frame_count = backtrace(frames, (int)(sizeof(frames) / sizeof(frames[0])));
    backtrace_symbols_fd(frames, frame_count, fd);
    close(fd);

    /* One durable event object beside the report. */
    {
        char json_path[XGRID_CRASH_PATH_MAX];
        char json[XGRID_CRASH_PATH_MAX + 256];
        int jfd;

        snprintf(json_path, sizeof(json_path), "%s/xgrid-crash-%s-%ld.json",
                 g_crash_dir, stamp, (long)getpid());
        snprintf(json, sizeof(json),
                 "{\"version\":1,\"type\":3,\"level\":2,\"code\":8,\"sequence\":0,"
                 "\"timestampMs\":%llu,\"value\":%d,\"subsystem\":\"core\","
                 "\"message\":\"unexpected exit\",\"signal\":%d,\"pid\":%ld,"
                 "\"report\":\"%s\"}\n",
                 (unsigned long long)time(NULL) * 1000, signal_number,
                 signal_number, (long)getpid(), path);

        /* The shell supplies this directory for the same user; it is not a
         * privilege boundary, and the report name is generated here. */
        // codeql[cpp/path-injection]
        jfd = open(json_path, O_WRONLY | O_CREAT | O_TRUNC, 0600);
        if (jfd >= 0) {
            (void)!write(jfd, json, strlen(json));
            close(jfd);
        }
    }
}

static void xgrid_crash_signal(int signal_number)
{
    if (g_writing) {
        _exit(128 + signal_number);
    }
    g_writing = 1;

    xgrid_crash_write_summary(signal_number);

    /* Restore the default action and re-raise so the OS still core-dumps. */
    signal(signal_number, SIG_DFL);
    raise(signal_number);

    _exit(128 + signal_number);
}

static void xgrid_crash_install_platform(void)
{
    static const int signals[] = { SIGSEGV, SIGBUS, SIGILL, SIGFPE, SIGABRT };
    struct sigaction action;

    memset(&action, 0, sizeof(action));
    action.sa_handler = xgrid_crash_signal;
    sigemptyset(&action.sa_mask);

    for (size_t i = 0; i < sizeof(signals) / sizeof(signals[0]); i++) {
        sigaction(signals[i], &action, NULL);
    }
}

#endif

void xgrid_crash_handler_install(void)
{
    if (g_installed) {
        return;
    }
    g_installed = 1;

    xgrid_crash_resolve_dir();
    xgrid_crash_install_platform();

    if (getenv("XGRID_CRASH_TEST") != NULL) {
        xgrid_crash_trigger_test();
    }
}
