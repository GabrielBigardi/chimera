#include "chi_runtime.h"

#include <inttypes.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* Class objects start with a hidden word, which points at their chi_object_extra once they need
   a weak cell or a lock; debug builds add a second, for the leak report (leaks.c). A weak
   reference points at the cell, which the object clears when freed (14.5). */
typedef struct chi_weak_cell
{
    chi_header header;
    void *target;
} chi_weak_cell;

chi_object_extra *chi_object_extra_of(void *object)
{
    void **data = chi_data(object);
    if (!data[0])
    {
        data[0] = calloc(1, sizeof(chi_object_extra));
        if (!data[0]) { chi_trap("out of memory", 13); }
    }
    return data[0];
}

void *chi_weak_of(void *object)
{
    if (!object) { return NULL; }
    chi_object_extra *extra = chi_object_extra_of(object);
    chi_weak_cell *cell = extra->cell;
    if (!cell)
    {
        cell = chi_alloc((int64_t)sizeof(void *), NULL);
        cell->target = object;
        extra->cell = cell;
    }
    chi_retain(cell);
    return cell;
}

void *chi_weak_load(void *object)
{
    if (!object) { return NULL; }
    void *target = ((chi_weak_cell *)object)->target;
    chi_retain(target);
    return target;
}

void chi_weak_clear(void *object)
{
    void **data = chi_data(object);
    chi_object_extra *extra = data[0];
    if (!extra) { return; }
    data[0] = NULL;
    chi_weak_cell *cell = extra->cell;
    if (cell)
    {
        cell->target = NULL;
        chi_release(cell);
    }
    free(extra->lock);
    free(extra);
}

/* An object that is already being printed prints as `<cycle>` (14.7). */
static void **formatting;
static int64_t formatting_count, formatting_capacity;
int32_t chi_format_enter(void *object)
{
    for (int64_t i = 0; i < formatting_count; i++) { if (formatting[i] == object) { return 0; } }
    if (formatting_count == formatting_capacity)
    {
        int64_t capacity = formatting_capacity < 8 ? 8 : formatting_capacity * 2;
        void **items = realloc(formatting, (size_t)capacity * sizeof(void *));
        if (!items) { chi_trap("out of memory", 13); }
        formatting = items;
        formatting_capacity = capacity;
    }
    formatting[formatting_count++] = object;
    return 1;
}
void chi_format_leave(void *object)
{
    for (int64_t i = formatting_count - 1; i >= 0; i--)
    {
        if (formatting[i] == object)
        {
            memmove(formatting + i, formatting + i + 1, (size_t)(formatting_count - i - 1) * sizeof(void *));
            formatting_count--;
            break;
        }
    }
    if (formatting_count == 0) { free(formatting); formatting = NULL; formatting_capacity = 0; }
}

chi_string *chi_pointer_string(void *pointer)
{
    char buffer[32];
    int length = snprintf(buffer, sizeof buffer, "0x%" PRIxPTR, (uintptr_t)pointer);
    return chi_string_new(buffer, length);
}

int64_t chi_string_hash(chi_string *text)
{
    uint64_t hash = 1469598103934665603ULL;
    for (int64_t i = 0; i < text->byte_length; i++) { hash = (hash ^ (unsigned char)text->bytes[i]) * 1099511628211ULL; }
    return (int64_t)hash;
}

char *chi_string_bytes(chi_string *text) { return text->bytes; }
void *chi_list_data(chi_list *list) { return list->elements; }

chi_string *chi_json_quote(chi_string *text)
{
    int64_t capacity = text->byte_length * 6 + 3;
    char *buffer = malloc((size_t)capacity);
    if (!buffer) { chi_trap("out of memory", 13); }
    int64_t length = 0;
    buffer[length++] = '"';
    for (int64_t i = 0; i < text->byte_length; i++)
    {
        unsigned char c = (unsigned char)text->bytes[i];
        switch (c)
        {
            case '"': buffer[length++] = '\\'; buffer[length++] = '"'; break;
            case '\\': buffer[length++] = '\\'; buffer[length++] = '\\'; break;
            case '\n': buffer[length++] = '\\'; buffer[length++] = 'n'; break;
            case '\r': buffer[length++] = '\\'; buffer[length++] = 'r'; break;
            case '\t': buffer[length++] = '\\'; buffer[length++] = 't'; break;
            case '\b': buffer[length++] = '\\'; buffer[length++] = 'b'; break;
            case '\f': buffer[length++] = '\\'; buffer[length++] = 'f'; break;
            default:
                if (c < 0x20) { length += snprintf(buffer + length, 7, "\\u%04x", c); }
                else { buffer[length++] = (char)c; }
        }
    }
    buffer[length++] = '"';
    chi_string *result = chi_string_new(buffer, length);
    free(buffer);
    return result;
}

/* JSON has no NaN or infinity, so they become null. */
chi_string *chi_json_float(double value, int32_t bits)
{
    if (!isfinite(value)) { return chi_string_new("null", 4); }
    return chi_float_string(value, bits);
}
