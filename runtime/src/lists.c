#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

static void destroy_list(void *object)
{
    chi_list *list = object;
    if (list->release_element)
    {
        for (int64_t i = 0; i < list->length; i++)
        { list->release_element(list->elements + (size_t)(i * list->element_size)); }
    }
    if (chi_leak_tracing_active) { return; }
    free(list->elements);
}

chi_list *chi_list_new(int64_t size, chi_value_fn retain, chi_value_fn release)
{
    if (size < 0) { chi_trap("invalid element size", 20); }
    chi_list *list = chi_alloc((int64_t)(sizeof(chi_list) - sizeof(chi_header)), destroy_list);
    list->element_size = size;
    list->retain_element = retain;
    list->release_element = release;
    return list;
}

int64_t chi_list_length(chi_list *list) { return list->length; }

static void reserve(chi_list *list, int64_t count)
{
    if (count <= list->capacity) { return; }
    int64_t storage_size = list->element_size == 0 ? 1 : list->element_size;
    if (count < 0 || (uint64_t)count > SIZE_MAX / (uint64_t)storage_size)
    { chi_trap("list size overflow", 18); }
    int64_t capacity = list->capacity;
    if (capacity < 4) { capacity = 4; }
    while (capacity < count)
    {
        if (capacity > INT64_MAX / 2) { capacity = count; break; }
        capacity *= 2;
    }
    if ((uint64_t)capacity > SIZE_MAX / (uint64_t)storage_size) { capacity = count; }
    unsigned char *elements = realloc(list->elements, (size_t)capacity * (size_t)storage_size);
    if (!elements) { chi_trap("out of memory", 13); }
    list->elements = elements;
    list->capacity = capacity;
}

void chi_list_unique(chi_list **place)
{
    chi_list *list = *place;
    if (list->header.references == 1) { return; }
    chi_list *copy = chi_list_new(list->element_size, list->retain_element, list->release_element);
    reserve(copy, list->length);
    if (list->length != 0 && list->element_size != 0)
    { memcpy(copy->elements, list->elements, (size_t)list->length * (size_t)list->element_size); }
    copy->length = list->length;
    if (copy->retain_element)
    {
        for (int64_t i = 0; i < copy->length; i++)
        { copy->retain_element(copy->elements + (size_t)(i * copy->element_size)); }
    }
    chi_release(list);
    *place = copy;
}

void *chi_list_at(chi_list *list, int64_t index)
{
    if (index < 0 || index >= list->length) { chi_trap("list index out of range", 23); }
    return list->elements + (size_t)(index * list->element_size);
}

void chi_list_insert(chi_list **place, int64_t index, void *element)
{
    chi_list *list = *place;
    if (index < 0 || index > list->length) { chi_trap("list index out of range", 23); }
    if (list->length == INT64_MAX) { chi_trap("list size overflow", 18); }
    chi_list_unique(place);
    list = *place;
    reserve(list, list->length + 1);
    unsigned char *target = list->elements + (size_t)(index * list->element_size);
    if (list->element_size != 0)
    {
        memmove(target + list->element_size, target, (size_t)(list->length - index) * (size_t)list->element_size);
        memcpy(target, element, (size_t)list->element_size);
    }
    if (list->retain_element) { list->retain_element(target); }
    list->length++;
}

void chi_list_push(chi_list **place, void *element) { chi_list_insert(place, (*place)->length, element); }

/* Appends every element of `items`, which may be the list itself. */
void chi_list_append(chi_list **place, chi_list *items)
{
    int64_t count = items->length;
    if (count == 0) { return; }
    if ((*place)->length > INT64_MAX - count) { chi_trap("list size overflow", 18); }
    chi_list_unique(place);
    chi_list *list = *place;
    reserve(list, list->length + count);
    /* After reserve, a list appended to itself reads from its new storage. */
    unsigned char *source = items == list ? list->elements : items->elements;
    unsigned char *target = list->elements + (size_t)(list->length * list->element_size);
    if (list->element_size != 0) { memcpy(target, source, (size_t)count * (size_t)list->element_size); }
    if (list->retain_element)
    {
        for (int64_t i = 0; i < count; i++) { list->retain_element(target + (size_t)(i * list->element_size)); }
    }
    list->length += count;
}

/* The integers of a range, `first..<last` or `first..=last`, as a list. */
chi_list *chi_range_list(int64_t first, int64_t last, int32_t inclusive)
{
    chi_list *list = chi_list_new((int64_t)sizeof(int64_t), NULL, NULL);
    if (inclusive ? last < first : last <= first) { return list; }
    int64_t end = inclusive ? last : last - 1;
    if ((uint64_t)end - (uint64_t)first >= (uint64_t)INT64_MAX) { chi_trap("list size overflow", 18); }
    reserve(list, end - first + 1);
    for (int64_t value = first;; value++)
    {
        ((int64_t *)list->elements)[list->length++] = value;
        if (value == end) { break; }
    }
    return list;
}

/* A new list holding the elements of `left` and then those of `right`. */
chi_list *chi_list_concat(chi_list *left, chi_list *right)
{
    if (left->length > INT64_MAX - right->length) { chi_trap("list size overflow", 18); }
    chi_list *result = chi_list_new(left->element_size, left->retain_element, left->release_element);
    reserve(result, left->length + right->length);
    chi_list_append(&result, left);
    chi_list_append(&result, right);
    return result;
}

void chi_list_remove(chi_list **place, int64_t index, void *result)
{
    (void)chi_list_at(*place, index);
    chi_list_unique(place);
    chi_list *list = *place;
    unsigned char *target = chi_list_at(list, index);
    /* Transfer ownership to the result before shifting the remaining elements. */
    if (list->element_size != 0)
    {
        memcpy(result, target, (size_t)list->element_size);
        memmove(target, target + list->element_size, (size_t)(list->length - index - 1) * (size_t)list->element_size);
    }
    list->length--;
}

void chi_list_clear(chi_list **place)
{
    chi_list_unique(place);
    chi_list *list = *place;
    if (list->release_element)
    {
        for (int64_t i = 0; i < list->length; i++)
        { list->release_element(list->elements + (size_t)(i * list->element_size)); }
    }
    list->length = 0;
}

void chi_list_set(chi_list **place, int64_t index, void *element)
{
    (void)chi_list_at(*place, index);
    chi_list_unique(place);
    chi_list *list = *place;
    void *target = chi_list_at(list, index);
    if (list->release_element) { list->release_element(target); }
    if (list->element_size != 0) { memcpy(target, element, (size_t)list->element_size); }
    if (list->retain_element) { list->retain_element(target); }
}

/* A u8[] holding a copy of `length` bytes. */
chi_list *chi_bytes_new(const void *bytes, int64_t length)
{
    chi_list *list = chi_list_new(1, NULL, NULL);
    if (length > 0)
    {
        reserve(list, length);
        memcpy(list->elements, bytes, (size_t)length);
        list->length = length;
    }
    return list;
}

chi_list *chi_list_slice(chi_list *list, int64_t from, int64_t to)
{
    if (from < 0 || to < from || to > list->length) { chi_trap("list slice out of range", 23); }
    chi_list *copy = chi_list_new(list->element_size, list->retain_element, list->release_element);
    for (int64_t i = from; i < to; i++) { chi_list_push(&copy, chi_list_at(list, i)); }
    return copy;
}

void chi_string_value_retain(void *value) { chi_retain(*(chi_string **)value); }
void chi_string_value_release(void *value) { chi_release(*(chi_string **)value); }

static int64_t program_argc;
static char **program_argv;
void chi_runtime_set_args(int64_t argc, char **argv) { program_argc = argc; program_argv = argv; }
chi_list *chi_args(void)
{
    chi_list *args = chi_list_new((int64_t)sizeof(chi_string *), chi_string_value_retain, chi_string_value_release);
    for (int64_t i = 1; i < program_argc; i++)
    {
        chi_string *text = chi_string_new_lossy(program_argv[i], (int64_t)strlen(program_argv[i]));
        chi_list_push(&args, &text);
        chi_release(text);
    }
    return args;
}
