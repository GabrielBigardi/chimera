#include "chi_runtime.h"

#include <errno.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* A streaming JSON reader used by generated `fromJson` functions and std.json (11.9, 21.3). */
typedef struct chi_json_reader
{
    const char *text;
    int64_t length;
    int64_t position;
    int32_t failed;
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
static int64_t number_end(chi_json_reader *reader, int *is_integer)
{
    int64_t end = reader->position;
    *is_integer = 1;
    if (end < reader->length && reader->text[end] == '-') { end++; }
    int64_t digits = end;
    while (end < reader->length && reader->text[end] >= '0' && reader->text[end] <= '9') { end++; }
    if (end == digits) { return -1; }
    if (end < reader->length && reader->text[end] == '.')
    {
        *is_integer = 0;
        end++;
        int64_t fraction = end;
        while (end < reader->length && reader->text[end] >= '0' && reader->text[end] <= '9') { end++; }
        if (end == fraction) { return -1; }
    }
    if (end < reader->length && (reader->text[end] == 'e' || reader->text[end] == 'E'))
    {
        *is_integer = 0;
        end++;
        if (end < reader->length && (reader->text[end] == '+' || reader->text[end] == '-')) { end++; }
        int64_t exponent = end;
        while (end < reader->length && reader->text[end] >= '0' && reader->text[end] <= '9') { end++; }
        if (end == exponent) { return -1; }
    }
    return end;
}
double chi_json_read_float(void *object)
{
    chi_json_reader *reader = object;
    (void)peek_char(reader);
    int integer;
    int64_t end = number_end(reader, &integer);
    if (end < 0) { fail(reader, "expected a number"); return 0; }
    char buffer[400];
    int64_t length = end - reader->position;
    if (length >= (int64_t)sizeof buffer) { fail(reader, "number is too long"); return 0; }
    memcpy(buffer, reader->text + reader->position, (size_t)length);
    buffer[length] = 0;
    reader->position = end;
    double value = strtod(buffer, NULL);
    if (!isfinite(value)) { fail(reader, "number is out of range"); return 0; }
    return value;
}
/* Integers keep their exact value; `minimum` and `maximum` bound the target type. */
int64_t chi_json_read_int(void *object, int64_t minimum, int64_t maximum, int32_t is_unsigned)
{
    chi_json_reader *reader = object;
    (void)peek_char(reader);
    int integer;
    int64_t end = number_end(reader, &integer);
    if (end < 0 || !integer) { fail(reader, "expected an integer"); return 0; }
    char buffer[40];
    int64_t length = end - reader->position;
    if (length >= (int64_t)sizeof buffer) { fail(reader, "integer is out of range"); return 0; }
    memcpy(buffer, reader->text + reader->position, (size_t)length);
    buffer[length] = 0;
    reader->position = end;
    errno = 0;
    if (is_unsigned)
    {
        if (buffer[0] == '-') { fail(reader, "integer is out of range"); return 0; }
        unsigned long long value = strtoull(buffer, NULL, 10);
        if (errno == ERANGE || (maximum >= 0 && value > (unsigned long long)maximum)) { fail(reader, "integer is out of range"); return 0; }
        return (int64_t)value;
    }
    long long value = strtoll(buffer, NULL, 10);
    if (errno == ERANGE || value < minimum || value > maximum) { fail(reader, "integer is out of range"); return 0; }
    return (int64_t)value;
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
chi_string *chi_json_read_string(void *object)
{
    chi_json_reader *reader = object;
    if (peek_char(reader) != '"') { fail(reader, "expected a string"); return chi_string_new("", 0); }
    reader->position++;
    /* Find the closing quote first: a string without escapes is copied straight from the text,
       and one with escapes needs at most its own length, since escapes only shrink. */
    int64_t end = reader->position;
    int escaped = 0;
    while (end < reader->length && reader->text[end] != '"')
    {
        if ((unsigned char)reader->text[end] < 0x20) { break; }
        if (reader->text[end] == '\\') { escaped = 1; end++; }
        end++;
    }
    if (end < reader->length && reader->text[end] == '"' && !escaped)
    {
        chi_string *result = chi_string_new(reader->text + reader->position, end - reader->position);
        reader->position = end + 1;
        return result;
    }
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
        if (c != '\\') { buffer[length++] = (char)c; continue; }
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
