/*
 * XGrid RenderDoc frame-capture policy.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The core requests RenderDoc capture through its in-application API at the
 * NV2A guest-frame boundary. This module owns the launch-environment policy
 * and the frame schedule so the GL and Vulkan renderers share one tested
 * state machine. It is off unless XGRID_RENDERDOC_FRAMES is set.
 */

#ifndef XGRID_RENDERDOC_H
#define XGRID_RENDERDOC_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

/** Largest capture request accepted from the launch environment. */
#define XGRID_RENDERDOC_MAX_FRAMES 300
/** Largest guest-frame delay accepted before capture starts. */
#define XGRID_RENDERDOC_MAX_DELAY_FRAMES 1000000

/** Environment variable selecting the number of frames to capture (0 off). */
#define XGRID_RENDERDOC_FRAMES_ENV "XGRID_RENDERDOC_FRAMES"
/** Environment variable skipping guest frames before capture starts. */
#define XGRID_RENDERDOC_DELAY_ENV "XGRID_RENDERDOC_DELAY_FRAMES"

/** One validated capture request. */
typedef struct XGridRenderDocConfig {
    int frames;
    int delay_frames;
} XGridRenderDocConfig;

/** Capture state advanced once per NV2A guest-frame boundary. */
typedef struct XGridRenderDocState {
    bool enabled;
    bool capturing;
    bool finished;
    int delay_remaining;
    int capture_remaining;
} XGridRenderDocState;

/** Action the renderer performs at one guest-frame boundary. */
typedef enum XGridRenderDocAction {
    XGRID_RENDERDOC_ACTION_NONE = 0,
    XGRID_RENDERDOC_ACTION_START = 1,
    XGRID_RENDERDOC_ACTION_END = 2,
} XGridRenderDocAction;

/** Resets @p config to the off defaults. */
void xgrid_renderdoc_config_default(XGridRenderDocConfig *config);

/**
 * Parses the environment values into @p config.
 *
 * NULL or empty values mean 0. Values outside 0..max are rejected and leave
 * that field off. Returns true when every supplied value was accepted.
 */
bool xgrid_renderdoc_config_parse(const char *frames, const char *delay_frames,
                                  XGridRenderDocConfig *config);

/** Loads the config from the process environment. */
bool xgrid_renderdoc_config_load(XGridRenderDocConfig *config);

/** Returns true when @p config requests at least one capture frame. */
bool xgrid_renderdoc_config_enabled(const XGridRenderDocConfig *config);

/** Initializes @p state from @p config (disabled when frames is 0). */
void xgrid_renderdoc_state_reset(XGridRenderDocState *state,
                                 const XGridRenderDocConfig *config);

/** Arms a one-shot capture request programmatically. */
void xgrid_renderdoc_state_arm(XGridRenderDocState *state, int frames,
                               int delay_frames);

/**
 * Advances the capture state at one NV2A guest-frame boundary.
 *
 * The delay counts only while RenderDoc target control is connected. A
 * capture started by this state ends at the configured boundary count; an
 * external RenderDoc capture is never ended by it. Returns the action the
 * renderer should perform with the RenderDoc API.
 */
XGridRenderDocAction xgrid_renderdoc_frame_boundary(XGridRenderDocState *state,
                                                    bool target_connected,
                                                    bool capture_active);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_RENDERDOC_H */
