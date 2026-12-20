/*
 * Geforce NV2A PGRAPH Renderdoc Helpers
 *
 * Copyright (c) 2024 Matt Borgerson
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation; either
 * version 2 of the License, or (at your option) any later version.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, see <http://www.gnu.org/licenses/>.
 */

#include "qemu/osdep.h"

#include <stdint.h>
#include <stdbool.h>

#pragma GCC diagnostic ignored "-Wstrict-prototypes"
#include "thirdparty/renderdoc_app.h"

#include "hw/xbox/nv2a/debug.h"
#include "xgrid-core/diagnostics/xgrid-renderdoc.h"

#ifdef _WIN32
#include <libloaderapi.h>
#else
#include <dlfcn.h>
#endif

static RENDERDOC_API_1_6_0 *rdoc_api = NULL;
static XGridRenderDocConfig g_renderdoc_config;
static XGridRenderDocState g_renderdoc_state;
static bool g_renderdoc_configured;

void nv2a_dbg_renderdoc_init(void)
{
    if (!g_renderdoc_configured) {
        g_renderdoc_configured = true;
        (void)xgrid_renderdoc_config_load(&g_renderdoc_config);
        xgrid_renderdoc_state_reset(&g_renderdoc_state, &g_renderdoc_config);
    }

    /* Off by default: without XGRID_RENDERDOC_FRAMES, never even look for
     * the RenderDoc library or touch its API. */
    if (!xgrid_renderdoc_config_enabled(&g_renderdoc_config)) {
        return;
    }

    if (rdoc_api) {
        return;
    }

#ifdef _WIN32
    HMODULE renderdoc = GetModuleHandleA("renderdoc.dll");
    if (!renderdoc) {
        fprintf(stderr, "Error: Failed to open renderdoc library: 0x%lx\n",
                GetLastError());
        return;
    }
    pRENDERDOC_GetAPI RENDERDOC_GetAPI =
        (pRENDERDOC_GetAPI)GetProcAddress(renderdoc, "RENDERDOC_GetAPI");
#else // _WIN32
#ifdef __APPLE__
    void *renderdoc = dlopen("librenderdoc.dylib", RTLD_LAZY);
#else
    void *renderdoc = dlopen("librenderdoc.so", RTLD_LAZY);
#endif
    if (!renderdoc) {
        fprintf(stderr, "Error: Failed to open renderdoc library: %s\n",
                dlerror());
        return;
    }
    pRENDERDOC_GetAPI RENDERDOC_GetAPI =
        (pRENDERDOC_GetAPI)dlsym(renderdoc, "RENDERDOC_GetAPI");
#endif // _WIN32

    if (!RENDERDOC_GetAPI) {
        fprintf(stderr, "Error: Could not get RENDERDOC_GetAPI address\n");
        return;
    }

    int ret =
        RENDERDOC_GetAPI(eRENDERDOC_API_Version_1_6_0, (void **)&rdoc_api);
    if (ret != 1) {
        fprintf(stderr, "Error: Failed to retrieve RenderDoc API.\n");
    }
}

void *nv2a_dbg_renderdoc_get_api(void)
{
    return (void*)rdoc_api;
}

bool nv2a_dbg_renderdoc_available(void)
{
    return rdoc_api != NULL;
}

void nv2a_dbg_renderdoc_capture_frames(int num_frames, bool trace)
{
    (void)trace;
    if (num_frames > 0) {
        xgrid_renderdoc_state_arm(&g_renderdoc_state, num_frames, 0);
    }
}

void nv2a_dbg_renderdoc_frame_terminator(void *device, void *window)
{
    XGridRenderDocAction action;

    if (!rdoc_api) {
        return;
    }

    action = xgrid_renderdoc_frame_boundary(
        &g_renderdoc_state, rdoc_api->IsTargetControlConnected() != 0,
        rdoc_api->IsFrameCapturing() != 0);
    if (action == XGRID_RENDERDOC_ACTION_START) {
        rdoc_api->StartFrameCapture(device, window);
    } else if (action == XGRID_RENDERDOC_ACTION_END) {
        rdoc_api->EndFrameCapture(device, window);
    }
}
