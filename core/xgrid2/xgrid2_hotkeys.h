/*
 * XGrid fallback core host on xbased (GPL-3.0-or-later) - game-window
 * keyboard shortcuts forwarded to the shell or handled by the host.
 *
 * The mapping is SDL-free so XGridCore2HostTests covers every shortcut and
 * modifier case without opening a window.
 */
#ifndef XGRID2_HOTKEYS_H
#define XGRID2_HOTKEYS_H

#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum Xgrid2HostKey {
    XGRID2_HOST_KEY_OTHER = 0,
    XGRID2_HOST_KEY_F6,
    XGRID2_HOST_KEY_F7,
    XGRID2_HOST_KEY_F8,
    XGRID2_HOST_KEY_F9,
    XGRID2_HOST_KEY_F10,
    XGRID2_HOST_KEY_F11,
    XGRID2_HOST_KEY_SPACE,
    XGRID2_HOST_KEY_P,
    XGRID2_HOST_KEY_RETURN,
} Xgrid2HostKey;

typedef enum Xgrid2HostAction {
    XGRID2_HOST_ACTION_NONE = 0,
    XGRID2_HOST_ACTION_SHORTCUT,
    XGRID2_HOST_ACTION_SCREENSHOT,
    XGRID2_HOST_ACTION_FULLSCREEN_TOGGLE,
    XGRID2_HOST_ACTION_SPEED_CYCLE,
} Xgrid2HostAction;

typedef struct Xgrid2HostKeyAction {
    Xgrid2HostAction action;
    /* Stable HostShortcut value for XGRID2_HOST_ACTION_SHORTCUT. */
    int shortcut;
} Xgrid2HostKeyAction;

/* Maps a game-window key press to the host action it triggers. Repeats and
 * modified normal shortcuts are ignored; Alt+Enter toggles fullscreen. */
Xgrid2HostKeyAction xgrid2_host_key_action(Xgrid2HostKey key, bool ctrl,
                                           bool alt, bool gui, bool repeat);

#ifdef __cplusplus
}
#endif

#endif /* XGRID2_HOTKEYS_H */
