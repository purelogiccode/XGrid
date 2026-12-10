/*
 * XGrid host OpenGL contract.
 *
 * SPDX-License-Identifier: GPL-2.0-or-later
 *
 * The NV2A renderer resolves host GL entry points through this interface
 * instead of including SDL or another window-system SDK.
 */

#ifndef XGRID_HOST_GL_H
#define XGRID_HOST_GL_H

#ifdef __cplusplus
extern "C" {
#endif

/** A host GL entry point. */
typedef void (*XGridHostGLProc)(void);

/** Resolves a GL entry point on the current host, or NULL. */
XGridHostGLProc xgrid_host_gl_get_proc_address(const char *name);

#ifdef __cplusplus
}
#endif

#endif /* XGRID_HOST_GL_H */
