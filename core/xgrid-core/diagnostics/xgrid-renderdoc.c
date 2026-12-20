/*
 * XGrid RenderDoc frame-capture policy.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * See diagnostics/xgrid-renderdoc.h. The feature is opt-in: no RenderDoc
 * library is loaded and no renderer hook does work unless the environment
 * asks for capture frames.
 */

#include "qemu/osdep.h"

#include "xgrid-renderdoc.h"

#include <stdlib.h>

static bool parse_count(const char *text, int maximum, int *value)
{
    char *end = NULL;
    gint64 parsed;

    *value = 0;
    if (text == NULL || text[0] == '\0') {
        return true;
    }

    parsed = g_ascii_strtoll(text, &end, 10);
    if (end == text || *end != '\0' || parsed < 0 || parsed > maximum) {
        return false;
    }

    *value = (int)parsed;
    return true;
}

void xgrid_renderdoc_config_default(XGridRenderDocConfig *config)
{
    if (config == NULL) {
        return;
    }

    config->frames = 0;
    config->delay_frames = 0;
}

bool xgrid_renderdoc_config_parse(const char *frames, const char *delay_frames,
                                  XGridRenderDocConfig *config)
{
    XGridRenderDocConfig parsed = { 0 };
    bool valid = true;

    if (!parse_count(frames, XGRID_RENDERDOC_MAX_FRAMES, &parsed.frames)) {
        valid = false;
    }
    if (!parse_count(delay_frames, XGRID_RENDERDOC_MAX_DELAY_FRAMES,
                     &parsed.delay_frames)) {
        valid = false;
    }

    if (config != NULL) {
        *config = parsed;
    }
    return valid;
}

bool xgrid_renderdoc_config_load(XGridRenderDocConfig *config)
{
    return xgrid_renderdoc_config_parse(getenv(XGRID_RENDERDOC_FRAMES_ENV),
                                        getenv(XGRID_RENDERDOC_DELAY_ENV),
                                        config);
}

bool xgrid_renderdoc_config_enabled(const XGridRenderDocConfig *config)
{
    return config != NULL && config->frames > 0;
}

void xgrid_renderdoc_state_reset(XGridRenderDocState *state,
                                 const XGridRenderDocConfig *config)
{
    if (state == NULL) {
        return;
    }

    memset(state, 0, sizeof(*state));
    if (!xgrid_renderdoc_config_enabled(config)) {
        state->finished = true;
        return;
    }

    state->enabled = true;
    state->delay_remaining =
        CLAMP(config->delay_frames, 0, XGRID_RENDERDOC_MAX_DELAY_FRAMES);
    state->capture_remaining = MIN(config->frames, XGRID_RENDERDOC_MAX_FRAMES);
}

void xgrid_renderdoc_state_arm(XGridRenderDocState *state, int frames,
                               int delay_frames)
{
    XGridRenderDocConfig config;

    if (state == NULL) {
        return;
    }

    config.frames = CLAMP(frames, 0, XGRID_RENDERDOC_MAX_FRAMES);
    config.delay_frames =
        CLAMP(delay_frames, 0, XGRID_RENDERDOC_MAX_DELAY_FRAMES);
    xgrid_renderdoc_state_reset(state, &config);
}

XGridRenderDocAction xgrid_renderdoc_frame_boundary(XGridRenderDocState *state,
                                                    bool target_connected,
                                                    bool capture_active)
{
    if (state == NULL || !state->enabled || state->finished) {
        return XGRID_RENDERDOC_ACTION_NONE;
    }
    if (!target_connected) {
        return XGRID_RENDERDOC_ACTION_NONE;
    }

    if (state->capturing) {
        if (!capture_active) {
            /* RenderDoc ended our capture; stop without starting another. */
            state->capturing = false;
            state->finished = true;
            return XGRID_RENDERDOC_ACTION_NONE;
        }
        if (state->capture_remaining <= 1) {
            state->capture_remaining = 0;
            state->capturing = false;
            state->finished = true;
            return XGRID_RENDERDOC_ACTION_END;
        }
        state->capture_remaining--;
        return XGRID_RENDERDOC_ACTION_NONE;
    }

    /* Never end or interfere with a capture started outside this schedule. */
    if (capture_active) {
        return XGRID_RENDERDOC_ACTION_NONE;
    }
    if (state->delay_remaining > 0) {
        state->delay_remaining--;
        return XGRID_RENDERDOC_ACTION_NONE;
    }

    state->capturing = true;
    return XGRID_RENDERDOC_ACTION_START;
}
