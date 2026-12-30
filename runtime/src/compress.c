#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

/* std.compress (21.3): DEFLATE (RFC 1951), and the zlib (RFC 1950) and gzip (RFC 1952) formats
   around it. The compressor finds repeats with hash chains, and writes each block with whichever
   is smallest: its own Huffman codes, the fixed ones, or the bytes as they are. The decompressor
   reads any valid stream. Both run without the task baton, so other tasks keep going while they
   work. */

enum { status_ok = 0, status_other = 4 };

static void *memory(size_t size)
{
    void *block = malloc(size);
    if (!block) { chi_trap("out of memory", 13); }
    return block;
}

static uint32_t load4(const unsigned char *from)
{
    uint32_t value;
    memcpy(&value, from, sizeof value);
    return value;
}

/* Every system that Chimera runs on puts the lowest byte first, as DEFLATE does. */
static uint64_t load8(const unsigned char *from)
{
    uint64_t value;
    memcpy(&value, from, sizeof value);
    return value;
}

static int lowest_bit(uint64_t value)
{
#if defined(__clang__) || defined(__GNUC__)
    return __builtin_ctzll(value);
#else
    int bit = 0;
    while (!(value & 1)) { value >>= 1; bit++; }
    return bit;
#endif
}

/* The position of the highest bit of a value that isn't 0. */
static int highest_bit(uint32_t value)
{
#if defined(__clang__) || defined(__GNUC__)
    return 31 - __builtin_clz(value);
#else
    int bit = 0;
    while (value >>= 1) { bit++; }
    return bit;
#endif
}

/* ---- Tables ---- */

static const uint16_t length_base[29] = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
static const uint8_t length_extra[29] = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
static const uint16_t distance_base[30] = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
static const uint8_t distance_extra[30] = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
static const uint8_t length_order[19] = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

/* The code of each length of a repeat. */
static uint8_t length_codes[259];

/* Huffman codes go out most significant bit first, so they're reversed into the LSB-first stream. */
static uint32_t reverse(uint32_t code, int length)
{
    uint32_t result = 0;
    for (int i = 0; i < length; i++) { result = (result << 1) | ((code >> i) & 1); }
    return result;
}

/* The code of a distance: two for each power of two, from 5 on. */
static int distance_code(uint32_t distance)
{
    uint32_t from = distance - 1;
    if (from < 4) { return (int)from; }
    int high = highest_bit(from);
    return 2 * high + (int)(from >> (high - 1) & 1);
}

/* ---- Decompressing ---- */

/* An entry of a decoding table: how many bits it takes, what it stands for, and for a length or a distance the value that
   it starts from and how many more bits add to it. A code longer than the table's index has an entry for its first bits,
   with where the table for the others starts and how many bits those can be. */
enum { kind_literal, kind_base, kind_end, kind_longer, kind_invalid };
enum { literal_index = 11, distance_index = 8, literal_entries = 2048 + 288 * 16, distance_entries = 256 + 32 * 128, length_entries = 128 };

static uint32_t entry_of(int kind, int bits, int extra, uint32_t value) { return value << 16 | (uint32_t)extra << 8 | (uint32_t)kind << 5 | (uint32_t)bits; }
static int bits_in(uint32_t entry) { return (int)(entry & 31); }
static int kind_in(uint32_t entry) { return (int)(entry >> 5 & 7); }
static int extra_in(uint32_t entry) { return (int)(entry >> 8 & 31); }

enum { table_literals, table_distances, table_lengths };

static uint32_t entry_for(int table, int symbol, int bits)
{
    if (table == table_lengths) { return entry_of(kind_literal, bits, 0, (uint32_t)symbol); }
    if (table == table_distances)
    {
        return symbol < 30 ? entry_of(kind_base, bits, distance_extra[symbol], distance_base[symbol]) : entry_of(kind_invalid, bits, 0, 0);
    }
    if (symbol < 256) { return entry_of(kind_literal, bits, 0, (uint32_t)symbol); }
    if (symbol == 256) { return entry_of(kind_end, bits, 0, 0); }
    return symbol < 286 ? entry_of(kind_base, bits, length_extra[symbol - 257], length_base[symbol - 257]) : entry_of(kind_invalid, bits, 0, 0);
}

/* Makes the decoding table for code lengths, looked up by the next `index` bits. Returns 0 when there are more codes than
   fit. One that's incomplete is allowed, as RFC 1951 lets a single distance code be: what isn't a code is invalid. */
static int build(uint32_t *entries, int index, int table, const uint8_t *lengths, int count)
{
    int counts[16] = { 0 }, left = 1;
    uint32_t next[16] = { 0 }, code = 0;
    for (int i = 0; i < count; i++) { counts[lengths[i]]++; }
    counts[0] = 0;
    for (int bits = 1; bits < 16; bits++)
    {
        left = left * 2 - counts[bits];
        if (left < 0) { return 0; }
        code = (code + (uint32_t)counts[bits - 1]) << 1;
        next[bits] = code;
    }
    uint32_t size = 1u << index;
    for (uint32_t i = 0; i < size; i++) { entries[i] = entry_of(kind_invalid, 0, 0, 0); }
    /* The most bits that any code with these first ones has left. */
    uint8_t rest[1 << literal_index];
    uint16_t codes[320];
    int has_longer = 0;
    for (int i = 0; i < count; i++)
    {
        int bits = lengths[i];
        if (!bits) { continue; }
        uint32_t reversed = reverse(next[bits]++, bits);
        codes[i] = (uint16_t)reversed;
        if (bits <= index)
        {
            uint32_t entry = entry_for(table, i, bits);
            for (uint32_t at = reversed; at < size; at += 1u << bits) { entries[at] = entry; }
            continue;
        }
        if (!has_longer) { memset(rest, 0, size); has_longer = 1; }
        uint32_t first = reversed & (size - 1);
        if (bits - index > rest[first]) { rest[first] = (uint8_t)(bits - index); }
    }
    if (!has_longer) { return 1; }
    uint32_t used = size;
    for (int i = 0; i < count; i++)
    {
        int bits = lengths[i];
        if (bits <= index) { continue; }
        uint32_t first = codes[i] & (size - 1);
        if (kind_in(entries[first]) != kind_longer)
        {
            entries[first] = entry_of(kind_longer, index, rest[first], used);
            for (uint32_t k = 0; k < 1u << rest[first]; k++) { entries[used + k] = entry_of(kind_invalid, 0, 0, 0); }
            used += 1u << rest[first];
        }
        uint32_t entry = entry_for(table, i, bits - index), start = entries[first] >> 16;
        for (uint32_t at = codes[i] >> index; at < 1u << rest[first]; at += 1u << (bits - index)) { entries[start + at] = entry; }
    }
    return 1;
}

typedef struct
{
    const unsigned char *data;
    size_t length, position;
    /* The bits read from the data that haven't been used, the next one lowest, and how many there are. After the data's end
       they go on as zeros, which `missing` counts in bytes. */
    uint64_t bits;
    int count, missing;
    unsigned char *out;
    size_t out_length, out_capacity, limit;
    const char *error;
    uint32_t *literals, *distances;
} inflater;

/* What copies may write past their end. */
enum { slack = 32, longest = 258 };

/* At least 56 bits, when the data has as many. */
static inline void refill(inflater *s)
{
    if (s->length - s->position >= 8)
    {
        s->bits |= load8(s->data + s->position) << s->count;
        int taken = (63 - s->count) >> 3;
        s->position += (size_t)taken;
        s->count += taken * 8;
        return;
    }
    while (s->count <= 56)
    {
        if (s->position < s->length) { s->bits |= (uint64_t)s->data[s->position++] << s->count; }
        else { s->missing++; }
        s->count += 8;
    }
}

/* Whether bits were used that aren't in the data. */
static int is_past_end(const inflater *s) { return s->missing * 8 > s->count; }

static uint32_t take_bits(inflater *s, int count)
{
    refill(s);
    uint32_t value = (uint32_t)(s->bits & ((1ull << count) - 1));
    s->bits >>= count;
    s->count -= count;
    if (is_past_end(s)) { s->error = "the data ends early"; }
    return value;
}

static void make_room(inflater *s, size_t more)
{
    if (s->out_capacity - s->out_length >= more) { return; }
    size_t capacity = s->out_capacity * 2 + more;
    unsigned char *grown = realloc(s->out, capacity);
    if (!grown) { chi_trap("out of memory", 13); }
    s->out = grown;
    s->out_capacity = capacity;
}

/* Reads a block's symbols. */
static void inflate_codes(inflater *s)
{
    const uint32_t *literals = s->literals, *distances = s->distances;
    for (;;)
    {
        if (s->out_length > s->limit) { s->error = "the data expands past the limit"; return; }
        make_room(s, 65536 + longest + slack);
        /* These hold for as many symbols as there's room for. */
        unsigned char *out = s->out + s->out_length, *stop = s->out + s->out_capacity - longest - slack;
        if ((size_t)(stop - s->out) > s->limit + 1) { stop = s->out + s->limit + 1; }
        uint64_t bits;
        int count;
        while (out < stop)
        {
            refill(s);
            bits = s->bits;
            count = s->count;
            uint32_t entry = literals[bits & ((1 << literal_index) - 1)];
            /* Up to three literals fit in what a refill gives, with a length after them. */
            if (kind_in(entry) == kind_literal)
            {
                bits >>= bits_in(entry); count -= bits_in(entry);
                *out++ = (unsigned char)(entry >> 16);
                entry = literals[bits & ((1 << literal_index) - 1)];
                if (kind_in(entry) == kind_literal)
                {
                    bits >>= bits_in(entry); count -= bits_in(entry);
                    *out++ = (unsigned char)(entry >> 16);
                    entry = literals[bits & ((1 << literal_index) - 1)];
                }
            }
            if (kind_in(entry) == kind_longer)
            {
                bits >>= literal_index; count -= literal_index;
                entry = literals[(entry >> 16) + (bits & ((1u << extra_in(entry)) - 1))];
            }
            bits >>= bits_in(entry); count -= bits_in(entry);
            int kind = kind_in(entry);
            if (kind == kind_literal)
            {
                *out++ = (unsigned char)(entry >> 16);
                s->bits = bits; s->count = count;
                if (s->missing && is_past_end(s)) { s->error = "the data ends early"; return; }
                continue;
            }
            if (kind != kind_base)
            {
                s->bits = bits; s->count = count;
                s->out_length = (size_t)(out - s->out);
                if (is_past_end(s)) { s->error = "the data ends early"; }
                else if (kind == kind_invalid) { s->error = "the data has an invalid code"; }
                else if (s->out_length > s->limit) { s->error = "the data expands past the limit"; }
                return;
            }
            size_t length = (entry >> 16) + (size_t)(bits & ((1u << extra_in(entry)) - 1));
            bits >>= extra_in(entry); count -= extra_in(entry);
            s->bits = bits; s->count = count;
            refill(s);
            bits = s->bits; count = s->count;
            entry = distances[bits & ((1 << distance_index) - 1)];
            if (kind_in(entry) == kind_longer)
            {
                bits >>= distance_index; count -= distance_index;
                entry = distances[(entry >> 16) + (bits & ((1u << extra_in(entry)) - 1))];
            }
            bits >>= bits_in(entry); count -= bits_in(entry);
            size_t distance = (entry >> 16) + (size_t)(bits & ((1u << extra_in(entry)) - 1));
            int is_valid = kind_in(entry) == kind_base;
            bits >>= extra_in(entry); count -= extra_in(entry);
            s->bits = bits; s->count = count;
            if (s->missing && is_past_end(s)) { s->error = "the data ends early"; return; }
            if (!is_valid) { s->error = "the data has an invalid distance code"; return; }
            if (distance > (size_t)(out - s->out)) { s->error = "the data refers back past its start"; return; }
            const unsigned char *from = out - distance;
            unsigned char *end = out + length;
            if (distance >= 16)
            {
                do { memcpy(out, from, 16); out += 16; from += 16; } while (out < end);
            }
            else if (distance == 1) { memset(out, *from, length); }
            else
            {
                /* The bytes repeat every `distance`, so also at the first multiple of it that's 8 or more. */
                for (int i = 0; i < 16; i++) { out[i] = from[i]; }
                size_t step = distance;
                while (step < 8) { step += distance; }
                out += 16;
                from = out - step;
                while (out < end) { memcpy(out, from, 8); out += 8; from += 8; }
            }
            out = end;
        }
        s->out_length = (size_t)(out - s->out);
    }
}

/* Tables shared by every call, built while the task baton is held (prepare), so two tasks
   working at once only ever read them. */
static uint32_t crc_tables[8][256];
static int tables_ready;

static void prepare(void)
{
    if (tables_ready) { return; }
    for (uint32_t i = 0; i < 256; i++)
    {
        uint32_t value = i;
        for (int bit = 0; bit < 8; bit++) { value = value & 1 ? 0xedb88320u ^ (value >> 1) : value >> 1; }
        crc_tables[0][i] = value;
    }
    for (int table = 1; table < 8; table++)
    {
        for (int i = 0; i < 256; i++) { crc_tables[table][i] = crc_tables[table - 1][i] >> 8 ^ crc_tables[0][crc_tables[table - 1][i] & 255]; }
    }
    for (int code = 0; code < 29; code++)
    {
        for (int length = length_base[code]; length <= 258 && length < length_base[code] + (1 << length_extra[code]); length++) { length_codes[length] = (uint8_t)code; }
    }
    tables_ready = 1;
}

/* The bytes of the data that no code used go back. */
static void align_input(inflater *s)
{
    int whole = s->count >> 3;
    s->position -= (size_t)(whole - s->missing);
    s->bits = 0;
    s->count = 0;
    s->missing = 0;
}

static void inflate_stream(inflater *s)
{
    int last;
    do
    {
        last = (int)take_bits(s, 1);
        int type = (int)take_bits(s, 2);
        if (s->error) { return; }
        if (type == 0)
        {
            align_input(s);
            if (s->position + 4 > s->length) { s->error = "the data ends early"; return; }
            unsigned size = s->data[s->position] | (unsigned)s->data[s->position + 1] << 8;
            unsigned check = s->data[s->position + 2] | (unsigned)s->data[s->position + 3] << 8;
            s->position += 4;
            if ((size ^ 0xffffu) != check) { s->error = "a stored block's length is damaged"; return; }
            if (s->position + size > s->length) { s->error = "the data ends early"; return; }
            if (size > s->limit - s->out_length) { s->error = "the data expands past the limit"; return; }
            make_room(s, size + slack);
            if (size) { memcpy(s->out + s->out_length, s->data + s->position, size); }
            s->out_length += size;
            s->position += size;
        }
        else if (type == 1)
        {
            uint8_t lengths[288];
            for (int i = 0; i < 288; i++) { lengths[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8; }
            build(s->literals, literal_index, table_literals, lengths, 288);
            memset(lengths, 5, 32);
            build(s->distances, distance_index, table_distances, lengths, 32);
            inflate_codes(s);
        }
        else if (type == 2)
        {
            int literal_count = (int)take_bits(s, 5) + 257, distance_count = (int)take_bits(s, 5) + 1, order_count = (int)take_bits(s, 4) + 4;
            if (s->error) { return; }
            if (literal_count > 286 || distance_count > 30) { s->error = "the data has too many codes"; return; }
            uint8_t lengths[320] = { 0 };
            for (int i = 0; i < order_count; i++) { lengths[length_order[i]] = (uint8_t)take_bits(s, 3); }
            uint32_t length_table[length_entries];
            if (!build(length_table, 7, table_lengths, lengths, 19)) { s->error = "the data has an invalid code length code"; return; }
            memset(lengths, 0, sizeof lengths);
            for (int i = 0; i < literal_count + distance_count;)
            {
                refill(s);
                uint32_t entry = length_table[s->bits & 127];
                s->bits >>= bits_in(entry);
                s->count -= bits_in(entry);
                if (is_past_end(s)) { s->error = "the data ends early"; return; }
                if (kind_in(entry) == kind_invalid) { s->error = "the data has an invalid code"; return; }
                int symbol = (int)(entry >> 16);
                if (symbol < 16) { lengths[i++] = (uint8_t)symbol; continue; }
                int value = 0, repeat;
                if (symbol == 16)
                {
                    if (i == 0) { s->error = "the data repeats a length that isn't there"; return; }
                    value = lengths[i - 1];
                    repeat = 3 + (int)take_bits(s, 2);
                }
                else if (symbol == 17) { repeat = 3 + (int)take_bits(s, 3); }
                else { repeat = 11 + (int)take_bits(s, 7); }
                if (s->error) { return; }
                if (i + repeat > literal_count + distance_count) { s->error = "the data has too many code lengths"; return; }
                while (repeat--) { lengths[i++] = (uint8_t)value; }
            }
            if (lengths[256] == 0) { s->error = "the data has no end-of-block code"; return; }
            if (!build(s->literals, literal_index, table_literals, lengths, literal_count) ||
                !build(s->distances, distance_index, table_distances, lengths + literal_count, distance_count))
            { s->error = "the data has an invalid Huffman code"; return; }
            inflate_codes(s);
        }
        else { s->error = "the data has an invalid block type"; return; }
        if (s->error) { return; }
    } while (!last);
    align_input(s);
}

/* ---- Compressing ---- */

/* How hard each level looks: how many earlier places to compare, the length that's good enough to stop at, and whether to
   see first if a repeat that starts a byte or two later is longer. */
typedef struct { int depth, nice, lazy; } effort;
static const effort efforts[10] =
{
    { 0, 0, 0 }, { 2, 12, 0 }, { 4, 16, 0 }, { 8, 24, 0 }, { 8, 32, 1 }, { 12, 40, 1 }, { 18, 56, 1 }, { 40, 100, 1 }, { 120, 200, 2 }, { 600, 258, 2 },
};

enum { window_size = 32768, most_hash_bits = 16, short_hash_bits = 12, most_symbols = 60000, shortest_block = 10000, longest_block = 400000, checked_symbols = 512 };

/* A repeat of `length` bytes from `distance` back, or a literal, whose distance is 0. */
typedef struct { uint16_t length, distance; } lz_symbol;

typedef struct
{
    const unsigned char *data;
    size_t length;
    /* The last place with each hash of four bytes, and before each place in the window the one with the same hash. Repeats
       of three bytes are only worth it nearby, so the last place is enough for them. Only the places' low 16 bits are kept,
       which makes the tables fit in faster caches: an entry that's older than those can tell seems closer than it is, but
       what's there is compared, so it's a repeat all the same or none. */
    uint16_t *head, *previous, *short_head;
    int hash_bits, depth, nice;
} matcher;

static uint32_t hash4(const matcher *m, uint32_t bytes) { return bytes * 2654435761u >> (32 - m->hash_bits); }
static uint32_t hash3(uint32_t bytes) { return (bytes << 8) * 2654435761u >> (32 - short_hash_bits); }

static void insert(matcher *m, size_t position)
{
    if (position + 4 > m->length) { return; }
    uint32_t bytes = load4(m->data + position), h = hash4(m, bytes);
    m->previous[position & (window_size - 1)] = m->head[h];
    m->head[h] = (uint16_t)position;
    m->short_head[hash3(bytes)] = (uint16_t)position;
}

/* How many bytes are the same at two places, up to `limit`. */
static size_t common(const unsigned char *a, const unsigned char *b, size_t limit)
{
    size_t length = 0;
    while (length + 8 <= limit)
    {
        uint64_t difference = load8(a + length) ^ load8(b + length);
        if (difference) { return length + (size_t)(lowest_bit(difference) >> 3); }
        length += 8;
    }
    while (length < limit && a[length] == b[length]) { length++; }
    return length;
}

/* The longest repeat at a place, if it's longer than `best`, and adds the place for later ones. */
static int find_match(matcher *m, size_t position, int best, int depth, uint32_t *distance)
{
    if (position + 4 > m->length) { return 0; }
    const unsigned char *data = m->data, *here = data + position;
    size_t limit = m->length - position < longest ? m->length - position : longest;
    uint32_t bytes = load4(here), h = hash4(m, bytes), short_h = hash3(bytes);
    uint16_t now = (uint16_t)position, candidate = m->head[h], near = m->short_head[short_h];
    m->previous[position & (window_size - 1)] = candidate;
    m->head[h] = now;
    m->short_head[short_h] = now;
    int found = 0;
    if (best < 3)
    {
        uint32_t back = (uint16_t)(now - near);
        if (back - 1 < 4096 && !((load4(here - back) ^ bytes) & 0xFFFFFF)) { best = found = 3; *distance = back; }
        else { best = 3; }
    }
    if ((size_t)best >= limit) { return found; }
    uint32_t last = 0;
    while (depth-- > 0)
    {
        uint32_t back = (uint16_t)(now - candidate);
        if (back - 1 >= window_size || back <= last) { break; }
        last = back;
        const unsigned char *there = here - back;
        /* It's only longer if the bytes up to there are the same too. */
        if (load4(there + best - 3) == load4(here + best - 3) && load4(there) == bytes)
        {
            size_t length = common(there, here, limit);
            if ((int)length > best)
            {
                best = found = (int)length;
                *distance = back;
                if (best >= m->nice || length == limit) { break; }
            }
        }
        candidate = m->previous[candidate & (window_size - 1)];
    }
    return found;
}

/* Code lengths of at most `limit` bits for symbols with these frequencies: an optimal Huffman
   code, then lengths past the limit folded back in while keeping the code complete. */
static void code_lengths(const uint32_t *frequency, int count, int limit, uint8_t *lengths)
{
    uint64_t sorted[320];
    int used = 0;
    memset(lengths, 0, (size_t)count);
    for (int i = 0; i < count; i++) { if (frequency[i]) { sorted[used++] = (uint64_t)frequency[i] << 16 | (uint64_t)i; } }
    if (used == 0) { return; }
    if (used == 1) { lengths[sorted[0] & 0xFFFF] = 1; return; }
    /* The used symbols by frequency (a shell sort: there are at most 288). */
    for (int gap = used / 2 | 1;; gap = gap / 3 | 1)
    {
        for (int i = gap; i < used; i++)
        {
            uint64_t item = sorted[i];
            int j = i;
            for (; j >= gap && sorted[j - gap] > item; j -= gap) { sorted[j] = sorted[j - gap]; }
            sorted[j] = item;
        }
        if (gap == 1) { break; }
    }
    /* Huffman's algorithm with two queues: leaves in order, then merged nodes in order. */
    uint64_t weight[640];
    int parent[640];
    int leaves = 0, nodes = used, merged = used;
    for (int i = 0; i < used; i++) { weight[i] = sorted[i] >> 16; }
    for (int built = 0; built < used - 1; built++)
    {
        int pick[2];
        for (int k = 0; k < 2; k++)
        {
            if (leaves < used && (merged == nodes || weight[leaves] <= weight[merged])) { pick[k] = leaves++; }
            else { pick[k] = merged++; }
        }
        weight[nodes] = weight[pick[0]] + weight[pick[1]];
        parent[pick[0]] = parent[pick[1]] = nodes;
        nodes++;
    }
    int root = nodes - 1, depth[640], counts[33] = { 0 };
    depth[root] = 0;
    for (int i = root - 1; i >= 0; i--) { depth[i] = depth[parent[i]] + 1; }
    for (int i = 0; i < used; i++) { counts[depth[i] > 32 ? 32 : depth[i]]++; }
    /* Fold lengths past the limit back in (as miniz does), keeping the Kraft sum exactly 1. */
    for (int i = limit + 1; i <= 32; i++) { counts[limit] += counts[i]; counts[i] = 0; }
    uint32_t total = 0;
    for (int i = limit; i > 0; i--) { total += (uint32_t)counts[i] << (limit - i); }
    while (total != (1u << limit))
    {
        counts[limit]--;
        for (int i = limit - 1; i > 0; i--)
        {
            if (counts[i]) { counts[i]--; counts[i + 1] += 2; break; }
        }
        total--;
    }
    /* The least frequent symbols get the longest codes. */
    int next = 0;
    for (int length = limit; length > 0; length--)
    {
        for (int k = 0; k < counts[length]; k++) { lengths[sorted[next++] & 0xFFFF] = (uint8_t)length; }
    }
}

/* Canonical codes for the lengths (RFC 1951 3.2.2), reversed as they're written. */
static void canonical_codes(const uint8_t *lengths, int count, uint16_t *codes)
{
    int counts[16] = { 0 }, next[16] = { 0 };
    for (int i = 0; i < count; i++) { counts[lengths[i]]++; }
    counts[0] = 0;
    int code = 0;
    for (int bits = 1; bits < 16; bits++)
    {
        code = (code + counts[bits - 1]) << 1;
        next[bits] = code;
    }
    for (int i = 0; i < count; i++) { if (lengths[i]) { codes[i] = (uint16_t)reverse((uint32_t)next[lengths[i]]++, lengths[i]); } }
}

typedef struct
{
    unsigned char *data;
    size_t length, capacity;
    uint64_t bits;
    int count;
} bit_writer;

/* Makes room for `more` bytes, and for writing eight at a time. */
static void reserve_bytes(bit_writer *out, size_t more)
{
    if (out->capacity - out->length >= more + 16) { return; }
    size_t capacity = out->capacity * 2 + more + 16;
    unsigned char *grown = realloc(out->data, capacity);
    if (!grown) { chi_trap("out of memory", 13); }
    out->data = grown;
    out->capacity = capacity;
}

static void put_byte(bit_writer *out, unsigned char byte)
{
    reserve_bytes(out, 1);
    out->data[out->length++] = byte;
}

/* Writes the whole bytes among the bits that are waiting. There has to be room (reserve_bytes). */
static inline void flush_bits(bit_writer *out)
{
    memcpy(out->data + out->length, &out->bits, 8);
    int whole = out->count >> 3;
    out->length += (size_t)whole;
    out->bits = whole == 8 ? 0 : out->bits >> (whole * 8);
    out->count &= 7;
}

static inline void put_bits(bit_writer *out, uint32_t value, int count)
{
    out->bits |= (uint64_t)value << out->count;
    out->count += count;
}

static void align_byte(bit_writer *out)
{
    reserve_bytes(out, 8);
    flush_bits(out);
    if (out->count > 0) { out->data[out->length++] = (unsigned char)out->bits; }
    out->bits = 0;
    out->count = 0;
}

static void write_symbols(bit_writer *out, const lz_symbol *symbols, size_t count, const uint16_t *literal_codes, const uint8_t *literal_lengths,
    const uint16_t *distance_codes, const uint8_t *distance_lengths)
{
    /* Each symbol's bits, and for a length those of its extra bits after them. */
    uint32_t lengths[259];
    uint8_t length_bits[259];
    for (int length = 3; length <= longest; length++)
    {
        int code = length_codes[length], bits = literal_lengths[257 + code];
        lengths[length] = literal_codes[257 + code] | (uint32_t)(length - length_base[code]) << bits;
        length_bits[length] = (uint8_t)(bits + length_extra[code]);
    }
    for (size_t i = 0; i < count; i++)
    {
        int length = symbols[i].length;
        uint32_t distance = symbols[i].distance;
        /* Fewer than 8 bits wait, so a repeat fits: at most 15 + 5 + 15 + 13. */
        if (distance == 0)
        {
            put_bits(out, literal_codes[length], literal_lengths[length]);
            if (i + 1 < count && symbols[i + 1].distance == 0)
            {
                i++;
                put_bits(out, literal_codes[symbols[i].length], literal_lengths[symbols[i].length]);
                if (i + 1 < count && symbols[i + 1].distance == 0)
                {
                    i++;
                    put_bits(out, literal_codes[symbols[i].length], literal_lengths[symbols[i].length]);
                }
            }
        }
        else
        {
            put_bits(out, lengths[length], length_bits[length]);
            int code = distance_code(distance);
            put_bits(out, distance_codes[code], distance_lengths[code]);
            put_bits(out, distance - distance_base[code], distance_extra[code]);
        }
        flush_bits(out);
    }
    put_bits(out, literal_codes[256], literal_lengths[256]);
    flush_bits(out);
}

/* The bits a block takes with these code lengths, not counting its header. */
static uint64_t block_bits(const uint32_t *literals, const uint32_t *distances, const uint8_t *literal_lengths, const uint8_t *distance_lengths)
{
    uint64_t bits = 0;
    for (int i = 0; i < 286; i++)
    {
        bits += (uint64_t)literals[i] * literal_lengths[i];
        if (i >= 257) { bits += (uint64_t)literals[i] * length_extra[i - 257]; }
    }
    for (int i = 0; i < 30; i++) { bits += (uint64_t)distances[i] * (distance_lengths[i] + distance_extra[i]); }
    return bits;
}

/* The bytes as they are, in as many blocks as that takes. */
static void write_stored(bit_writer *out, const unsigned char *raw, size_t length, int last)
{
    do
    {
        size_t size = length < 65535 ? length : 65535;
        reserve_bytes(out, size + 16);
        put_bits(out, last && size == length, 1);
        put_bits(out, 0, 2);
        align_byte(out);
        reserve_bytes(out, size + 16);
        unsigned char *to = out->data + out->length;
        to[0] = (unsigned char)size;
        to[1] = (unsigned char)(size >> 8);
        to[2] = (unsigned char)~size;
        to[3] = (unsigned char)(~size >> 8);
        if (size) { memcpy(to + 4, raw, size); }
        out->length += size + 4;
        raw += size;
        length -= size;
    } while (length > 0);
}

/* What a block has so far. */
typedef struct
{
    lz_symbol *symbols;
    size_t count;
    uint32_t literals[288], distances[32];
    /* How many symbols of a few kinds it has, and how many since that was last compared: when the mix changes, codes of its
       own for what follows are worth another block. */
    uint32_t mix[10], new_mix[10];
    int mixed, newly_mixed;
    /* About how many eighths of a bit each byte takes as a literal. */
    uint8_t costs[256];
} block;

/* Writes the block, which covers `raw`. */
static void write_block(bit_writer *out, block *b, const unsigned char *raw, size_t raw_length, int last)
{
    uint32_t *literals = b->literals, *distances = b->distances;
    literals[256] = 1;
    /* Every tree gets at least two codes, so each is complete, as decoders expect. */
    uint32_t dynamic_literals[288], dynamic_distances[32];
    memcpy(dynamic_literals, literals, sizeof dynamic_literals);
    memcpy(dynamic_distances, distances, sizeof dynamic_distances);
    int used = 0;
    for (int i = 0; i < 30; i++) { used += dynamic_distances[i] != 0; }
    if (used < 2) { if (!dynamic_distances[0]) { dynamic_distances[0] = 1; } else { dynamic_distances[1] = 1; } }
    if (used == 0) { dynamic_distances[1] = 1; }
    used = 0;
    for (int i = 0; i < 286; i++) { used += dynamic_literals[i] != 0; }
    if (used < 2) { dynamic_literals[dynamic_literals[0] ? 1 : 0] = 1; }
    uint8_t literal_lengths[288] = { 0 }, distance_lengths[32] = { 0 };
    code_lengths(dynamic_literals, 286, 15, literal_lengths);
    code_lengths(dynamic_distances, 30, 15, distance_lengths);
    int literal_count = 286, distance_count = 30;
    while (literal_count > 257 && literal_lengths[literal_count - 1] == 0) { literal_count--; }
    while (distance_count > 1 && distance_lengths[distance_count - 1] == 0) { distance_count--; }
    /* The code lengths, run-length coded with 16 (repeat), 17 and 18 (zeros). */
    uint8_t all[320], runs[320], extra[320];
    int total = 0, run_count = 0;
    for (int i = 0; i < literal_count; i++) { all[total++] = literal_lengths[i]; }
    for (int i = 0; i < distance_count; i++) { all[total++] = distance_lengths[i]; }
    for (int i = 0; i < total;)
    {
        int value = all[i], repeat = 1;
        while (i + repeat < total && all[i + repeat] == value) { repeat++; }
        if (value == 0 && repeat >= 3)
        {
            int take = repeat > 138 ? 138 : repeat;
            runs[run_count] = take >= 11 ? 18 : 17;
            extra[run_count++] = (uint8_t)(take >= 11 ? take - 11 : take - 3);
            i += take;
        }
        else if (value != 0 && repeat >= 4)
        {
            runs[run_count] = (uint8_t)value;
            extra[run_count++] = 0;
            int take = repeat - 1 > 6 ? 6 : repeat - 1;
            runs[run_count] = 16;
            extra[run_count++] = (uint8_t)(take - 3);
            i += 1 + take;
        }
        else
        {
            runs[run_count] = (uint8_t)value;
            extra[run_count++] = 0;
            i++;
        }
    }
    uint32_t length_frequency[19] = { 0 };
    for (int i = 0; i < run_count; i++) { length_frequency[runs[i]]++; }
    uint8_t length_lengths[19];
    code_lengths(length_frequency, 19, 7, length_lengths);
    int order_count = 19;
    while (order_count > 4 && length_lengths[length_order[order_count - 1]] == 0) { order_count--; }
    uint64_t dynamic_bits = 3 + 14 + 3 * (uint64_t)order_count + block_bits(literals, distances, literal_lengths, distance_lengths);
    for (int i = 0; i < run_count; i++) { dynamic_bits += (uint64_t)(length_lengths[runs[i]] + (runs[i] == 16 ? 2 : runs[i] == 17 ? 3 : runs[i] == 18 ? 7 : 0)); }
    uint8_t fixed_literals[288], fixed_distances[32];
    for (int i = 0; i < 288; i++) { fixed_literals[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8; }
    for (int i = 0; i < 32; i++) { fixed_distances[i] = 5; }
    uint64_t fixed_bits = 3 + block_bits(literals, distances, fixed_literals, fixed_distances);
    uint64_t stored_bits = (uint64_t)raw_length * 8 + (raw_length / 65535 + 1) * 42;
    if (stored_bits <= dynamic_bits && stored_bits <= fixed_bits) { write_stored(out, raw, raw_length, last); return; }
    int is_fixed = fixed_bits <= dynamic_bits;
    reserve_bytes(out, (size_t)((is_fixed ? fixed_bits : dynamic_bits) / 8) + 64);
    uint16_t literal_codes[288] = { 0 }, distance_codes[32] = { 0 };
    put_bits(out, (uint32_t)last, 1);
    put_bits(out, is_fixed ? 1 : 2, 2);
    if (is_fixed)
    {
        canonical_codes(fixed_literals, 288, literal_codes);
        canonical_codes(fixed_distances, 30, distance_codes);
        write_symbols(out, b->symbols, b->count, literal_codes, fixed_literals, distance_codes, fixed_distances);
        return;
    }
    put_bits(out, (uint32_t)(literal_count - 257), 5);
    put_bits(out, (uint32_t)(distance_count - 1), 5);
    put_bits(out, (uint32_t)(order_count - 4), 4);
    flush_bits(out);
    for (int i = 0; i < order_count; i++) { put_bits(out, length_lengths[length_order[i]], 3); flush_bits(out); }
    uint16_t run_codes[19] = { 0 };
    canonical_codes(length_lengths, 19, run_codes);
    for (int i = 0; i < run_count; i++)
    {
        put_bits(out, run_codes[runs[i]], length_lengths[runs[i]]);
        if (runs[i] >= 16) { put_bits(out, extra[i], runs[i] == 16 ? 2 : runs[i] == 17 ? 3 : 7); }
        flush_bits(out);
    }
    canonical_codes(literal_lengths, 286, literal_codes);
    canonical_codes(distance_lengths, 30, distance_codes);
    write_symbols(out, b->symbols, b->count, literal_codes, literal_lengths, distance_codes, distance_lengths);
}

/* Starts a block at some data. How common each byte is in what comes next tells what literals cost. */
static void start_block(block *b, const unsigned char *data, size_t length)
{
    lz_symbol *symbols = b->symbols;
    memset(b, 0, sizeof *b);
    b->symbols = symbols;
    uint32_t counts[256] = { 0 }, total = (uint32_t)(length < 16384 ? length : 16384);
    for (uint32_t i = 0; i < total; i++) { counts[data[i]]++; }
    for (int i = 0; i < 256; i++)
    {
        /* The logarithm of how rare it is, with the bits after the point about right. */
        uint32_t rarity = (total * 8 + 8) / (counts[i] + 1);
        int whole = highest_bit(rarity), cost = (whole - 3) * 8 + (int)((rarity << 3 >> whole) & 7);
        b->costs[i] = (uint8_t)(cost < 8 ? 8 : cost > 96 ? 96 : cost);
    }
}

/* Whether a repeat takes fewer bits than its bytes as literals would. Its codes take about nine, and then there are the
   distance's extra ones. */
static int is_worth(const block *b, const unsigned char *data, int length, uint32_t distance)
{
    if (length > 8) { return 1; }
    int literals = 0;
    for (int i = 0; i < length; i++) { literals += b->costs[data[i]]; }
    return literals > 72 + 8 * distance_extra[distance_code(distance)];
}

static void add_literal(block *b, unsigned char byte)
{
    b->symbols[b->count].length = byte;
    b->symbols[b->count++].distance = 0;
    b->literals[byte]++;
    /* By the bits that tell letters, digits and other things apart. */
    b->new_mix[(byte >> 5 & 6) | (byte & 1)]++;
    b->newly_mixed++;
}

static void add_repeat(block *b, int length, uint32_t distance)
{
    b->symbols[b->count].length = (uint16_t)length;
    b->symbols[b->count++].distance = (uint16_t)distance;
    b->literals[257 + length_codes[length]]++;
    b->distances[distance_code(distance)]++;
    b->new_mix[length >= 9 ? 9 : 8]++;
    b->newly_mixed++;
}

/* Whether the last symbols are so unlike the block's others that a new block should start. */
static int has_changed(block *b, size_t length)
{
    uint64_t difference = 0, before = (uint64_t)b->mixed, after = (uint64_t)b->newly_mixed;
    if (before)
    {
        for (int i = 0; i < 10; i++)
        {
            uint64_t expected = b->mix[i] * after, found = b->new_mix[i] * before;
            difference += expected > found ? expected - found : found - expected;
        }
        /* About two fifths of them; a long block needs less, and a short one more. */
        uint64_t enough = after * before * 2 / 5;
        if (length < 2 * shortest_block) { enough += enough / 2; }
        if (length >= shortest_block && difference + length / 4096 * before >= enough) { return 1; }
    }
    for (int i = 0; i < 10; i++) { b->mix[i] += b->new_mix[i]; b->new_mix[i] = 0; }
    b->mixed += b->newly_mixed;
    b->newly_mixed = 0;
    return 0;
}

static void deflate_into(bit_writer *out, const unsigned char *data, size_t length, int level)
{
    effort how = efforts[level];
    matcher m = { data, length, NULL, NULL, NULL, 8, how.depth, how.nice };
    /* Little data doesn't need all of the tables. */
    while (m.hash_bits < most_hash_bits && (size_t)1 << m.hash_bits < length) { m.hash_bits++; }
    m.head = memory(sizeof(uint16_t) << m.hash_bits);
    m.previous = memory(sizeof(uint16_t) * window_size);
    m.short_head = memory(sizeof(uint16_t) << short_hash_bits);
    /* From places before this one it's too far back, and from later ones the data goes back that far. */
    for (int i = 0; i < 1 << m.hash_bits; i++) { m.head[i] = window_size - 1; }
    for (int i = 0; i < 1 << short_hash_bits; i++) { m.short_head[i] = window_size - 1; }
    block *b = memory(sizeof *b);
    b->symbols = memory(sizeof(lz_symbol) * ((length < most_symbols ? length : most_symbols) + 8));
    start_block(b, data, length);
    size_t position = 0, block_start = 0;
    while (position < length)
    {
        uint32_t distance = 0;
        int match = find_match(&m, position, 2, m.depth, &distance);
        size_t inserted = position + 1;
        if (match == 0 || !is_worth(b, data + position, match, distance)) { add_literal(b, data[position]); position++; }
        else
        {
            /* A longer repeat that starts later wins over this one, if it's worth the literals before it. */
            while (how.lazy && match < m.nice)
            {
                uint32_t next_distance = 0;
                int next = find_match(&m, position + 1, match - 1, m.depth / 2 + 1, &next_distance);
                inserted = position + 2;
                if (next && next >= match && is_worth(b, data + position + 1, next, next_distance) && 4 * (next - match) + highest_bit(distance) - highest_bit(next_distance) > 2)
                {
                    add_literal(b, data[position]);
                    position++;
                    match = next;
                    distance = next_distance;
                    continue;
                }
                if (how.lazy < 2) { break; }
                next = find_match(&m, position + 2, match - 1, m.depth / 4 + 1, &next_distance);
                inserted = position + 3;
                if (!next || next < match || !is_worth(b, data + position + 2, next, next_distance) || 4 * (next - match) + highest_bit(distance) - highest_bit(next_distance) <= 6) { break; }
                add_literal(b, data[position]);
                add_literal(b, data[position + 1]);
                position += 2;
                match = next;
                distance = next_distance;
            }
            add_repeat(b, match, distance);
            position += (size_t)match;
            for (; inserted < position; inserted++) { insert(&m, inserted); }
        }
        size_t covered = position - block_start;
        if (b->count >= most_symbols || covered >= longest_block || (b->newly_mixed >= checked_symbols && has_changed(b, covered) && length - position >= shortest_block))
        {
            write_block(out, b, data + block_start, covered, position >= length);
            block_start = position;
            start_block(b, data + position, length - position);
        }
    }
    if (block_start < length || length == 0) { write_block(out, b, data + block_start, length - block_start, 1); }
    free(m.head);
    free(m.previous);
    free(m.short_head);
    free(b->symbols);
    free(b);
}

/* ---- Formats ---- */

static uint32_t adler32(const unsigned char *data, size_t length)
{
    uint32_t a = 1, b = 0;
    while (length > 0)
    {
        /* As many as fit before the sums overflow, in groups that compilers use vectors for. */
        size_t count = length < 5552 ? length : 5552;
        length -= count;
        for (; count >= 32; count -= 32, data += 32)
        {
            uint32_t sum = 0, weighted = 0;
            for (uint32_t i = 0; i < 32; i++) { sum += data[i]; weighted += (32 - i) * data[i]; }
            b += 32 * a + weighted;
            a += sum;
        }
        for (; count > 0; count--) { a += *data++; b += a; }
        a %= 65521;
        b %= 65521;
    }
    return b << 16 | a;
}

/* Eight bytes at a time, with a table for each. */
static uint32_t crc32_of(const unsigned char *data, size_t length)
{
    uint32_t crc = 0xffffffffu;
    for (; length >= 8; length -= 8, data += 8)
    {
        uint32_t first = load4(data) ^ crc, second = load4(data + 4);
        crc = crc_tables[7][first & 255] ^ crc_tables[6][first >> 8 & 255] ^ crc_tables[5][first >> 16 & 255] ^ crc_tables[4][first >> 24] ^
            crc_tables[3][second & 255] ^ crc_tables[2][second >> 8 & 255] ^ crc_tables[1][second >> 16 & 255] ^ crc_tables[0][second >> 24];
    }
    for (; length > 0; length--) { crc = crc_tables[0][(crc ^ *data++) & 255] ^ crc >> 8; }
    return crc ^ 0xffffffffu;
}

enum { format_raw = 0, format_zlib = 1, format_gzip = 2 };

/* Compresses `bytes` in a format, raw DEFLATE, zlib or gzip, with an effort from 1 to 9. */
chi_list *chi_compress(chi_list *bytes, int64_t format, int64_t level)
{
    if (level < 1 || level > 9) { chi_trap("a compression level is from 1 to 9", 34); }
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    size_t length = (size_t)chi_list_length(bytes);
    if (!data) { data = (const unsigned char *)""; }
    bit_writer out = { 0 };
    prepare();
    chi_blocking_begin();
    reserve_bytes(&out, length / 4 + 64);
    if (format == format_zlib)
    {
        /* The second byte says how hard it was tried, and makes both a multiple of 31. */
        put_byte(&out, 0x78);
        put_byte(&out, level < 2 ? 0x01 : level < 6 ? 0x5e : level == 6 ? 0x9c : 0xda);
    }
    else if (format == format_gzip)
    {
        static const unsigned char header[10] = { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 255 };
        for (int i = 0; i < 10; i++) { put_byte(&out, header[i]); }
    }
    deflate_into(&out, data, length, (int)level);
    align_byte(&out);
    if (format == format_zlib)
    {
        uint32_t check = adler32(data, length);
        for (int shift = 24; shift >= 0; shift -= 8) { put_byte(&out, (unsigned char)(check >> shift)); }
    }
    else if (format == format_gzip)
    {
        uint32_t crc = crc32_of(data, length), size = (uint32_t)length;
        for (int shift = 0; shift < 32; shift += 8) { put_byte(&out, (unsigned char)(crc >> shift)); }
        for (int shift = 0; shift < 32; shift += 8) { put_byte(&out, (unsigned char)(size >> shift)); }
    }
    chi_blocking_end();
    return chi_bytes_adopt(out.data, (int64_t)out.length);
}

/* Decompresses `bytes` in a format, giving at most `limit` bytes; status 4 with the reason when
   the data isn't valid. */
chi_list *chi_decompress(chi_list *bytes, int64_t format, int64_t limit)
{
    chi_set_status(status_ok, "");
    inflater s = { 0 };
    s.data = (const unsigned char *)chi_list_data(bytes);
    s.length = (size_t)chi_list_length(bytes);
    s.limit = limit < 0 ? 0 : (size_t)limit;
    prepare();
    chi_blocking_begin();
    if (format == format_zlib)
    {
        if (s.length < 6) { s.error = "the data is too short to be zlib"; }
        else if ((s.data[0] & 0x0f) != 8 || ((unsigned)s.data[0] << 8 | s.data[1]) % 31 != 0) { s.error = "the data isn't zlib"; }
        else if (s.data[1] & 0x20) { s.error = "the data needs a preset dictionary"; }
        else { s.position = 2; }
    }
    else if (format == format_gzip)
    {
        if (s.length < 18 || s.data[0] != 0x1f || s.data[1] != 0x8b || s.data[2] != 8) { s.error = "the data isn't gzip"; }
        else
        {
            int flags = s.data[3];
            size_t at = 10;
            if (flags & 4) { if (at + 2 <= s.length) { at += 2 + (s.data[at] | (size_t)s.data[at + 1] << 8); } else { at = s.length + 1; } }
            for (int field = 8; field <= 16; field <<= 1)
            {
                if (flags & field) { while (at < s.length && s.data[at]) { at++; } at++; }
            }
            if (flags & 2) { at += 2; }
            if (at >= s.length) { s.error = "the gzip header is damaged"; }
            else { s.position = at; }
        }
    }
    if (!s.error)
    {
        s.literals = memory(sizeof(uint32_t) * literal_entries);
        s.distances = memory(sizeof(uint32_t) * distance_entries);
        size_t guess = s.length < s.limit / 4 ? s.length * 4 : s.limit;
        make_room(&s, (guess < 1 << 26 ? guess : 1 << 26) + longest + slack + 64);
        inflate_stream(&s);
        free(s.literals);
        free(s.distances);
    }
    if (!s.error && format == format_zlib)
    {
        if (s.position + 4 > s.length) { s.error = "the data ends early"; }
        else
        {
            uint32_t expected = (uint32_t)s.data[s.position] << 24 | (uint32_t)s.data[s.position + 1] << 16 | (uint32_t)s.data[s.position + 2] << 8 | s.data[s.position + 3];
            if (expected != adler32(s.out, s.out_length)) { s.error = "the data is damaged: its checksum doesn't match"; }
        }
    }
    if (!s.error && format == format_gzip)
    {
        if (s.position + 8 > s.length) { s.error = "the data ends early"; }
        else
        {
            const unsigned char *t = s.data + s.position;
            uint32_t crc = t[0] | (uint32_t)t[1] << 8 | (uint32_t)t[2] << 16 | (uint32_t)t[3] << 24;
            uint32_t size = t[4] | (uint32_t)t[5] << 8 | (uint32_t)t[6] << 16 | (uint32_t)t[7] << 24;
            if (crc != crc32_of(s.out, s.out_length) || size != (uint32_t)s.out_length)
            { s.error = "the data is damaged: its checksum doesn't match"; }
        }
    }
    chi_blocking_end();
    if (s.error)
    {
        free(s.out);
        chi_set_status(status_other, s.error);
        return chi_bytes_new("", 0);
    }
    return chi_bytes_adopt(s.out, (int64_t)s.out_length);
}
