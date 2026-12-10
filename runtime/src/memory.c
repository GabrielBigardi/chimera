#include "chi_runtime.h"

#include <stdlib.h>

#ifdef CHI_TEST_LIFETIME_CHECKS
static int64_t live_objects;
#endif

int64_t chi_live_objects(void)
{
#ifdef CHI_TEST_LIFETIME_CHECKS
    return live_objects;
#else
    return -1;
#endif
}

void *chi_alloc(int64_t size, chi_value_fn destroy)
{
    if (size < 0 || (uint64_t)size > SIZE_MAX - sizeof(chi_header))
    {
        chi_trap("allocation size overflow", 24);
    }
    chi_header *header = calloc(1, sizeof(chi_header) + (size_t)size);
    if (!header) { chi_trap("out of memory", 13); }
    header->references = 1;
    header->destroy = destroy;
#ifdef CHI_TEST_LIFETIME_CHECKS
    live_objects++;
#endif
    return header;
}

void *chi_data(void *object)
{
    return (chi_header *)object + 1;
}

void chi_retain(void *object)
{
    if (!object) { return; }
    chi_header *header = object;
    if (header->references < 0) { return; }
    if (header->references == INT64_MAX) { chi_trap("reference count overflow", 24); }
    header->references++;
}

void chi_release(void *object)
{
    if (!object) { return; }
    chi_header *header = object;
    if (header->references < 0) { return; }
    if (--header->references == 0)
    {
        /* Retains and releases of the object during its own destruction are ignored. */
        header->references = -2;
        if (header->destroy) { header->destroy(object); }
        free(header);
#ifdef CHI_TEST_LIFETIME_CHECKS
        live_objects--;
#endif
    }
}
