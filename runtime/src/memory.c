#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

/* Objects allocated and not yet freed, for the leak report (leaks.c). */
static int64_t live_objects;

int64_t chi_live_objects(void) { return live_objects; }

/* Memory for objects. Small ones come from lists of free blocks, one list per size, carved from
   64 KiB slabs: freeing one puts it back on its list, so allocating again takes a few
   instructions, and programs that make and drop many objects don't wear down the system's heap.
   Larger ones use malloc. Each block starts with 8 bytes holding its size, which gives its size
   class too, before the object's header. Objects are made and freed with the baton held, so the lists need no lock.
   Memory on the lists is kept for reuse, not given back to the system. */
enum { block_prefix = 8, slab_size = 65536, size_classes = 12 };
static const size_t class_sizes[size_classes] = { 32, 48, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
static void *free_blocks[size_classes];
static unsigned char *slab_next[size_classes];
static size_t slab_left[size_classes];

typedef struct { size_t size; } block_head;
enum { large_block = size_classes };

/* The smallest size class that holds `total` bytes, by sixteenths: (total + 15) / 16. A block's
   own size gives its class the same way, since class sizes are multiples of 16. */
static const unsigned char class_by_sixteenths[21] = { 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 11, 11 };
static size_t class_of(size_t total) { return total <= 320 ? class_by_sixteenths[(total + 15) / 16] : large_block; }

static unsigned char *block_alloc(size_t total)
{
    size_t size_class = class_of(total);
    unsigned char *block;
    if (size_class == large_block)
    {
        block = malloc(total);
        if (!block) { chi_trap("out of memory", 13); }
        ((block_head *)block)->size = total;
    }
    else if (free_blocks[size_class])
    {
        block = free_blocks[size_class];
        free_blocks[size_class] = *(void **)block;
        ((block_head *)block)->size = class_sizes[size_class];
    }
    else
    {
        size_t size = class_sizes[size_class];
        if (slab_left[size_class] < size)
        {
            slab_next[size_class] = malloc(slab_size);
            if (!slab_next[size_class]) { chi_trap("out of memory", 13); }
            slab_left[size_class] = slab_size;
        }
        block = slab_next[size_class];
        slab_next[size_class] += size;
        slab_left[size_class] -= size;
        ((block_head *)block)->size = size;
    }
    return block;
}

static void block_free(unsigned char *block)
{
    size_t size_class = class_of(((block_head *)block)->size);
    if (size_class == large_block) { free(block); return; }
    *(void **)block = free_blocks[size_class];
    free_blocks[size_class] = block;
}

void *chi_alloc(int64_t size, chi_value_fn destroy)
{
    if (size < 0 || (uint64_t)size > SIZE_MAX - sizeof(chi_header) - block_prefix)
    {
        chi_trap("allocation size overflow", 24);
    }
    size_t used = sizeof(chi_header) + (size_t)size;
    unsigned char *block = block_alloc(block_prefix + used);
    chi_header *header = (chi_header *)(block + block_prefix);
    memset(header, 0, used);
    header->references = 1;
    header->destroy = destroy;
    live_objects++;
    return header;
}

/* An object of `size` bytes, header included, in memory from malloc that has its contents after the first 8 bytes. It must be
   too large for the lists. */
void *chi_object_adopt(void *memory, size_t size)
{
    unsigned char *block = realloc(memory, block_prefix + size);
    if (!block) { block = memory; }
    ((block_head *)block)->size = block_prefix + size;
    chi_header *header = (chi_header *)(block + block_prefix);
    header->references = 1;
    header->destroy = NULL;
    live_objects++;
    return header;
}

/* How many bytes the object, header included, can grow to without moving. */
size_t chi_object_capacity(void *object)
{
    return ((block_head *)((unsigned char *)object - block_prefix))->size - block_prefix;
}

/* The object moved, if needed, to room for `size` bytes, header included; its contents are kept. */
void *chi_object_resize(void *object, size_t size)
{
    if (size <= chi_object_capacity(object)) { return object; }
    unsigned char *old = (unsigned char *)object - block_prefix;
    unsigned char *block;
    if (class_of(((block_head *)old)->size) == large_block)
    {
        block = realloc(old, block_prefix + size);
        if (!block) { chi_trap("out of memory", 13); }
        ((block_head *)block)->size = block_prefix + size;
        return block + block_prefix;
    }
    block = block_alloc(block_prefix + size);
    memcpy(block + block_prefix, object, chi_object_capacity(object));
    block_free(old);
    return block + block_prefix;
}

/* The object, which was made larger than it needs to be, with room for `size` bytes, header included. */
void *chi_object_trim(void *object, size_t size)
{
    unsigned char *old = (unsigned char *)object - block_prefix;
    size_t used = ((block_head *)old)->size;
    if (class_of(used) != large_block || class_of(block_prefix + size) != large_block || used - size < used / 4) { return object; }
    unsigned char *block = realloc(old, block_prefix + size);
    if (!block) { return object; }
    ((block_head *)block)->size = block_prefix + size;
    return block + block_prefix;
}

void (*chi_leak_tracer)(void *object);
void (*chi_leak_reporter)(void);

void *chi_data(void *object)
{
    return (chi_header *)object + 1;
}

void chi_retain(void *object)
{
    if (!object) { return; }
    chi_header *header = object;
    if (header->references < 0 || chi_leak_tracer) { return; }
    if (header->references == INT64_MAX) { chi_trap("reference count overflow", 24); }
    header->references++;
}

void chi_release(void *object)
{
    if (!object) { return; }
    chi_header *header = object;
    if (header->references < 0) { return; }
    /* While the leak report traces references, releasing only records them. */
    if (chi_leak_tracer) { chi_leak_tracer(object); return; }
    if (--header->references == 0)
    {
        /* Retains and releases of the object during its own destruction are ignored. */
        header->references = -2;
        if (header->destroy) { header->destroy(object); }
        block_free((unsigned char *)header - block_prefix);
        live_objects--;
    }
}
