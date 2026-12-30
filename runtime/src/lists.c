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
    if (chi_leak_tracer) { return; }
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

/* Makes sure that the list is nobody else's and has room for one more element, which the caller then puts there. */
void chi_list_room(chi_list **place)
{
    if ((*place)->length == INT64_MAX) { chi_trap("list size overflow", 18); }
    chi_list_unique(place);
    reserve(*place, (*place)->length + 1);
}
/* Room for this many elements in a new list. */
void chi_list_reserve(chi_list *list, int64_t count)
{
    if (count <= list->capacity || list->element_size == 0 || (uint64_t)count > SIZE_MAX / (uint64_t)list->element_size) { return; }
    unsigned char *elements = realloc(list->elements, (size_t)count * (size_t)list->element_size);
    if (!elements) { chi_trap("out of memory", 13); }
    list->elements = elements;
    list->capacity = count;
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

void chi_list_push(chi_list **place, void *element)
{
    chi_list *list = *place;
    /* A shared list, or one with no room left, takes the longer way. */
    if (list->header.references != 1 || list->length >= list->capacity) { chi_list_insert(place, list->length, element); return; }
    unsigned char *target = list->elements + (size_t)(list->length * list->element_size);
    /* The usual sizes are single moves; for others, the C library's copy is called. */
    switch (list->element_size)
    {
        case 0: break;
        case 1: *target = *(unsigned char *)element; break;
        case 8: memcpy(target, element, 8); break;
        case 16: memcpy(target, element, 16); break;
        default: memcpy(target, element, (size_t)list->element_size); break;
    }
    if (list->retain_element) { list->retain_element(target); }
    list->length++;
}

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

/* Stable merge sorts: runs of 16 items sorted by insertion, then merged in rounds between `items`
   and `spare`. `AFTER(a, b)` is true when b must come before a; ties keep their order. Returns
   whichever buffer holds the result. */
#define CHI_MERGE_SORT(NAME, ITEM, CONTEXT, AFTER) \
static ITEM *NAME(ITEM *items, ITEM *spare, int64_t count, CONTEXT context) \
{ \
    for (int64_t start = 0; start < count; start += 16) \
    { \
        int64_t end = start + 16 < count ? start + 16 : count; \
        for (int64_t i = start + 1; i < end; i++) \
        { \
            ITEM item = items[i]; \
            int64_t j = i; \
            while (j > start && AFTER(items[j - 1], item)) { items[j] = items[j - 1]; j--; } \
            items[j] = item; \
        } \
    } \
    for (int64_t width = 16; width < count; width *= 2) \
    { \
        for (int64_t start = 0; start < count; start += 2 * width) \
        { \
            int64_t middle = start + width < count ? start + width : count; \
            int64_t end = start + 2 * width < count ? start + 2 * width : count; \
            int64_t left = start, right = middle, out = start; \
            while (left < middle && right < end) \
            { spare[out++] = AFTER(items[left], items[right]) ? items[right++] : items[left++]; } \
            while (left < middle) { spare[out++] = items[left++]; } \
            while (right < end) { spare[out++] = items[right++]; } \
        } \
        ITEM *swap = items; items = spare; spare = swap; \
    } \
    return items; \
}

typedef struct { const unsigned char *keys; size_t size; int32_t (*compare)(const void *, const void *); int descending; } chi_sort_context;
#define CHI_AFTER_GENERIC(a, b) (context->descending \
    ? context->compare(context->keys + (size_t)(a) * context->size, context->keys + (size_t)(b) * context->size) < 0 \
    : context->compare(context->keys + (size_t)(a) * context->size, context->keys + (size_t)(b) * context->size) > 0)
#define CHI_AFTER_VALUE(a, b) (context ? (a) < (b) : (a) > (b))
#define CHI_AFTER_KEY(a, b) (context ? (a).key < (b).key : (a).key > (b).key)
typedef struct { int64_t key; int64_t position; } chi_sort_signed;
typedef struct { uint64_t key; int64_t position; } chi_sort_unsigned;
typedef struct { double key; int64_t position; } chi_sort_float;
CHI_MERGE_SORT(sort_positions, int64_t, const chi_sort_context *, CHI_AFTER_GENERIC)
CHI_MERGE_SORT(sort_signed_values, int64_t, int, CHI_AFTER_VALUE)
CHI_MERGE_SORT(sort_unsigned_values, uint64_t, int, CHI_AFTER_VALUE)
CHI_MERGE_SORT(sort_float_values, double, int, CHI_AFTER_VALUE)
CHI_MERGE_SORT(sort_signed_keys, chi_sort_signed, int, CHI_AFTER_KEY)
CHI_MERGE_SORT(sort_unsigned_keys, chi_sort_unsigned, int, CHI_AFTER_KEY)
CHI_MERGE_SORT(sort_float_keys, chi_sort_float, int, CHI_AFTER_KEY)

/* Sorts a list it owns alone (`sorted()`, `sortBy()`), stably, by `keys`: the list itself, or
   one key per element. `kind` says when keys are 64-bit numbers, compared inline: 1 signed,
   2 unsigned, 3 float; otherwise `compare` orders two keys. Elements are moved, never copied,
   so no reference counts change (21.2). */
void chi_list_sort(chi_list *list, chi_list *keys, int32_t (*compare)(const void *, const void *), int32_t descending, int32_t kind)
{
    int64_t count = list->length;
    if (count < 2) { return; }
    size_t size = (size_t)list->element_size;
    if (kind != 0 && keys == list && size == 8)
    {
        /* Numbers sorted by their own value: sort them where they are. */
        void *spare = malloc((size_t)count * 8);
        if (!spare) { chi_trap("out of memory", 13); }
        void *result = kind == 1 ? (void *)sort_signed_values((int64_t *)list->elements, spare, count, descending)
            : kind == 2 ? (void *)sort_unsigned_values((uint64_t *)list->elements, spare, count, descending)
            : (void *)sort_float_values((double *)list->elements, spare, count, descending);
        if (result == spare) { free(list->elements); list->elements = spare; list->capacity = count; }
        else { free(spare); }
        return;
    }
    int64_t *order = malloc((size_t)count * sizeof(int64_t));
    if (!order) { chi_trap("out of memory", 13); }
    if (kind != 0)
    {
        /* Pairs of a key and where its element is, sorted together without calls. */
        size_t pair = sizeof(chi_sort_signed);
        unsigned char *pairs = malloc((size_t)count * pair), *spare = malloc((size_t)count * pair);
        if (!pairs || !spare) { chi_trap("out of memory", 13); }
        for (int64_t i = 0; i < count; i++)
        {
            memcpy(pairs + (size_t)i * pair, keys->elements + (size_t)i * 8, 8);
            memcpy(pairs + (size_t)i * pair + 8, &i, 8);
        }
        unsigned char *result = kind == 1 ? (unsigned char *)sort_signed_keys((chi_sort_signed *)pairs, (chi_sort_signed *)spare, count, descending)
            : kind == 2 ? (unsigned char *)sort_unsigned_keys((chi_sort_unsigned *)pairs, (chi_sort_unsigned *)spare, count, descending)
            : (unsigned char *)sort_float_keys((chi_sort_float *)pairs, (chi_sort_float *)spare, count, descending);
        for (int64_t i = 0; i < count; i++) { memcpy(&order[i], result + (size_t)i * pair + 8, 8); }
        free(pairs);
        free(spare);
    }
    else
    {
        int64_t *spare = malloc((size_t)count * sizeof(int64_t));
        if (!spare) { chi_trap("out of memory", 13); }
        for (int64_t i = 0; i < count; i++) { order[i] = i; }
        chi_sort_context context = { keys->elements, (size_t)keys->element_size, compare, descending };
        int64_t *result = sort_positions(order, spare, count, &context);
        if (result == spare) { free(order); order = spare; }
        else { free(spare); }
    }
    if (size != 0)
    {
        unsigned char *sorted = malloc((size_t)count * size);
        if (!sorted) { chi_trap("out of memory", 13); }
        for (int64_t i = 0; i < count; i++) { memcpy(sorted + (size_t)i * size, list->elements + (size_t)order[i] * size, size); }
        free(list->elements);
        list->elements = sorted;
        list->capacity = count;
    }
    free(order);
}

/* The integers of a range, `first..<last` or `first..=last`, as a list. */
int64_t chi_range_length(int64_t first, int64_t last, int32_t inclusive)
{
    if (inclusive ? last < first : last <= first) { return 0; }
    uint64_t length = (uint64_t)last - (uint64_t)first;
    if (length > INT64_MAX - 1) { chi_trap("range size overflow", 19); }
    return (int64_t)length + (inclusive ? 1 : 0);
}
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
/* A list of `count` elements of plain data, for the caller to fill in at `elements`. */
chi_list *chi_list_unfilled(int64_t count, int64_t size, void **elements)
{
    chi_list *list = chi_list_new(size, NULL, NULL);
    reserve(list, count);
    list->length = count;
    *elements = list->elements;
    return list;
}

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

/* A list of bytes that takes over memory from malloc, which can have been made larger than needed. */
chi_list *chi_bytes_adopt(unsigned char *bytes, int64_t length)
{
    chi_list *list = chi_list_new(1, NULL, NULL);
    if (length == 0) { free(bytes); return list; }
    unsigned char *fitting = realloc(bytes, (size_t)length);
    list->elements = fitting ? fitting : bytes;
    list->length = list->capacity = length;
    return list;
}

chi_list *chi_list_slice(chi_list *list, int64_t from, int64_t to)
{
    if (from < 0 || to < from || to > list->length) { chi_trap("list slice out of range", 23); }
    chi_list *copy = chi_list_new(list->element_size, list->retain_element, list->release_element);
    if (from == to) { return copy; }
    reserve(copy, to - from);
    if (list->element_size != 0)
    { memcpy(copy->elements, list->elements + (size_t)(from * list->element_size), (size_t)(to - from) * (size_t)list->element_size); }
    copy->length = to - from;
    if (copy->retain_element)
    {
        for (int64_t i = 0; i < copy->length; i++) { copy->retain_element(copy->elements + (size_t)(i * copy->element_size)); }
    }
    return copy;
}

void chi_string_value_retain(void *value) { chi_retain(*(chi_string **)value); }
void chi_string_value_release(void *value) { chi_release(*(chi_string **)value); }

static int64_t program_argc;
static char **program_argv;
/* Arguments the program's own arguments start after: 1 for a test program's test number. */
static int64_t program_skipped;
void chi_runtime_set_args(int64_t argc, char **argv) { program_argc = argc; program_argv = argv; }
const char *chi_runtime_program_name(void) { return program_argc > 0 && program_argv ? program_argv[0] : NULL; }
int64_t chi_test_index(void)
{
    if (program_argc < 2 || !program_argv || program_skipped) { return -1; }
    char *end = NULL;
    long long index = strtoll(program_argv[1], &end, 10);
    if (end == program_argv[1] || *end != 0 || index < 0) { return -1; }
    program_skipped = 1;
    return (int64_t)index;
}
chi_list *chi_args(void)
{
    chi_list *args = chi_list_new((int64_t)sizeof(chi_string *), chi_string_value_retain, chi_string_value_release);
    for (int64_t i = 1 + program_skipped; i < program_argc; i++)
    {
        chi_string *text = chi_string_new_lossy(program_argv[i], (int64_t)strlen(program_argv[i]));
        chi_list_push(&args, &text);
        chi_release(text);
    }
    return args;
}
