/*
 * Stands in for libusb-1.0 so the DPF driver can be tested without a display.
 * Built as a shared library and loaded with LD_PRELOAD; see dpf-ports.sh and
 * dpf-unplug.sh.
 *
 * FAKE_USB lists the connected devices in the order libusb reports them,
 * separated by spaces. Each is a USB path such as 1-5 or 2-1.4, optionally
 * with one letter in front:
 *   x  some other USB device, not an AX206 display
 *   e  its descriptor can't be read
 *   n  an AX206 display whose port libusb doesn't know
 *   o  an AX206 display that can't be opened
 *   d  an AX206 display that doesn't answer when asked for its size
 *
 * FAKE_USB_DIR gets a <path>.log per display with the backlight commands and
 * picture transfers it received, and a <path>.lock that makes a claimed
 * display busy for other processes, as the kernel does.
 *
 * A test can create these files there while a process runs:
 *   <path>.unplugged  the display is unplugged while this exists. A handle that
 *                     noticed stays dead after a replug, as with the kernel.
 *   <path>.glitch     holds a libusb error code. The next transfer fails with it
 *                     and removes the file; the display stays connected.
 *
 * Whatever is still open or allocated at exit is reported as "LEAK".
 */

#include <fcntl.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <unistd.h>

#ifdef HAVE_LIBUSB_H
#include <libusb.h>
#else
#include <libusb-1.0/libusb.h>
#endif

#define MAX_DEVICES 16

struct libusb_device {
    char kind;
    char path[64];
    uint8_t bus;
    uint8_t ports[7];
    int depth;
};

struct libusb_device_handle {
    libusb_device *dev;
    int lock;
    int asked_size;
    int gone;
};

static struct libusb_device devices[MAX_DEVICES];
static int device_count;
static int contexts, lists, handles;

static void record(const libusb_device * dev, const char *format, ...)
{
    char name[512];
    va_list args;
    snprintf(name, sizeof(name), "%s/%s.log", getenv("FAKE_USB_DIR"), dev->path);
    FILE *f = fopen(name, "a");
    if (f == NULL)
        return;
    va_start(args, format);
    vfprintf(f, format, args);
    va_end(args);
    fclose(f);
}

static FILE *open_marker(const libusb_device * dev, const char *kind, char name[512])
{
    snprintf(name, 512, "%s/%s.%s", getenv("FAKE_USB_DIR"), dev->path, kind);
    return fopen(name, "r");
}

static int is_unplugged(const libusb_device * dev)
{
    char name[512];
    FILE *f = open_marker(dev, "unplugged", name);
    if (f == NULL)
        return 0;
    fclose(f);
    return 1;
}

/* Returns the error a test asked for, once, or 0. */
static int take_glitch(const libusb_device * dev)
{
    char name[512];
    int code = 0;
    FILE *f = open_marker(dev, "glitch", name);
    if (f == NULL)
        return 0;
    if (fscanf(f, "%d", &code) != 1)
        code = LIBUSB_ERROR_OTHER;
    fclose(f);
    unlink(name);
    return code;
}

__attribute__((constructor))
static void plug_in(void)
{
    const char *env = getenv("FAKE_USB");
    char *list = strdup(env ? env : "");
    char *save = NULL;
    for (char *item = strtok_r(list, " ", &save); item && device_count < MAX_DEVICES; item = strtok_r(NULL, " ", &save)) {
        libusb_device *dev = &devices[device_count++];
        dev->kind = ' ';
        if (*item < '0' || *item > '9')
            dev->kind = *item++;
        snprintf(dev->path, sizeof(dev->path), "%s", item);
        dev->bus = strtol(item, &item, 10);
        while (*item && dev->depth < 7)
            dev->ports[dev->depth++] = strtol(item + 1, &item, 10);
    }
    free(list);
}

__attribute__((destructor))
static void report_leaks(void)
{
    if (contexts || lists || handles)
        fprintf(stderr, "LEAK contexts=%d lists=%d handles=%d\n", contexts, lists, handles);
}

int libusb_init(libusb_context ** ctx)
{
    (void) ctx;
    contexts++;
    return 0;
}

void libusb_exit(libusb_context * ctx)
{
    (void) ctx;
    contexts--;
}

ssize_t libusb_get_device_list(libusb_context * ctx, libusb_device *** list)
{
    (void) ctx;
    if (getenv("FAKE_USB_LIST_FAILS"))
        return LIBUSB_ERROR_NO_MEM;
    *list = calloc(device_count + 1, sizeof(**list));
    int count = 0;
    for (int i = 0; i < device_count; i++)
        if (!is_unplugged(&devices[i]))
            (*list)[count++] = &devices[i];
    lists++;
    return count;
}

void libusb_free_device_list(libusb_device ** list, int unref)
{
    (void) unref;
    free(list);
    lists--;
}

int libusb_get_device_descriptor(libusb_device * dev, struct libusb_device_descriptor *desc)
{
    if (dev->kind == 'e')
        return LIBUSB_ERROR_IO;
    memset(desc, 0, sizeof(*desc));
    desc->idVendor = dev->kind == 'x' ? 0x1d6b : 0x1908;
    desc->idProduct = 0x0102;
    return 0;
}

uint8_t libusb_get_bus_number(libusb_device * dev)
{
    return dev->bus;
}

int libusb_get_port_numbers(libusb_device * dev, uint8_t * ports, int size)
{
    if (dev->kind == 'n')
        return 0;
    if (size < dev->depth)
        return LIBUSB_ERROR_OVERFLOW;
    memcpy(ports, dev->ports, dev->depth);
    return dev->depth;
}

int libusb_open(libusb_device * dev, libusb_device_handle ** handle)
{
    if (dev->kind == 'o')
        return LIBUSB_ERROR_ACCESS;
    *handle = calloc(1, sizeof(**handle));
    (*handle)->dev = dev;
    (*handle)->lock = -1;
    handles++;
    return 0;
}

void libusb_close(libusb_device_handle * handle)
{
    if (handle->lock != -1)
        close(handle->lock);
    free(handle);
    handles--;
}

int libusb_claim_interface(libusb_device_handle * handle, int interface)
{
    char name[512];
    (void) interface;
    snprintf(name, sizeof(name), "%s/%s.lock", getenv("FAKE_USB_DIR"), handle->dev->path);
    handle->lock = open(name, O_CREAT | O_RDWR | O_CLOEXEC, 0600);
    return flock(handle->lock, LOCK_EX | LOCK_NB) == 0 ? 0 : LIBUSB_ERROR_BUSY;
}

int libusb_release_interface(libusb_device_handle * handle, int interface)
{
    (void) interface;
    return flock(handle->lock, LOCK_UN);
}

/* The display's side of the protocol in wrap_scsi(). */
int libusb_bulk_transfer(libusb_device_handle * handle, unsigned char endpoint, unsigned char *data, int length,
                         int *transferred, unsigned int timeout)
{
    (void) timeout;
    *transferred = 0;

    if (!handle->gone && is_unplugged(handle->dev)) {
        handle->gone = 1;
        record(handle->dev, "gone\n");
    }
    if (handle->gone)
        return LIBUSB_ERROR_NO_DEVICE;

    int glitch = take_glitch(handle->dev);
    if (glitch) {
        record(handle->dev, "glitch %d\n", glitch);
        return glitch;
    }
    *transferred = length;

    if (!(endpoint & LIBUSB_ENDPOINT_IN)) {
        if (length != 31 || memcmp(data, "USBC", 4) != 0) {
            record(handle->dev, "picture %d\n", length);
            return 0;
        }
        const unsigned char *cmd = data + 15;
        handle->asked_size = cmd[5] == 2;
        if (cmd[5] == 6 && cmd[6] == 0x01)
            record(handle->dev, "backlight %d\n", cmd[9]);
        return 0;
    }

    memset(data, 0, length);
    if (length == 13) {
        memcpy(data, "USBS", 4);
        if (handle->asked_size && handle->dev->kind == 'd')
            data[12] = 1;
    } else if (length == 5) {
        data[0] = 320 & 0xff;
        data[1] = 320 >> 8;
        data[2] = 480 & 0xff;
        data[3] = 480 >> 8;
    }
    return 0;
}
