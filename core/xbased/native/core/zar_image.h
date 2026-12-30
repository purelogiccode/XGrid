/*
 * xbased native core - ZArchive disc images (zar_image.c).
 *
 * An open ZArchive is read through the shared XGrid reader
 * (core/xgrid-core/block/xgrid-zar-image.c): entry-form archives expose
 * their largest .iso entry and file-tree archives synthesize an XDVDFS
 * volume in memory. Registered by the disc's descriptor so xdvdfs.c can
 * read it like a CHD or CCI image.
 */
#ifndef NATIVE_CORE_ZAR_IMAGE_H
#define NATIVE_CORE_ZAR_IMAGE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Registers an open descriptor as a ZArchive. False when it is not one. */
bool nc_zar_attach(int fd);
void nc_zar_detach(int fd);
/* fd registered as a ZArchive */
bool nc_zar_is(int fd);
/* The mapped game image's bytes (0: not a ZArchive). Any thread. */
uint64_t nc_zar_size(int fd);
/* len bytes of the mapped image at off; false past the end or unreadable. */
bool nc_zar_read(int fd, void *buf, size_t len, uint64_t off);

#ifdef __cplusplus
}
#endif

#endif /* NATIVE_CORE_ZAR_IMAGE_H */
