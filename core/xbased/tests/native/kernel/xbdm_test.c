/*
 * Host test of the xbdm.dll import stubs a development build gets
 * (native/kernel/kernel.c, nc_kernel_xbdm_stub): the pool calls forward to
 * the kernel's Ex pool entries with the same stdcall shapes, and the other
 * stubs return their status and pop their arguments.
 */
#include "native/kernel/kernel.h"

#include <stdint.h>
#include <stdio.h>
#include <string.h>

static int g_fail;

#define CHECK(c)                                               \
    do {                                                       \
        if (!(c)) {                                            \
            printf("FAIL %s:%d %s\n", __FILE__, __LINE__, #c); \
            g_fail++;                                          \
        }                                                      \
    } while (0)

int main(void)
{
    static uint8_t g_code[0x40];
    static NcVm vm;
    static NcKernel k;
    memset(&vm, 0, sizeof(vm));
    memset(&k, 0, sizeof(k));
    memset(g_code, 0xCC, sizeof(g_code));
    vm.base = (uint8_t *)((uintptr_t)g_code - NC_KERNEL_VA);
    k.vm = &vm;
    k.code_next = NC_KERNEL_VA;
    k.tramp_va[14] = 0x11111111u; /* ExAllocatePool */
    k.tramp_va[15] = 0x22222222u; /* ExAllocatePoolWithTag */
    k.tramp_va[17] = 0x33333333u; /* ExFreePool */

    const char *name = NULL;
    CHECK(nc_kernel_xbdm_stub(&k, 1, &name) == 0x11111111u);
    CHECK(name && !strcmp(name, "DmAllocatePool"));
    CHECK(nc_kernel_xbdm_stub(&k, 2, &name) == 0x22222222u);
    CHECK(name && !strcmp(name, "DmAllocatePoolWithTag"));
    CHECK(nc_kernel_xbdm_stub(&k, 9, &name) == 0x33333333u);
    CHECK(name && !strcmp(name, "DmFreePool"));

    const uint32_t perf = nc_kernel_xbdm_stub(&k, 33, &name);
    CHECK(perf == NC_KERNEL_VA);
    CHECK(name && !strcmp(name, "DmRegisterPerformanceCounter"));
    static const uint8_t perf_code[8] = { 0xB8, 0x00, 0x00, 0xDB,
                                          0x02, 0xC2, 0x0C, 0x00 };
    CHECK(!memcmp(g_code, perf_code, sizeof(perf_code)));

    /* The next stub starts at the next 16-byte boundary. */
    const uint32_t command = nc_kernel_xbdm_stub(&k, 30, &name);
    CHECK(command == NC_KERNEL_VA + 0x10u);
    CHECK(name && !strcmp(name, "DmRegisterCommandProcessor"));
    static const uint8_t command_code[8] = { 0xB8, 0x00, 0x00, 0xDA,
                                             0x02, 0xC2, 0x08, 0x00 };
    CHECK(!memcmp(g_code + 0x10, command_code, sizeof(command_code)));

    CHECK(nc_kernel_xbdm_stub(&k, 99, &name) == 0);
    k.tramp_va[14] = 0;
    CHECK(nc_kernel_xbdm_stub(&k, 1, &name) == 0);

    if (!g_fail) {
        printf("PASS xbdm\n");
    }
    return g_fail != 0;
}
