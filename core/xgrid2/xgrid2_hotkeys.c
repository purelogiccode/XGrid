/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - game-window
 * keyboard shortcuts forwarded to the shell or handled by the host.
 */
#include "xgrid2_hotkeys.h"

Xgrid2HostKeyAction xgrid2_host_key_action(Xgrid2HostKey key, bool ctrl,
                                           bool alt, bool gui, bool repeat)
{
    Xgrid2HostKeyAction result = { XGRID2_HOST_ACTION_NONE, 0 };
    if (repeat) {
        return result;
    }
    if (alt) {
        if (key == XGRID2_HOST_KEY_RETURN) {
            result.action = XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE;
        }
        return result;
    }
    if (ctrl || gui) {
        return result;
    }
    switch (key) {
    case XGRID2_HOST_KEY_F6:
        result.action = XGRID2_HOST_ACTION_SHORTCUT;
        result.shortcut = 1; /* QuickSave */
        break;
    case XGRID2_HOST_KEY_F7:
        result.action = XGRID2_HOST_ACTION_SHORTCUT;
        result.shortcut = 2; /* QuickLoad */
        break;
    case XGRID2_HOST_KEY_F8:
        result.action = XGRID2_HOST_ACTION_SCREENSHOT;
        break;
    case XGRID2_HOST_KEY_F9:
        result.action = XGRID2_HOST_ACTION_SHORTCUT;
        result.shortcut = 3; /* ToggleRecording */
        break;
    case XGRID2_HOST_KEY_F10:
        result.action = XGRID2_HOST_ACTION_SHORTCUT;
        result.shortcut = 5; /* StepFrame */
        break;
    case XGRID2_HOST_KEY_F11:
        result.action = XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE;
        break;
    case XGRID2_HOST_KEY_SPACE:
        result.action = XGRID2_HOST_ACTION_SPEED_CYCLE;
        break;
    case XGRID2_HOST_KEY_P:
        result.action = XGRID2_HOST_ACTION_SHORTCUT;
        result.shortcut = 4; /* PauseToggle */
        break;
    default:
        break;
    }
    return result;
}
