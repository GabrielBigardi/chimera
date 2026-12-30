#include "chi_runtime.h"
#include "vectors.h"

#include <stdlib.h>
#include <string.h>

/* std.csv (21.3): reads the rows of CSV text one at a time. The separator, quotes and line breaks are ASCII, so looking for
   their bytes finds them in any UTF-8 text. */

enum { no_error, unclosed_quote, text_after_quote };

typedef struct
{
    chi_string *text;
    /* The byte that the next row starts at, or blank lines before it, and the line that's on. */
    int64_t at, line;
    /* The line that the last row started on. */
    int64_t row_line;
    /* How many fields the last row had, which is likely how many the next one has. */
    int64_t columns;
    int64_t error, error_line;
    unsigned char separator;
} csv_source;

int64_t chi_csv_open(chi_string *text, int64_t separator)
{
    csv_source *source = calloc(1, sizeof *source);
    if (!source) { chi_trap("out of memory", 13); }
    chi_retain(text);
    source->text = text;
    source->separator = (unsigned char)separator;
    source->line = 1;
    /* A UTF-8 byte order mark. */
    if (text->byte_length >= 3 && memcmp(text->bytes, "\xEF\xBB\xBF", 3) == 0) { source->at = 3; }
    return (int64_t)(intptr_t)source;
}

void chi_csv_close(int64_t handle)
{
    csv_source *source = (csv_source *)(intptr_t)handle;
    chi_release(source->text);
    free(source);
}

/* The first byte from `at` on that ends a field without quotes, or the text's end. */
static int64_t field_end(const unsigned char *bytes, int64_t at, int64_t length, unsigned char separator)
{
#ifdef has_vectors
    for (; at + 16 <= length; at += 16)
    {
        bytes16 block = load16(bytes + at);
        int first = first_set16((bytes16)(block == separator) | (bytes16)(block == '\n') | (bytes16)(block == '\r'));
        if (first < 16) { return at + first; }
    }
#endif
    while (at < length && bytes[at] != separator && bytes[at] != '\n' && bytes[at] != '\r') { at++; }
    return at;
}

/* The next quote from `at` on, or the text's end, counting the line breaks before it. */
static int64_t next_quote(const unsigned char *bytes, int64_t at, int64_t length, int64_t *lines)
{
#ifdef has_vectors
    while (at + 16 <= length)
    {
        bytes16 block = load16(bytes + at);
        int first = first_set16((bytes16)(block == '"') | (bytes16)(block == '\n'));
        at += first;
        if (first == 16) { continue; }
        if (bytes[at] == '"') { return at; }
        ++*lines;
        at++;
    }
#endif
    for (; at < length && bytes[at] != '"'; at++) { *lines += bytes[at] == '\n'; }
    return at;
}

/* Room for a field's text of at most `length` bytes. */
static chi_string *new_field(int64_t length) { return chi_alloc(16 + length + 1, NULL); }

static void copy_bytes(char *to, const unsigned char *from, int64_t length)
{
    /* Most fields are short, and copying a size that's known is a move or two. */
    if (length > 16) { memcpy(to, from, (size_t)length); }
    else if (length >= 8) { memcpy(to, from, 8); memcpy(to + length - 8, from + length - 8, 8); }
    else if (length >= 4) { memcpy(to, from, 4); memcpy(to + length - 4, from + length - 4, 4); }
    else { for (int64_t i = 0; i < length; i++) { to[i] = (char)from[i]; } }
}

static void end_field(const csv_source *source, chi_string *field, int64_t length)
{
    field->byte_length = length;
    field->char_length = source->text->byte_length == source->text->char_length ? length : chi_text_count(field->bytes, length);
    field->bytes[length] = 0;
}

/* The next row's fields. None after the last row, or when there's an error. */
chi_list *chi_csv_next(int64_t handle)
{
    csv_source *source = (csv_source *)(intptr_t)handle;
    chi_list *row = chi_string_list();
    const unsigned char *bytes = (const unsigned char *)source->text->bytes;
    int64_t length = source->text->byte_length, at = source->at;
    if (source->error) { return row; }
    /* Blank lines are skipped. */
    while (at < length && (bytes[at] == '\n' || bytes[at] == '\r'))
    {
        at += bytes[at] == '\r' && at + 1 < length && bytes[at + 1] == '\n' ? 2 : 1;
        source->line++;
    }
    source->at = at;
    if (at >= length) { return row; }
    source->row_line = source->line;
    chi_list_reserve(row, source->columns ? source->columns : 8);
    for (;;)
    {
        chi_string *field;
        if (at < length && bytes[at] == '"')
        {
            int64_t opened = source->line, start = ++at, doubled = 0;
            for (;;)
            {
                at = next_quote(bytes, at, length, &source->line);
                if (at >= length)
                {
                    source->error = unclosed_quote;
                    source->error_line = opened;
                    return row;
                }
                if (at + 1 >= length || bytes[at + 1] != '"') { break; }
                doubled++;
                at += 2;
            }
            field = new_field(at - start - doubled);
            char *to = field->bytes;
            int64_t from = start, lines = 0;
            /* A doubled quote stands for one: keep the first. */
            for (int64_t i = 0; i < doubled; i++)
            {
                int64_t quote = next_quote(bytes, from, length, &lines);
                copy_bytes(to, bytes + from, quote + 1 - from);
                to += quote + 1 - from;
                from = quote + 2;
            }
            copy_bytes(to, bytes + from, at - from);
            end_field(source, field, at - start - doubled);
            at++;
            if (at < length && bytes[at] != source->separator && bytes[at] != '\n' && bytes[at] != '\r')
            {
                chi_release(field);
                source->error = text_after_quote;
                source->error_line = source->line;
                return row;
            }
        }
        else
        {
            int64_t end = field_end(bytes, at, length, source->separator);
            field = new_field(end - at);
            copy_bytes(field->bytes, bytes + at, end - at);
            end_field(source, field, end - at);
            at = end;
        }
        /* The row takes the field's reference. */
        if (row->length == row->capacity) { chi_list_reserve(row, row->capacity * 2); }
        ((chi_string **)row->elements)[row->length++] = field;
        /* A separator at the very end leaves one more, empty field. */
        if (at >= length || bytes[at] != source->separator) { break; }
        at++;
    }
    if (at < length)
    {
        at += bytes[at] == '\r' && at + 1 < length && bytes[at + 1] == '\n' ? 2 : 1;
        source->line++;
    }
    source->at = at;
    source->columns = row->length;
    return row;
}

/* For 0 what went wrong, if anything, for 1 the line where it did, and for 2 the line that the last row started on. */
int64_t chi_csv_state(int64_t handle, int64_t which)
{
    const csv_source *source = (const csv_source *)(intptr_t)handle;
    return which == 0 ? source->error : which == 1 ? source->error_line : source->row_line;
}
