#include "chi_runtime.h"
#include "floats.h"

#include <errno.h>
#include <inttypes.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "unicode_case.h"

static int in_ranges(uint32_t value, const code_range *ranges, size_t count)
{
    size_t low = 0;
    while (low < count)
    {
        size_t middle = low + (count - low) / 2;
        if (value < ranges[middle].first) { count = middle; }
        else if (value > ranges[middle].last) { low = middle + 1; }
        else { return 1; }
    }
    return 0;
}

static const case_map *case_mapping(uint32_t value, const case_map *table, size_t count)
{
    size_t low = 0;
    while (low < count)
    {
        size_t middle = low + (count - low) / 2;
        if (value < table[middle].code) { count = middle; }
        else if (value > table[middle].code) { low = middle + 1; }
        else { return table + middle; }
    }
    return NULL;
}

/* Characters (21.2): Unicode case, from the same tables as strings. A character whose case
   changes into several, such as `ß` to `SS`, keeps its own. */
int32_t chi_char_upper(int32_t code)
{
    const case_map *mapping = case_mapping((uint32_t)code, upper_map, sizeof(upper_map) / sizeof(case_map));
    return mapping && mapping->length == 1 ? (int32_t)upper_values[mapping->offset] : code;
}

int32_t chi_char_lower(int32_t code)
{
    const case_map *mapping = case_mapping((uint32_t)code, lower_map, sizeof(lower_map) / sizeof(case_map));
    return mapping && mapping->length == 1 ? (int32_t)lower_values[mapping->offset] : code;
}

int32_t chi_char_is_upper(int32_t code) { return case_mapping((uint32_t)code, lower_map, sizeof(lower_map) / sizeof(case_map)) != NULL; }
int32_t chi_char_is_lower(int32_t code) { return case_mapping((uint32_t)code, upper_map, sizeof(upper_map) / sizeof(case_map)) != NULL; }

/* Unicode's White_Space characters. */
int32_t chi_char_is_whitespace(int32_t code)
{
    return (code >= 0x9 && code <= 0xd) || code == 0x20 || code == 0x85 || code == 0xa0 || code == 0x1680 ||
        (code >= 0x2000 && code <= 0x200a) || code == 0x2028 || code == 0x2029 || code == 0x202f || code == 0x205f || code == 0x3000;
}

static uint32_t decode(const unsigned char *bytes, int64_t length, int64_t *offset)
{
    if (*offset >= length) { chi_trap("invalid UTF-8", 13); }
    uint32_t value = bytes[(*offset)++];
    if (value < 128) { return value; }
    int count;
    uint32_t minimum;
    if (value >= 0xc2 && value <= 0xdf) { value &= 31; count = 1; minimum = 0x80; }
    else if (value >= 0xe0 && value <= 0xef) { value &= 15; count = 2; minimum = 0x800; }
    else if (value >= 0xf0 && value <= 0xf4) { value &= 7; count = 3; minimum = 0x10000; }
    else { chi_trap("invalid UTF-8", 13); }
    for (int i = 0; i < count; i++)
    {
        if (*offset >= length || (bytes[*offset] & 0xc0) != 0x80) { chi_trap("invalid UTF-8", 13); }
        value = (value << 6) | (bytes[(*offset)++] & 63);
    }
    if (value < minimum || value > 0x10ffff || (value >= 0xd800 && value <= 0xdfff))
    { chi_trap("invalid UTF-8", 13); }
    return value;
}

/* How many bytes from the start are ASCII, many at a time: most text is, all the way. */
static int64_t ascii_run(const char *bytes, int64_t length)
{
    int64_t run = 0;
    /* A loop that compilers turn into one with vectors. */
    for (; run + 64 <= length; run += 64)
    {
        unsigned char any = 0;
        for (int i = 0; i < 64; i++) { any |= (unsigned char)bytes[run + i]; }
        if (any & 0x80) { break; }
    }
    for (; run + 8 <= length; run += 8)
    {
        uint64_t word;
        memcpy(&word, bytes + run, 8);
        if (word & 0x8080808080808080u) { break; }
    }
    while (run < length && (unsigned char)bytes[run] < 128) { run++; }
    return run;
}

/* The length of the valid UTF-8 sequence at `offset`, or 0 when it isn't valid. */
static int utf8_sequence(const unsigned char *bytes, int64_t length, int64_t offset)
{
    unsigned char first = bytes[offset];
    if (first < 0x80) { return 1; }
    int count;
    uint32_t value, minimum;
    if (first >= 0xc2 && first <= 0xdf) { value = first & 31; count = 1; minimum = 0x80; }
    else if (first >= 0xe0 && first <= 0xef) { value = first & 15; count = 2; minimum = 0x800; }
    else if (first >= 0xf0 && first <= 0xf4) { value = first & 7; count = 3; minimum = 0x10000; }
    else { return 0; }
    if (offset + count >= length) { return 0; }
    for (int i = 1; i <= count; i++)
    {
        if ((bytes[offset + i] & 0xc0) != 0x80) { return 0; }
        value = (value << 6) | (bytes[offset + i] & 63);
    }
    if (value < minimum || value > 0x10ffff || (value >= 0xd800 && value <= 0xdfff)) { return 0; }
    return count + 1;
}

/* Checks UTF-8 with an automaton whose step is one shift: a state is how far to shift, and a byte's entry holds the next
   state for each state at that place. State 0, for text that isn't valid, only leads to itself. */
enum
{
    /* Between characters; then one, two or three more bytes to come; then after the first bytes whose second is limited. */
    utf8_whole = 6, utf8_one = 12, utf8_two = 18, utf8_three = 24, utf8_e0 = 30, utf8_ed = 36, utf8_f0 = 42, utf8_f4 = 48,
};
#define to(state, next) ((uint64_t)(next) << (state))
#define more (to(utf8_one, utf8_whole) | to(utf8_two, utf8_one) | to(utf8_three, utf8_two))
#define four(entry) entry, entry, entry, entry
#define sixteen(entry) four(entry), four(entry), four(entry), four(entry)
#define starts(next) to(utf8_whole, next)
static const uint64_t utf8_steps[256] =
{
    sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)),
    sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)), sixteen(starts(utf8_whole)),
    /* 80 to 8F, 90 to 9F, and A0 to BF. */
    sixteen(more | to(utf8_ed, utf8_one) | to(utf8_f4, utf8_two)),
    sixteen(more | to(utf8_ed, utf8_one) | to(utf8_f0, utf8_two)),
    sixteen(more | to(utf8_e0, utf8_one) | to(utf8_f0, utf8_two)), sixteen(more | to(utf8_e0, utf8_one) | to(utf8_f0, utf8_two)),
    /* C0 and C1 would be longer than needed. */
    0, 0, starts(utf8_one), starts(utf8_one), four(starts(utf8_one)), four(starts(utf8_one)), four(starts(utf8_one)),
    sixteen(starts(utf8_one)),
    starts(utf8_e0), starts(utf8_two), starts(utf8_two), starts(utf8_two), four(starts(utf8_two)), four(starts(utf8_two)),
    starts(utf8_two), starts(utf8_ed), starts(utf8_two), starts(utf8_two),
    starts(utf8_f0), starts(utf8_three), starts(utf8_three), starts(utf8_three), starts(utf8_f4), 0, 0, 0, four(0), four(0),
};
#undef to
#undef more
#undef four
#undef sixteen
#undef starts

int32_t chi_utf8_valid(const char *bytes, int64_t length)
{
    int64_t at = ascii_run(bytes, length);
    uint64_t state = utf8_whole;
    while (length - at >= 64)
    {
        for (int i = 0; i < 64; i++) { state = utf8_steps[(unsigned char)bytes[at + i]] >> (state & 63); }
        at += 64;
        if ((state & 63) == 0) { return 0; }
        /* ASCII is skipped faster. */
        if ((state & 63) == utf8_whole && (unsigned char)bytes[at - 1] < 128) { at += ascii_run(bytes + at, length - at); }
    }
    for (; at < length; at++) { state = utf8_steps[(unsigned char)bytes[at]] >> (state & 63); }
    return (state & 63) == utf8_whole;
}

/* The text in bytes that may not be UTF-8, or NULL when they aren't. */
chi_string *chi_string_of_utf8(const char *bytes, int64_t length)
{
    if (!chi_utf8_valid(bytes, length)) { return NULL; }
    if (length > INT64_MAX - 17) { chi_trap("string size overflow", 20); }
    chi_string *text = chi_alloc(16 + length + 1, NULL);
    text->byte_length = length;
    text->char_length = chi_text_count(bytes, length);
    if (length > 0) { memcpy(text->bytes, bytes, (size_t)length); }
    text->bytes[length] = 0;
    return text;
}

/* The same without copying a long text: takes over memory from malloc, where the text starts after `chi_text_room` bytes, with
   room for one more after it. */
chi_string *chi_string_adopt(char *memory, int64_t length)
{
    const char *bytes = memory + chi_text_room;
    chi_string *text = NULL;
    if (length < 1024) { text = chi_string_of_utf8(bytes, length); free(memory); }
    else if (!chi_utf8_valid(bytes, length)) { free(memory); }
    else
    {
        text = chi_object_adopt(memory, sizeof(chi_string) + (size_t)length + 1);
        text->byte_length = length;
        text->char_length = chi_text_count(text->bytes, length);
        text->bytes[length] = 0;
    }
    return text;
}

/* Text from bytes that may not be UTF-8: each invalid byte becomes U+FFFD. */
chi_string *chi_string_new_lossy(const char *bytes, int64_t length)
{
    chi_string *valid = chi_string_of_utf8(bytes, length);
    if (valid) { return valid; }
    if (length > (INT64_MAX - 17) / 3) { chi_trap("string size overflow", 20); }
    char *buffer = malloc((size_t)length * 3 + 1);
    if (!buffer) { chi_trap("out of memory", 13); }
    int64_t written = 0;
    for (int64_t offset = 0; offset < length;)
    {
        int step = utf8_sequence((const unsigned char *)bytes, length, offset);
        if (step == 0) { memcpy(buffer + written, "\xEF\xBF\xBD", 3); written += 3; offset++; continue; }
        memcpy(buffer + written, bytes + offset, (size_t)step);
        written += step;
        offset += step;
    }
    chi_string *text = chi_string_new(buffer, written);
    free(buffer);
    return text;
}

int32_t chi_list_valid_utf8(chi_list *bytes) { return chi_utf8_valid((const char *)chi_list_data(bytes), chi_list_length(bytes)); }
chi_string *chi_string_from_list(chi_list *bytes, int32_t lossy)
{
    const char *data = (const char *)chi_list_data(bytes);
    int64_t length = chi_list_length(bytes);
    return lossy ? chi_string_new_lossy(data ? data : "", length) : chi_string_new(data ? data : "", length);
}

/* The characters in text that's known to be UTF-8: each has one byte that doesn't continue another. */
int64_t chi_text_count(const char *bytes, int64_t length)
{
    int64_t count = 0, i = 0;
#if defined(__clang__) || defined(__GNUC__)
    typedef signed char block __attribute__((vector_size(16)));
    while (length - i >= 64)
    {
        /* As many as fit in a byte. */
        int64_t end = i + (length - i > 64 * 60 ? 64 * 60 : (length - i) / 64 * 64);
        block counts = { 0 };
        for (; i < end; i += 32)
        {
            block first, second;
            memcpy(&first, bytes + i, 16);
            memcpy(&second, bytes + i + 16, 16);
            /* A comparison gives -1 where it holds. */
            counts -= (block)(first > -65) + (block)(second > -65);
        }
        for (int k = 0; k < 16; k++) { count += (unsigned char)counts[k]; }
    }
#endif
    for (; i < length; i++) { count += (signed char)bytes[i] > -65; }
    return count;
}

int64_t chi_char_count(const char *bytes, int64_t length)
{
    int64_t offset = ascii_run(bytes, length);
    int64_t count = offset;
    while (offset < length)
    {
        /* Characters outside ASCII often come together, so runs are only looked for after one inside it. */
        uint32_t value = decode((const unsigned char *)bytes, length, &offset);
        count++;
        if (value < 128)
        {
            int64_t run = ascii_run(bytes + offset, length - offset);
            offset += run;
            count += run;
        }
    }
    return count;
}

static void append_scalar(char *buffer, int64_t *length, uint32_t value)
{
    if (value < 0x80) { buffer[(*length)++] = (char)value; }
    else if (value < 0x800)
    {
        buffer[(*length)++] = (char)(0xc0 | (value >> 6));
        buffer[(*length)++] = (char)(0x80 | (value & 63));
    }
    else if (value < 0x10000)
    {
        buffer[(*length)++] = (char)(0xe0 | (value >> 12));
        buffer[(*length)++] = (char)(0x80 | ((value >> 6) & 63));
        buffer[(*length)++] = (char)(0x80 | (value & 63));
    }
    else
    {
        buffer[(*length)++] = (char)(0xf0 | (value >> 18));
        buffer[(*length)++] = (char)(0x80 | ((value >> 12) & 63));
        buffer[(*length)++] = (char)(0x80 | ((value >> 6) & 63));
        buffer[(*length)++] = (char)(0x80 | (value & 63));
    }
}

/* One character's simple case mapping, for std.regex: itself when it has none, or when it maps to
   several characters (as "ß" does to "SS"). */
uint32_t chi_simple_case(uint32_t value, int32_t upper)
{
    const case_map *mapping = upper ? case_mapping(value, upper_map, sizeof(upper_map) / sizeof(case_map)) :
        case_mapping(value, lower_map, sizeof(lower_map) / sizeof(case_map));
    if (!mapping || mapping->length != 1) { return value; }
    return (upper ? upper_values : lower_values)[mapping->offset];
}

/* The characters with a simple case mapping, one for each call, starting with `*at` 0; -1 after the last. */
int64_t chi_next_cased(int64_t *at)
{
    const int64_t lower_count = sizeof(lower_map) / sizeof(case_map), upper_count = sizeof(upper_map) / sizeof(case_map);
    while (*at < lower_count + upper_count)
    {
        int64_t i = (*at)++;
        const case_map *mapping = i < lower_count ? &lower_map[i] : &upper_map[i - lower_count];
        if (mapping->length != 1 || (i >= lower_count && case_mapping(mapping->code, lower_map, (size_t)lower_count))) { continue; }
        return mapping->code;
    }
    return -1;
}

chi_string *chi_string_case(chi_string *text, int32_t upper)
{
    if (text->char_length > (INT64_MAX - 1) / 12) { chi_trap("string size overflow", 20); }
    char *buffer = malloc((size_t)text->char_length * 12 + 1);
    if (!buffer) { chi_trap("out of memory", 13); }
    int64_t offset = 0, length = 0;
    int previous_cased = 0;
    while (offset < text->byte_length)
    {
        uint32_t value = decode((const unsigned char *)text->bytes, text->byte_length, &offset);
        if (!upper && value == 0x3a3 && previous_cased)
        {
            int64_t next = offset;
            int followed_by_cased = 0;
            while (next < text->byte_length)
            {
                uint32_t following = decode((const unsigned char *)text->bytes, text->byte_length, &next);
                if (in_ranges(following, ignorable_ranges, sizeof(ignorable_ranges) / sizeof(code_range))) { continue; }
                followed_by_cased = in_ranges(following, cased_ranges, sizeof(cased_ranges) / sizeof(code_range));
                break;
            }
            append_scalar(buffer, &length, followed_by_cased ? 0x3c3 : 0x3c2);
        }
        else
        {
            const case_map *mapping = upper ? case_mapping(value, upper_map, sizeof(upper_map) / sizeof(case_map)) :
                case_mapping(value, lower_map, sizeof(lower_map) / sizeof(case_map));
            const uint32_t *values = upper ? upper_values : lower_values;
            if (!mapping) { append_scalar(buffer, &length, value); }
            else { for (uint32_t i = 0; i < mapping->length; i++) { append_scalar(buffer, &length, values[mapping->offset + i]); } }
        }
        if (!in_ranges(value, ignorable_ranges, sizeof(ignorable_ranges) / sizeof(code_range)))
        { previous_cased = in_ranges(value, cased_ranges, sizeof(cased_ranges) / sizeof(code_range)); }
    }
    chi_string *result = chi_string_new(buffer, length);
    free(buffer);
    return result;
}

chi_string *chi_string_new(const char *bytes, int64_t length)
{
    if (length < 0 || length > INT64_MAX - 17) { chi_trap("string size overflow", 20); }
    chi_string *text = chi_alloc(16 + length + 1, NULL);
    text->byte_length = length;
    text->char_length = chi_char_count(bytes, length);
    if (length > 0) { memcpy(text->bytes, bytes, (size_t)length); }
    text->bytes[length] = 0;
    return text;
}

/* list.join(separator): sizes the result once, so joining n pieces copies each byte once. */
chi_string *chi_list_join(chi_list *list, chi_string *separator)
{
    int64_t count = chi_list_length(list);
    chi_string **items = (chi_string **)chi_list_data(list);
    int64_t length = 0, characters = 0;
    for (int64_t i = 0; i < count; i++)
    {
        int64_t extra = items[i]->byte_length + (i > 0 ? separator->byte_length : 0);
        if (length > INT64_MAX - 17 - extra) { chi_trap("string size overflow", 20); }
        length += extra;
        characters += items[i]->char_length + (i > 0 ? separator->char_length : 0);
    }
    chi_string *text = chi_alloc(16 + length + 1, NULL);
    text->byte_length = length;
    text->char_length = characters;
    int64_t written = 0;
    for (int64_t i = 0; i < count; i++)
    {
        if (i > 0 && separator->byte_length > 0)
        {
            memcpy(text->bytes + written, separator->bytes, (size_t)separator->byte_length);
            written += separator->byte_length;
        }
        if (items[i]->byte_length > 0) { memcpy(text->bytes + written, items[i]->bytes, (size_t)items[i]->byte_length); }
        written += items[i]->byte_length;
    }
    text->bytes[length] = 0;
    return text;
}

/* `text += more` and `text = text + more` for a local variable: takes over the variable's
   reference to `left`. When nothing else holds it, `more` is copied onto its end, growing the
   block to twice its size when it's full, so building a string piece by piece takes linear time. */
chi_string *chi_string_append(chi_string *left, chi_string *right)
{
    if (right->byte_length == 0) { return left; }
    if (left->header.references != 1)
    {
        chi_string *joined = chi_string_concat(left, right);
        chi_release(left);
        return joined;
    }
    if (left->byte_length > INT64_MAX - 17 - right->byte_length) { chi_trap("string size overflow", 20); }
    int64_t length = left->byte_length + right->byte_length;
    size_t needed = sizeof(chi_header) + 16 + (size_t)length + 1;
    size_t available = chi_object_capacity(left);
    if (available < needed)
    {
        size_t grown = available > SIZE_MAX / 2 || available * 2 < needed ? needed : available * 2;
        left = chi_object_resize(left, grown);
    }
    memcpy(left->bytes + left->byte_length, right->bytes, (size_t)right->byte_length);
    left->byte_length = length;
    left->char_length += right->char_length;
    left->bytes[length] = 0;
    return left;
}

chi_string *chi_string_concat(chi_string *left, chi_string *right)
{
    if (left->byte_length > INT64_MAX - 17 - right->byte_length) { chi_trap("string size overflow", 20); }
    int64_t length = left->byte_length + right->byte_length;
    chi_string *text = chi_alloc(16 + length + 1, NULL);
    text->byte_length = length;
    text->char_length = left->char_length + right->char_length;
    memcpy(text->bytes, left->bytes, (size_t)left->byte_length);
    memcpy(text->bytes + left->byte_length, right->bytes, (size_t)right->byte_length);
    text->bytes[length] = 0;
    return text;
}

chi_string *chi_string_quote(chi_string *text)
{
    if (text->byte_length > (INT64_MAX - 3) / 2) { chi_trap("string size overflow", 20); }
    char *buffer = malloc((size_t)text->byte_length * 2 + 3);
    if (!buffer) { chi_trap("out of memory", 13); }
    int64_t length = 0;
    buffer[length++] = '"';
    for (int64_t i = 0; i < text->byte_length; i++)
    {
        char current = text->bytes[i];
        char escaped = current == '\n' ? 'n' : current == '\r' ? 'r' : current == '\t' ? 't' : current == 0 ? '0' : current;
        if (current == '"' || current == '\\' || current == '\n' || current == '\r' || current == '\t' || current == 0)
        { buffer[length++] = '\\'; }
        buffer[length++] = escaped;
    }
    buffer[length++] = '"';
    chi_string *result = chi_string_new(buffer, length);
    free(buffer);
    return result;
}

/* Writes `value` in decimal, preceded by `minus`, ending at `end`; returns where it starts. */
static char *write_decimal(char *end, uint64_t value, int minus)
{
    char *start = chi_decimal_write(end, value);
    if (minus) { *--start = '-'; }
    return start;
}
static char *write_int(char *end, int64_t value)
{
    return write_decimal(end, value < 0 ? 0 - (uint64_t)value : (uint64_t)value, value < 0);
}

chi_string *chi_int_string(int64_t value)
{
    char buffer[24];
    char *start = write_int(buffer + sizeof buffer, value);
    return chi_string_new(start, buffer + sizeof buffer - start);
}

chi_string *chi_uint_string(uint64_t value)
{
    char buffer[24];
    char *start = write_decimal(buffer + sizeof buffer, value, 0);
    return chi_string_new(start, buffer + sizeof buffer - start);
}

/* The UTF-8 bytes of a Unicode scalar; traps for anything else, as chi_char_string does. */
static int write_char(char bytes[4], uint32_t value)
{
    if (value < 0x80) { bytes[0] = (char)value; return 1; }
    if (value < 0x800) { bytes[0] = (char)(0xc0 | (value >> 6)); bytes[1] = (char)(0x80 | (value & 63)); return 2; }
    if (value < 0x10000 && !(value >= 0xd800 && value <= 0xdfff))
    { bytes[0] = (char)(0xe0 | (value >> 12)); bytes[1] = (char)(0x80 | ((value >> 6) & 63)); bytes[2] = (char)(0x80 | (value & 63)); return 3; }
    if (value <= 0x10ffff)
    { bytes[0] = (char)(0xf0 | (value >> 18)); bytes[1] = (char)(0x80 | ((value >> 12) & 63)); bytes[2] = (char)(0x80 | ((value >> 6) & 63)); bytes[3] = (char)(0x80 | (value & 63)); return 4; }
    chi_trap("invalid Unicode scalar", 22);
}

/* An interpolated string: the pieces' lengths first, then their bytes, into one allocation. */
chi_string *chi_text_join(const chi_text_piece *pieces, int64_t count)
{
    int64_t length = 0, characters = 0;
    char scratch[24];
    for (int64_t i = 0; i < count; i++)
    {
        int64_t bytes;
        switch (pieces[i].kind)
        {
            case CHI_PIECE_TEXT:
            {
                chi_string *text = (chi_string *)(intptr_t)pieces[i].value;
                bytes = text->byte_length;
                characters += text->char_length;
                break;
            }
            case CHI_PIECE_INT: bytes = scratch + sizeof scratch - write_int(scratch + sizeof scratch, pieces[i].value); characters += bytes; break;
            case CHI_PIECE_UINT: bytes = scratch + sizeof scratch - write_decimal(scratch + sizeof scratch, (uint64_t)pieces[i].value, 0); characters += bytes; break;
            default: bytes = write_char(scratch, (uint32_t)pieces[i].value); characters += 1; break;
        }
        if (length > INT64_MAX - 17 - bytes) { chi_trap("string size overflow", 20); }
        length += bytes;
    }
    chi_string *text = chi_alloc(16 + length + 1, NULL);
    text->byte_length = length;
    text->char_length = characters;
    char *out = text->bytes;
    for (int64_t i = 0; i < count; i++)
    {
        switch (pieces[i].kind)
        {
            case CHI_PIECE_TEXT:
            {
                chi_string *piece = (chi_string *)(intptr_t)pieces[i].value;
                memcpy(out, piece->bytes, (size_t)piece->byte_length);
                out += piece->byte_length;
                break;
            }
            case CHI_PIECE_INT:
            case CHI_PIECE_UINT:
            {
                char *start = pieces[i].kind == CHI_PIECE_INT ? write_int(scratch + sizeof scratch, pieces[i].value)
                    : write_decimal(scratch + sizeof scratch, (uint64_t)pieces[i].value, 0);
                size_t bytes = (size_t)(scratch + sizeof scratch - start);
                memcpy(out, start, bytes);
                out += bytes;
                break;
            }
            default: out += write_char(out, (uint32_t)pieces[i].value); break;
        }
    }
    *out = 0;
    return text;
}

chi_string *chi_bool_string(int32_t value) { return chi_string_new(value ? "true" : "false", value ? 4 : 5); }

chi_string *chi_char_string(uint32_t value)
{
    char bytes[4];
    int length = write_char(bytes, value);
    return chi_string_new(bytes, length);
}

chi_string *chi_float_string(double value, int32_t bits)
{
    if (isnan(value)) { return chi_string_new("NaN", 3); }
    if (isinf(value)) { return chi_string_new(value < 0 ? "-Infinity" : "Infinity", value < 0 ? 9 : 8); }
    char text[chi_float_room];
    return chi_string_new(text, chi_float_write(value, bits, text));
}

chi_string *chi_float_format(double value, int64_t decimals)
{
    if (decimals < 0 || decimals > 100) { chi_trap("invalid decimal count", 21); }
    int length = snprintf(NULL, 0, "%.*f", (int)decimals, value);
    char *buffer = malloc((size_t)length + 1);
    if (!buffer) { chi_trap("out of memory", 13); }
    (void)snprintf(buffer, (size_t)length + 1, "%.*f", (int)decimals, value);
    chi_string *result = chi_string_new(buffer, length);
    free(buffer);
    return result;
}

/* int.format(radix:): digits in base 2 to 36, with a minus sign for negative signed values. */
chi_string *chi_int_format(int64_t value, int64_t radix, int32_t is_unsigned)
{
    if (radix < 2 || radix > 36) { chi_trap("radix must be between 2 and 36", 30); }
    char buffer[66];
    int position = (int)sizeof buffer;
    int negative = !is_unsigned && value < 0;
    uint64_t magnitude = negative ? 0 - (uint64_t)value : (uint64_t)value;
    do
    {
        buffer[--position] = "0123456789abcdefghijklmnopqrstuvwxyz"[magnitude % (uint64_t)radix];
        magnitude /= (uint64_t)radix;
    } while (magnitude);
    if (negative) { buffer[--position] = '-'; }
    return chi_string_new(buffer + position, (int64_t)sizeof buffer - position);
}

/* padStart and padEnd: repeat `fill`, character by character, until the text is `width` characters long. */
chi_string *chi_string_pad(chi_string *text, int64_t width, chi_string *fill, int32_t at_start)
{
    if (text->char_length >= width) { chi_retain(text); return text; }
    if (fill->char_length == 0) { chi_trap("padding needs a fill string", 27); }
    int64_t missing = width - text->char_length;
    if (missing > (INT64_MAX - 17 - text->byte_length) / 4) { chi_trap("string size overflow", 20); }
    int64_t padding = 0, offset = 0;
    for (int64_t i = 0; i < missing; i++)
    {
        if (offset == fill->byte_length) { offset = 0; }
        int64_t before = offset;
        (void)decode((const unsigned char *)fill->bytes, fill->byte_length, &offset);
        padding += offset - before;
    }
    int64_t length = text->byte_length + padding;
    chi_string *result = chi_alloc(16 + length + 1, NULL);
    result->byte_length = length;
    result->char_length = width;
    char *pad = result->bytes + (at_start ? 0 : text->byte_length);
    for (int64_t written = 0; written < padding;)
    {
        int64_t chunk = padding - written < fill->byte_length ? padding - written : fill->byte_length;
        memcpy(pad + written, fill->bytes, (size_t)chunk);
        written += chunk;
    }
    memcpy(result->bytes + (at_start ? padding : 0), text->bytes, (size_t)text->byte_length);
    result->bytes[length] = 0;
    return result;
}

int32_t chi_string_compare(chi_string *left, chi_string *right)
{
    int64_t length = left->byte_length < right->byte_length ? left->byte_length : right->byte_length;
    int compared = memcmp(left->bytes, right->bytes, (size_t)length);
    if (compared) { return compared < 0 ? -1 : 1; }
    return left->byte_length < right->byte_length ? -1 : left->byte_length > right->byte_length ? 1 : 0;
}

int64_t chi_string_length(chi_string *text, int32_t bytes) { return bytes ? text->byte_length : text->char_length; }
void chi_print_string(chi_string *text, int32_t to_stderr) { chi_print_text(text->bytes, text->byte_length, to_stderr); }
_Noreturn void chi_trap_string(chi_string *text) { chi_trap(text->bytes, text->byte_length); }

static int64_t byte_offset(chi_string *text, int64_t index)
{
    if (index < 0 || index > text->char_length) { chi_trap("string slice out of range", 25); }
    if (text->byte_length == text->char_length) { return index; } /* ASCII: one byte a character. */
    int64_t offset = 0;
    for (int64_t i = 0; i < index; i++) { (void)decode((const unsigned char *)text->bytes, text->byte_length, &offset); }
    return offset;
}

/* Part of a text, by its bytes. */
static chi_string *cut(chi_string *text, int64_t from, int64_t to)
{
    if (text->byte_length != text->char_length) { return chi_string_new(text->bytes + from, to - from); }
    chi_string *part = chi_alloc(16 + to - from + 1, NULL);
    part->byte_length = part->char_length = to - from;
    memcpy(part->bytes, text->bytes + from, (size_t)(to - from));
    part->bytes[to - from] = 0;
    return part;
}

chi_string *chi_string_slice(chi_string *text, int64_t from, int64_t to)
{
    if (to == -1) { to = text->char_length; }
    if (to < from) { chi_trap("string slice out of range", 25); }
    int64_t first = byte_offset(text, from);
    int64_t last = byte_offset(text, to);
    return cut(text, first, last);
}

/* Where `part`, which isn't empty, is at or after a byte of `text`, or -1. UTF-8 can be searched by bytes:
   no character has another's bytes inside it. */
static int64_t find(chi_string *text, chi_string *part, int64_t from)
{
    int64_t last = text->byte_length - part->byte_length;
    while (from <= last)
    {
        const char *found = memchr(text->bytes + from, part->bytes[0], (size_t)(last - from + 1));
        if (!found) { return -1; }
        if (memcmp(found, part->bytes, (size_t)part->byte_length) == 0) { return found - text->bytes; }
        from = found - text->bytes + 1;
    }
    return -1;
}

int64_t chi_string_index(chi_string *text, chi_string *part)
{
    if (part->byte_length == 0) { return 0; }
    int64_t offset = find(text, part, 0);
    return offset < 0 || text->byte_length == text->char_length ? offset : chi_char_count(text->bytes, offset);
}

int32_t chi_string_contains(chi_string *text, chi_string *part, int32_t mode)
{
    if (part->byte_length > text->byte_length) { return 0; }
    if (mode == 1) { return memcmp(text->bytes, part->bytes, (size_t)part->byte_length) == 0; }
    if (mode == 2) { return memcmp(text->bytes + text->byte_length - part->byte_length, part->bytes, (size_t)part->byte_length) == 0; }
    return part->byte_length == 0 || find(text, part, 0) >= 0;
}

static int whitespace(uint32_t value)
{
    return (value >= 9 && value <= 13) || value == 0x20 || value == 0x85 || value == 0xa0 || value == 0x1680 ||
        (value >= 0x2000 && value <= 0x200a) || value == 0x2028 || value == 0x2029 || value == 0x202f || value == 0x205f || value == 0x3000;
}

/* With mode 1 only the start is trimmed, and with 2 only the end. */
chi_string *chi_string_trim(chi_string *text, int32_t mode)
{
    const unsigned char *bytes = (const unsigned char *)text->bytes;
    int64_t first = 0, last = text->byte_length;
    while (mode != 2 && first < last)
    {
        int64_t next = first;
        if (!whitespace(decode(bytes, last, &next))) { break; }
        first = next;
    }
    while (mode != 1 && last > first)
    {
        int64_t previous = last - 1;
        while ((bytes[previous] & 0xc0) == 0x80) { previous--; }
        int64_t offset = previous;
        if (!whitespace(decode(bytes, last, &offset))) { break; }
        last = previous;
    }
    return cut(text, first, last);
}

chi_string *chi_string_repeat(chi_string *text, int64_t count)
{
    if (count < 0) { chi_trap("negative repeat count", 21); }
    if (text->byte_length == 0 || count == 0) { return chi_string_new("", 0); }
    if (count > (INT64_MAX - 17) / text->byte_length) { chi_trap("string size overflow", 20); }
    int64_t length = count * text->byte_length;
    chi_string *result = chi_alloc(16 + length + 1, NULL);
    result->byte_length = length;
    result->char_length = count * text->char_length;
    for (int64_t i = 0; i < count; i++) { memcpy(result->bytes + i * text->byte_length, text->bytes, (size_t)text->byte_length); }
    result->bytes[length] = 0;
    return result;
}

/* A list that holds strings, empty. */
chi_list *chi_string_list(void) { return chi_list_new((int64_t)sizeof(chi_string *), chi_string_value_retain, chi_string_value_release); }

/* text.bytes().length and text.bytes()[index]. */
int64_t chi_string_size(chi_string *text) { return text->byte_length; }
uint8_t chi_string_byte(chi_string *text, int64_t index)
{
    if (index < 0 || index >= text->byte_length) { chi_trap("list index out of range", 23); }
    return (uint8_t)text->bytes[index];
}

chi_list *chi_string_split(chi_string *text, chi_string *separator)
{
    chi_list *result = chi_string_list();
    int64_t start = 0;
    int64_t offset = 0;
    if (separator->byte_length == 0)
    {
        while (offset < text->byte_length)
        {
            start = offset;
            (void)decode((const unsigned char *)text->bytes, text->byte_length, &offset);
            chi_string *item = chi_string_new(text->bytes + start, offset - start);
            chi_list_push(&result, &item); chi_release(item);
        }
        return result;
    }
    while ((offset = find(text, separator, start)) >= 0)
    {
        chi_string *item = cut(text, start, offset);
        chi_list_push(&result, &item); chi_release(item);
        start = offset + separator->byte_length;
    }
    chi_string *item = cut(text, start, text->byte_length);
    chi_list_push(&result, &item); chi_release(item);
    return result;
}

chi_string *chi_string_replace(chi_string *text, chi_string *old, chi_string *replacement)
{
    /* An empty `old` is before each character and at the end. */
    int64_t count = old->byte_length == 0 ? text->char_length + 1 : 0;
    if (old->byte_length != 0) { for (int64_t at = find(text, old, 0); at >= 0; at = find(text, old, at + old->byte_length)) { count++; } }
    if (count == 0) { chi_retain(text); return text; }
    int64_t kept = text->byte_length - (old->byte_length == 0 ? 0 : count * old->byte_length);
    if (replacement->byte_length > 0 && count > (INT64_MAX - 17 - kept) / replacement->byte_length) { chi_trap("string size overflow", 20); }
    int64_t length = kept + count * replacement->byte_length;
    chi_string *result = chi_alloc(16 + length + 1, NULL);
    result->byte_length = length;
    result->char_length = text->char_length + count * (replacement->char_length - old->char_length);
    char *out = result->bytes;
    int64_t start = 0;
    for (int64_t i = 0; i < count; i++)
    {
        int64_t at = start;
        if (old->byte_length != 0) { at = find(text, old, start); }
        else if (i > 0) { (void)decode((const unsigned char *)text->bytes, text->byte_length, &at); }
        memcpy(out, text->bytes + start, (size_t)(at - start));
        out += at - start;
        memcpy(out, replacement->bytes, (size_t)replacement->byte_length);
        out += replacement->byte_length;
        start = at + old->byte_length;
    }
    memcpy(out, text->bytes + start, (size_t)(text->byte_length - start));
    result->bytes[length] = 0;
    return result;
}

chi_list *chi_list_unfilled(int64_t count, int64_t size, void **elements); /* lists.c */
chi_list *chi_string_chars(chi_string *text, int32_t bytes)
{
    if (bytes) { return chi_bytes_new(text->bytes, text->byte_length); }
    void *elements;
    chi_list *result = chi_list_unfilled(text->char_length, 4, &elements);
    uint32_t *characters = elements;
    int64_t offset = 0;
    if (text->byte_length == text->char_length)
    {
        for (int64_t i = 0; i < text->char_length; i++) { characters[i] = (unsigned char)text->bytes[i]; }
        return result;
    }
    for (int64_t i = 0; i < text->char_length; i++) { characters[i] = decode((const unsigned char *)text->bytes, text->byte_length, &offset); }
    return result;
}

int32_t chi_int_parse(chi_string *text, int64_t *result)
{
    /* Just digits, few enough to fit whatever they are: the usual case. */
    const char *last = text->bytes + text->byte_length;
    int is_negative = text->bytes[0] == '-';
    uint64_t digits = 0;
    if (text->byte_length > is_negative && text->byte_length <= 18 && chi_digits_read(text->bytes + is_negative, last, &digits) == last)
    {
        *result = is_negative ? -(int64_t)digits : (int64_t)digits;
        return 1;
    }
    if (memchr(text->bytes, 0, (size_t)text->byte_length)) { return 0; }
    errno = 0;
    char *end;
    long long value = strtoll(text->bytes, &end, 10);
    if (errno || end == text->bytes) { return 0; }
    while (*end == ' ' || *end == '\t' || *end == '\r' || *end == '\n' || *end == '\v' || *end == '\f') { end++; }
    if (*end != 0) { return 0; }
    *result = (int64_t)value;
    return 1;
}

int32_t chi_float_parse(chi_string *text, double *result)
{
    chi_decimal decimal;
    const char *stop = chi_decimal_read(text->bytes, text->bytes + text->byte_length, &decimal);
    if (stop == text->bytes + text->byte_length && decimal.whole + decimal.fraction > 0 && chi_decimal_value(&decimal, result)) { return 1; }
    /* Spaces around it, names such as `inf`, hexadecimal digits, and numbers at the edge of what a float holds. */
    if (memchr(text->bytes, 0, (size_t)text->byte_length)) { return 0; }
    errno = 0;
    char *end;
    double value = strtod(text->bytes, &end);
    /* One too small for a float is 0, or as near as floats get to it. */
    if ((errno && isinf(value)) || end == text->bytes) { return 0; }
    while (*end == ' ' || *end == '\t' || *end == '\r' || *end == '\n' || *end == '\v' || *end == '\f') { end++; }
    if (*end != 0) { return 0; }
    *result = value;
    return 1;
}
