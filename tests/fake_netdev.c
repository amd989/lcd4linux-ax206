/*
 * Stands in for /proc/net/dev so the netdev plugin can be tested with any
 * number of interfaces. Built as a shared library and loaded with LD_PRELOAD;
 * see netdev.sh.
 *
 * FAKE_NETDEV        the file to read instead of /proc/net/dev
 * FAKE_NETDEV_SEEKS  0 makes every seek fail, as on Linux kernels where
 *                    /proc/net files can't be rewound
 */

#define _GNU_SOURCE
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

static ssize_t fake_read(void *cookie, char *buf, size_t size)
{
    return read((int) (intptr_t) cookie, buf, size);
}

static int fake_seek(void *cookie, off64_t * offset, int whence)
{
    off_t pos;

    if (strcmp(getenv("FAKE_NETDEV_SEEKS"), "0") == 0) {
        errno = ESPIPE;
        return -1;
    }
    pos = lseek((int) (intptr_t) cookie, *offset, whence);
    if (pos < 0)
        return -1;
    *offset = pos;
    return 0;
}

static int fake_close(void *cookie)
{
    return close((int) (intptr_t) cookie);
}

static FILE *open_file(const char *name, const char *path, const char *mode)
{
    FILE *(*real) (const char *, const char *);
    cookie_io_functions_t io = {.read = fake_read,.seek = fake_seek,.close = fake_close };
    int fd;

    if (strcmp(path, "/proc/net/dev") != 0) {
        *(void **) &real = dlsym(RTLD_NEXT, name);
        return real(path, mode);
    }
    fd = open(getenv("FAKE_NETDEV"), O_RDONLY);
    if (fd < 0)
        return NULL;
    return fopencookie((void *) (intptr_t) fd, mode, io);
}

FILE *fopen(const char *path, const char *mode)
{
    return open_file("fopen", path, mode);
}

FILE *fopen64(const char *path, const char *mode)
{
    return open_file("fopen64", path, mode);
}

/* lets the test see each answer as soon as it is printed */
__attribute__ ((constructor))
static void init(void)
{
    setvbuf(stdout, NULL, _IOLBF, 0);
}
