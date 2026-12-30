#include "chi_runtime.h"
#include "floats.h"

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* A streaming JSON reader used by generated `fromJson` functions and std.json (11.9, 21.3). The generated code reads
   `failed` itself, so it comes first. */
typedef struct chi_json_reader
{
    int32_t failed;
    const char *text;
    int64_t length;
    int64_t position;
    char message[160];
    chi_string *key;
} chi_json_reader;

static void fail(chi_json_reader *reader, const char *message)
{
    if (reader->failed) { return; }
    reader->failed = 1;
    (void)snprintf(reader->message, sizeof reader->message, "%s at offset %lld", message, (long long)reader->position);
}
static void skip_space(chi_json_reader *reader)
{
    while (reader->position < reader->length)
    {
        char c = reader->text[reader->position];
        if (c != ' ' && c != '\t' && c != '\n' && c != '\r') { break; }
        reader->position++;
    }
}
static int peek_char(chi_json_reader *reader)
{
    skip_space(reader);
    return reader->position < reader->length ? (unsigned char)reader->text[reader->position] : -1;
}
static int literal(chi_json_reader *reader, const char *word)
{
    size_t length = strlen(word);
    if ((int64_t)length <= reader->length - reader->position && memcmp(reader->text + reader->position, word, length) == 0)
    {
        reader->position += (int64_t)length;
        return 1;
    }
    return 0;
}

void *chi_json_reader_new(chi_string *text)
{
    chi_json_reader *reader = calloc(1, sizeof(chi_json_reader));
    if (!reader) { chi_trap("out of memory", 13); }
    reader->text = text->bytes;
    reader->length = text->byte_length;
    return reader;
}
void chi_json_reader_free(void *object)
{
    chi_json_reader *reader = object;
    chi_release(reader->key);
    free(reader);
}
int32_t chi_json_failed(void *reader) { return ((chi_json_reader *)reader)->failed; }
void chi_json_fail(void *reader, chi_string *message)
{
    char buffer[120];
    int64_t length = message->byte_length < 119 ? message->byte_length : 119;
    memcpy(buffer, message->bytes, (size_t)length);
    buffer[length] = 0;
    fail(reader, buffer);
}
chi_string *chi_json_message(void *object)
{
    chi_json_reader *reader = object;
    return chi_string_new(reader->message, (int64_t)strlen(reader->message));
}
int64_t chi_json_position(void *reader) { return ((chi_json_reader *)reader)->position; }
void chi_json_seek(void *reader, int64_t position) { ((chi_json_reader *)reader)->position = position; }

/* 0 null, 1 bool, 2 number, 3 string, 4 array, 5 object, -1 end or invalid. */
int64_t chi_json_peek(void *object)
{
    chi_json_reader *reader = object;
    int c = peek_char(reader);
    switch (c)
    {
        case 'n': return 0;
        case 't': case 'f': return 1;
        case '"': return 3;
        case '[': return 4;
        case '{': return 5;
        default: return c == '-' || (c >= '0' && c <= '9') ? 2 : -1;
    }
}
int32_t chi_json_read_null(void *object)
{
    chi_json_reader *reader = object;
    (void)peek_char(reader);
    if (literal(reader, "null")) { return 1; }
    fail(reader, "expected null");
    return 0;
}
int32_t chi_json_read_bool(void *object)
{
    chi_json_reader *reader = object;
    (void)peek_char(reader);
    if (literal(reader, "true")) { return 1; }
    if (literal(reader, "false")) { return 0; }
    fail(reader, "expected true or false");
    return 0;
}
/* A number as JSON has it: with digits before the point, and after it when there's one. Returns where it ends, or NULL. */
static const char *read_number(chi_json_reader *reader, chi_decimal *decimal)
{
    (void)peek_char(reader);
    const char *end = chi_decimal_read(reader->text + reader->position, reader->text + reader->length, decimal);
    int is_open = end < reader->text + reader->length && (*end == 'e' || *end == 'E');
    return decimal->whole == 0 || (decimal->has_point && decimal->fraction == 0) || (is_open && !decimal->has_exponent) ? NULL : end;
}
double chi_json_read_float(void *object)
{
    chi_json_reader *reader = object;
    chi_decimal decimal;
    const char *end = read_number(reader, &decimal);
    if (!end) { fail(reader, "expected a number"); return 0; }
    double value;
    if (!chi_decimal_value(&decimal, &value))
    {
        char buffer[400];
        int64_t length = end - (reader->text + reader->position);
        if (length >= (int64_t)sizeof buffer) { fail(reader, "number is too long"); return 0; }
        memcpy(buffer, reader->text + reader->position, (size_t)length);
        buffer[length] = 0;
        value = strtod(buffer, NULL);
    }
    reader->position = end - reader->text;
    if (!isfinite(value)) { fail(reader, "number is out of range"); return 0; }
    return value;
}
/* Integers keep their exact value; `minimum` and `maximum` bound the target type, and `maximum` is -1 for u64. */
int64_t chi_json_read_int(void *object, int64_t minimum, int64_t maximum, int32_t is_unsigned)
{
    chi_json_reader *reader = object;
    (void)peek_char(reader);
    const char *at = reader->text + reader->position, *end = reader->text + reader->length;
    int is_negative = at < end && *at == '-';
    if (is_negative) { at++; }
    const char *first = at;
    uint64_t value = 0;
    at = chi_digits_read(at, end, &value);
    /* Up to 19 digits always fit. */
    int is_large = 0;
    if (at - first > 19)
    {
        value = 0;
        for (const char *digit = first; digit < at; digit++)
        {
            uint64_t next = (uint64_t)(*digit - '0');
            if (value > (UINT64_MAX - next) / 10) { is_large = 1; }
            value = value * 10 + next;
        }
    }
    if (at == first || (at < end && (*at == '.' || *at == 'e' || *at == 'E'))) { fail(reader, "expected an integer"); return 0; }
    reader->position = at - reader->text;
    uint64_t limit = is_negative ? 0 - (uint64_t)minimum : (uint64_t)maximum;
    if (is_large || value > limit || (is_unsigned && is_negative)) { fail(reader, "integer is out of range"); return 0; }
    return (int64_t)(is_negative ? 0 - value : value);
}
static void append_utf8(char *buffer, int64_t *length, uint32_t value)
{
    if (value < 0x80) { buffer[(*length)++] = (char)value; }
    else if (value < 0x800) { buffer[(*length)++] = (char)(0xC0 | (value >> 6)); buffer[(*length)++] = (char)(0x80 | (value & 0x3F)); }
    else if (value < 0x10000)
    {
        buffer[(*length)++] = (char)(0xE0 | (value >> 12));
        buffer[(*length)++] = (char)(0x80 | ((value >> 6) & 0x3F));
        buffer[(*length)++] = (char)(0x80 | (value & 0x3F));
    }
    else
    {
        buffer[(*length)++] = (char)(0xF0 | (value >> 18));
        buffer[(*length)++] = (char)(0x80 | ((value >> 12) & 0x3F));
        buffer[(*length)++] = (char)(0x80 | ((value >> 6) & 0x3F));
        buffer[(*length)++] = (char)(0x80 | (value & 0x3F));
    }
}
static int hex4(chi_json_reader *reader, uint32_t *value)
{
    if (reader->length - reader->position < 4) { return 0; }
    *value = 0;
    for (int i = 0; i < 4; i++)
    {
        char c = reader->text[reader->position++];
        *value <<= 4;
        if (c >= '0' && c <= '9') { *value |= (uint32_t)(c - '0'); }
        else if (c >= 'a' && c <= 'f') { *value |= (uint32_t)(c - 'a' + 10); }
        else if (c >= 'A' && c <= 'F') { *value |= (uint32_t)(c - 'A' + 10); }
        else { return 0; }
    }
    return 1;
}
/* Where plain text ends: the first quote, backslash or control character, looked for eight bytes at a time. */
static int64_t plain_end(const char *text, int64_t at, int64_t length)
{
    const uint64_t ones = 0x0101010101010101, tops = 0x8080808080808080;
    for (; at + 8 <= length; at += 8)
    {
        uint64_t bytes;
        memcpy(&bytes, text + at, 8);
        uint64_t quote = bytes ^ ones * '"', slash = bytes ^ ones * '\\';
        /* The lowest marked byte is certain, and those above it don't matter. */
        uint64_t marks = (((quote - ones) & ~quote) | ((slash - ones) & ~slash) | ((bytes - ones * 0x20) & ~bytes)) & tops;
        if (marks) { return at + chi_trailing_zeros(marks) / 8; }
    }
    while (at < length && text[at] != '"' && text[at] != '\\' && (unsigned char)text[at] >= 0x20) { at++; }
    return at;
}

chi_string *chi_json_read_string(void *object)
{
    chi_json_reader *reader = object;
    if (peek_char(reader) != '"') { fail(reader, "expected a string"); return chi_string_new("", 0); }
    reader->position++;
    /* A string without escapes is copied straight from the text, and one with escapes needs at most its own length, since
       escapes only shrink. */
    int64_t end = plain_end(reader->text, reader->position, reader->length);
    if (end < reader->length && reader->text[end] == '"')
    {
        chi_string *result = chi_string_new(reader->text + reader->position, end - reader->position);
        reader->position = end + 1;
        return result;
    }
    while (end < reader->length && reader->text[end] == '\\') { end = plain_end(reader->text, end + 2 < reader->length ? end + 2 : reader->length, reader->length); }
    int64_t span = (end < reader->length ? end : reader->length) - reader->position;
    char *buffer = malloc((size_t)span + 4);
    if (!buffer) { chi_trap("out of memory", 13); }
    int64_t length = 0;
    while (reader->position < reader->length)
    {
        unsigned char c = (unsigned char)reader->text[reader->position++];
        if (c == '"')
        {
            chi_string *result = chi_string_new(buffer, length);
            free(buffer);
            return result;
        }
        if (c < 0x20) { break; }
        if (c != '\\')
        {
            int64_t plain = plain_end(reader->text, reader->position, reader->length), count = plain - reader->position + 1;
            memcpy(buffer + length, reader->text + reader->position - 1, (size_t)count);
            length += count;
            reader->position = plain;
            continue;
        }
        if (reader->position >= reader->length) { break; }
        char escape = reader->text[reader->position++];
        switch (escape)
        {
            case '"': buffer[length++] = '"'; break;
            case '\\': buffer[length++] = '\\'; break;
            case '/': buffer[length++] = '/'; break;
            case 'b': buffer[length++] = '\b'; break;
            case 'f': buffer[length++] = '\f'; break;
            case 'n': buffer[length++] = '\n'; break;
            case 'r': buffer[length++] = '\r'; break;
            case 't': buffer[length++] = '\t'; break;
            case 'u':
            {
                uint32_t value;
                if (!hex4(reader, &value)) { goto invalid; }
                if (value >= 0xD800 && value <= 0xDBFF)
                {
                    uint32_t low;
                    if (reader->length - reader->position < 6 || reader->text[reader->position] != '\\' || reader->text[reader->position + 1] != 'u') { goto invalid; }
                    reader->position += 2;
                    if (!hex4(reader, &low) || low < 0xDC00 || low > 0xDFFF) { goto invalid; }
                    value = 0x10000 + ((value - 0xD800) << 10) + (low - 0xDC00);
                }
                else if (value >= 0xDC00 && value <= 0xDFFF) { goto invalid; }
                append_utf8(buffer, &length, value);
                break;
            }
            default: goto invalid;
        }
    }
invalid:
    free(buffer);
    fail(reader, "invalid string");
    return chi_string_new("", 0);
}
int32_t chi_json_begin_array(void *object)
{
    chi_json_reader *reader = object;
    if (peek_char(reader) != '[') { fail(reader, "expected an array"); return 0; }
    reader->position++;
    return 1;
}
int32_t chi_json_begin_object(void *object)
{
    chi_json_reader *reader = object;
    if (peek_char(reader) != '{') { fail(reader, "expected an object"); return 0; }
    reader->position++;
    return 1;
}
/* Before each element: 1 when another element follows, 0 at the closing bracket. */
int32_t chi_json_next_item(void *object, int64_t index)
{
    chi_json_reader *reader = object;
    if (reader->failed) { return 0; }
    int c = peek_char(reader);
    if (c == ']') { reader->position++; return 0; }
    if (index > 0)
    {
        if (c != ',') { fail(reader, "expected , or ]"); return 0; }
        reader->position++;
    }
    return 1;
}
/* Before each member: its key, or null at the closing brace (reported by chi_json_failed on errors). */
chi_string *chi_json_next_key(void *object, int64_t index)
{
    chi_json_reader *reader = object;
    if (reader->failed) { return NULL; }
    int c = peek_char(reader);
    if (c == '}') { reader->position++; return NULL; }
    if (index > 0)
    {
        if (c != ',') { fail(reader, "expected , or }"); return NULL; }
        reader->position++;
    }
    chi_string *key = chi_json_read_string(reader);
    if (reader->failed) { chi_release(key); return NULL; }
    if (peek_char(reader) != ':') { chi_release(key); fail(reader, "expected :"); return NULL; }
    reader->position++;
    return key;
}
/* Before each member of an object that becomes a struct: the number of the field with its name, -1 when no field has it,
   or -2 at the closing brace and when the text is wrong. `expected` is the field to try first: members mostly come in
   the order of the fields. */
int64_t chi_json_next_field(void *object, int64_t index, chi_string *const *names, int64_t count, int64_t expected)
{
    chi_json_reader *reader = object;
    if (reader->failed) { return -2; }
    int c = peek_char(reader);
    if (c == '}') { reader->position++; return -2; }
    if (index > 0)
    {
        if (c != ',') { fail(reader, "expected , or }"); return -2; }
        reader->position++;
        c = peek_char(reader);
    }
    const char *name = reader->text + reader->position + 1;
    if (c == '"' && expected < count)
    {
        int64_t length = names[expected]->byte_length;
        if (reader->length - reader->position > length + 2 && memcmp(name, names[expected]->bytes, (size_t)length) == 0 && name[length] == '"')
        {
            reader->position += length + 2;
            if (peek_char(reader) != ':') { fail(reader, "expected :"); return -2; }
            reader->position++;
            return expected;
        }
    }
    int64_t end = c == '"' ? plain_end(reader->text, reader->position + 1, reader->length) : reader->length;
    chi_string *key = NULL;
    int64_t length;
    if (end < reader->length && reader->text[end] == '"')
    {
        length = reader->text + end - name;
        reader->position = end + 1;
    }
    else
    {
        key = chi_json_read_string(reader);
        name = key->bytes;
        length = key->byte_length;
    }
    int64_t found = -1;
    for (int64_t i = 0; i < count; i++)
    {
        int64_t field = expected + i < count ? expected + i : expected + i - count;
        if (names[field]->byte_length == length && memcmp(names[field]->bytes, name, (size_t)length) == 0) { found = field; break; }
    }
    chi_release(key);
    if (reader->failed) { return -2; }
    if (peek_char(reader) != ':') { fail(reader, "expected :"); return -2; }
    reader->position++;
    return found;
}
int32_t chi_json_skip(void *object)
{
    chi_json_reader *reader = object;
    switch (chi_json_peek(reader))
    {
        case 0: return chi_json_read_null(reader);
        case 1: (void)chi_json_read_bool(reader); return !reader->failed;
        case 2: (void)chi_json_read_float(reader); return !reader->failed;
        case 3: chi_release(chi_json_read_string(reader)); return !reader->failed;
        case 4:
        {
            if (!chi_json_begin_array(reader)) { return 0; }
            for (int64_t i = 0; chi_json_next_item(reader, i); i++) { if (!chi_json_skip(reader)) { return 0; } }
            return !reader->failed;
        }
        case 5:
        {
            if (!chi_json_begin_object(reader)) { return 0; }
            for (int64_t i = 0;; i++)
            {
                chi_string *key = chi_json_next_key(reader, i);
                if (!key) { return !reader->failed; }
                chi_release(key);
                if (!chi_json_skip(reader)) { return 0; }
            }
        }
        default: fail(reader, "expected a value"); return 0;
    }
}
/* Whether only whitespace remains. */
int32_t chi_json_finish(void *object)
{
    chi_json_reader *reader = object;
    if (reader->failed) { return 0; }
    if (peek_char(reader) != -1) { fail(reader, "unexpected text after the value"); return 0; }
    return 1;
}

/* Member access for code written in Chimera, which can't hold a null string. */
int32_t chi_json_next_member(void *object, int64_t index)
{
    chi_json_reader *reader = object;
    chi_release(reader->key);
    reader->key = chi_json_next_key(reader, index);
    return reader->key != NULL;
}
chi_string *chi_json_member_key(void *object)
{
    chi_json_reader *reader = object;
    if (!reader->key) { return chi_string_new("", 0); }
    chi_retain(reader->key);
    return reader->key;
}
/* A JSON string holding exactly one Unicode scalar value. */
int64_t chi_json_read_char(void *object)
{
    chi_json_reader *reader = object;
    chi_string *text = chi_json_read_string(reader);
    int64_t value = 0;
    if (!reader->failed)
    {
        chi_list *chars = chi_string_chars(text, 0);
        if (chars->length != 1) { fail(reader, "expected one character"); }
        else { value = *(uint32_t *)chi_list_at(chars, 0); }
        chi_release(chars);
    }
    chi_release(text);
    return value;
}

/* What `toJson()` writes into: a string that nobody else has yet, whose lengths are set when it's done. */
typedef struct chi_json_writer
{
    chi_string *text;
    int64_t length, capacity;
} chi_json_writer;

static char *room_for(chi_json_writer *writer, int64_t more)
{
    if (writer->capacity - writer->length < more)
    {
        if (writer->length > INT64_MAX / 4 - more) { chi_trap("string size overflow", 20); }
        int64_t capacity = (writer->length + more) * 2;
        if (capacity < 64) { capacity = 64; }
        if (!writer->text) { writer->text = chi_string_new("", 0); }
        writer->text = chi_object_resize(writer->text, sizeof(chi_header) + 16 + (size_t)capacity + 1);
        writer->capacity = capacity;
    }
    return writer->text->bytes + writer->length;
}
static void write_bytes(chi_json_writer *writer, const char *bytes, int64_t length)
{
    memcpy(room_for(writer, length), bytes, (size_t)length);
    writer->length += length;
}
/* Text that's JSON already, such as brackets and names. */
void chi_json_write(void *writer, chi_string *text) { write_bytes(writer, text->bytes, text->byte_length); }
void chi_json_write_int(void *object, int64_t value, int32_t is_unsigned)
{
    chi_json_writer *writer = object;
    char digits[24], *end = digits + sizeof digits;
    int is_negative = !is_unsigned && value < 0;
    char *start = chi_decimal_write(end, is_negative ? 0 - (uint64_t)value : (uint64_t)value);
    if (is_negative) { *--start = '-'; }
    write_bytes(writer, start, end - start);
}
/* JSON has no NaN or infinity, so they become null. */
void chi_json_write_float(void *object, double value, int32_t bits)
{
    chi_json_writer *writer = object;
    if (!isfinite(value)) { write_bytes(writer, "null", 4); return; }
    writer->length += chi_float_write(value, bits, room_for(writer, chi_float_room));
}
void chi_json_write_bool(void *writer, int32_t value) { write_bytes(writer, value ? "true" : "false", value ? 4 : 5); }
static void write_quoted(chi_json_writer *writer, const char *bytes, int64_t length)
{
    char *out = room_for(writer, length + 2);
    *out = '"';
    writer->length++;
    for (int64_t at = 0;;)
    {
        int64_t plain = plain_end(bytes, at, length);
        write_bytes(writer, bytes + at, plain - at);
        if (plain == length) { break; }
        unsigned char c = (unsigned char)bytes[plain];
        char short_form = c == '"' || c == '\\' ? (char)c : c == '\n' ? 'n' : c == '\r' ? 'r' : c == '\t' ? 't' : c == '\b' ? 'b' : c == '\f' ? 'f' : 0;
        char escape[6] = { '\\', short_form, '0', '0', "0123456789abcdef"[c >> 4], "0123456789abcdef"[c & 15] };
        if (!short_form) { escape[1] = 'u'; }
        write_bytes(writer, escape, short_form ? 2 : 6);
        at = plain + 1;
    }
    write_bytes(writer, "\"", 1);
}
void chi_json_write_string(void *writer, chi_string *text) { write_quoted(writer, text->bytes, text->byte_length); }
void chi_json_write_char(void *writer, uint32_t value)
{
    chi_string *text = chi_char_string(value);
    chi_json_write_string(writer, text);
    chi_release(text);
}
/* The text, which the caller owns. */
chi_string *chi_json_written(void *object)
{
    chi_json_writer *writer = object;
    chi_string *text = writer->text ? writer->text : chi_string_new("", 0);
    /* Growing left room for as much again, which a large text that's kept shouldn't hold on to. */
    text = chi_object_trim(text, sizeof(chi_header) + 16 + (size_t)writer->length + 1);
    text->byte_length = writer->length;
    text->char_length = chi_char_count(text->bytes, writer->length);
    text->bytes[writer->length] = 0;
    writer->text = NULL;
    writer->length = writer->capacity = 0;
    return text;
}
chi_string *chi_json_quote(chi_string *text)
{
    chi_json_writer writer = { 0 };
    chi_json_write_string(&writer, text);
    return chi_json_written(&writer);
}
