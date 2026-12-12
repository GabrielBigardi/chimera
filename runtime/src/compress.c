#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

/* std.compress (21.3): DEFLATE (RFC 1951), and the zlib (RFC 1950) and gzip (RFC 1952) formats
   around it. The compressor finds repeats with hash chains and lazy matching, then writes each
   block with whichever is smallest: its own Huffman codes, the fixed ones, or the bytes as they
   are. The decompressor reads any valid stream. Both run without the task baton, so other tasks
   keep going while they work. */

enum { status_ok = 0, status_other = 4 };

/* ---- Writing bits ---- */

typedef struct
{
    unsigned char *data;
    size_t length, capacity;
    uint64_t bits;
    int count;
} bit_writer;

static void put_byte(bit_writer *out, unsigned char byte)
{
    if (out->length == out->capacity)
    {
        size_t capacity = out->capacity ? out->capacity * 2 : 4096;
        unsigned char *grown = realloc(out->data, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        out->data = grown;
        out->capacity = capacity;
    }
    out->data[out->length++] = byte;
}

static void put_bits(bit_writer *out, uint32_t value, int count)
{
    out->bits |= (uint64_t)value << out->count;
    out->count += count;
    while (out->count >= 8)
    {
        put_byte(out, (unsigned char)out->bits);
        out->bits >>= 8;
        out->count -= 8;
    }
}

static void align_byte(bit_writer *out)
{
    if (out->count > 0) { put_byte(out, (unsigned char)out->bits); }
    out->bits = 0;
    out->count = 0;
}

/* Huffman codes go out most significant bit first, so they're reversed into the LSB-first stream. */
static uint32_t reverse(uint32_t code, int length)
{
    uint32_t result = 0;
    for (int i = 0; i < length; i++) { result = (result << 1) | ((code >> i) & 1); }
    return result;
}

/* ---- Tables ---- */

static const uint16_t length_base[29] = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
static const uint8_t length_extra[29] = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
static const uint16_t distance_base[30] = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577 };
static const uint8_t distance_extra[30] = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
static const uint8_t length_order[19] = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

static int length_code(int length)
{
    int code = 28;
    while (length_base[code] > length) { code--; }
    return code;
}

static int distance_code(int distance)
{
    int code = 29;
    while (distance_base[code] > distance) { code--; }
    return code;
}

/* ---- Huffman code lengths ---- */

/* Code lengths of at most `limit` bits for symbols with these frequencies: an optimal Huffman
   code, then lengths past the limit folded back in while keeping the code complete. */
static void code_lengths(const uint32_t *frequency, int count, int limit, uint8_t *lengths)
{
    int symbols[320], used = 0;
    memset(lengths, 0, (size_t)count);
    for (int i = 0; i < count; i++) { if (frequency[i]) { symbols[used++] = i; } }
    if (used == 0) { return; }
    if (used == 1) { lengths[symbols[0]] = 1; return; }
    /* Sort the used symbols by frequency (insertion sort: at most 288). */
    for (int i = 1; i < used; i++)
    {
        int symbol = symbols[i], j = i - 1;
        while (j >= 0 && frequency[symbols[j]] > frequency[symbol]) { symbols[j + 1] = symbols[j]; j--; }
        symbols[j + 1] = symbol;
    }
    /* Huffman's algorithm with two queues: leaves in order, then merged nodes in order. */
    uint64_t weight[640];
    int parent[640];
    int leaves = 0, nodes = used, merged = used;
    for (int i = 0; i < used; i++) { weight[i] = frequency[symbols[i]]; }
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
        for (int k = 0; k < counts[length]; k++) { lengths[symbols[next++]] = (uint8_t)length; }
    }
}

/* Canonical codes for the lengths (RFC 1951 3.2.2). */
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
    for (int i = 0; i < count; i++) { if (lengths[i]) { codes[i] = (uint16_t)next[lengths[i]]++; } }
}

/* ---- Compressing ---- */

/* A block's symbols: a literal byte (distance 0) or a repeat of `length` bytes from `distance` back. */
typedef struct { uint16_t length; uint16_t distance; } lz_symbol;

enum { window_size = 32768, hash_size = 1 << 15, max_chain = 128, block_symbols = 65536 };

static uint32_t hash3(const unsigned char *p) { return ((uint32_t)p[0] << 10 ^ (uint32_t)p[1] << 5 ^ p[2]) & (hash_size - 1); }

typedef struct
{
    const unsigned char *data;
    size_t length;
    int32_t *head, *previous;
} matcher;

static void insert(matcher *m, size_t position)
{
    if (position + 3 > m->length) { return; }
    uint32_t h = hash3(m->data + position);
    m->previous[position & (window_size - 1)] = m->head[h];
    m->head[h] = (int32_t)position;
}

static int longest_match(matcher *m, size_t position, int *distance)
{
    if (position + 3 > m->length) { return 0; }
    size_t limit = m->length - position < 258 ? m->length - position : 258;
    int best = 0, chain = max_chain;
    int32_t candidate = m->head[hash3(m->data + position)];
    while (candidate >= 0 && chain-- > 0)
    {
        size_t back = position - (size_t)candidate;
        if (back == 0 || back > window_size) { break; }
        const unsigned char *a = m->data + candidate, *b = m->data + position;
        if (a[best] == b[best])
        {
            size_t length = 0;
            while (length < limit && a[length] == b[length]) { length++; }
            if ((int)length > best)
            {
                best = (int)length;
                *distance = (int)back;
                if (length == limit) { break; }
            }
        }
        int32_t next = m->previous[candidate & (window_size - 1)];
        if (next >= candidate) { break; }
        candidate = next;
    }
    return best >= 3 ? best : 0;
}

static void write_symbols(bit_writer *out, const lz_symbol *symbols, size_t count, const uint16_t *literal_codes, const uint8_t *literal_lengths,
    const uint16_t *distance_codes, const uint8_t *distance_lengths)
{
    for (size_t i = 0; i < count; i++)
    {
        if (symbols[i].distance == 0)
        {
            int literal = symbols[i].length;
            put_bits(out, reverse(literal_codes[literal], literal_lengths[literal]), literal_lengths[literal]);
            continue;
        }
        int code = length_code(symbols[i].length);
        put_bits(out, reverse(literal_codes[257 + code], literal_lengths[257 + code]), literal_lengths[257 + code]);
        if (length_extra[code]) { put_bits(out, (uint32_t)(symbols[i].length - length_base[code]), length_extra[code]); }
        int dcode = distance_code(symbols[i].distance);
        put_bits(out, reverse(distance_codes[dcode], distance_lengths[dcode]), distance_lengths[dcode]);
        if (distance_extra[dcode]) { put_bits(out, (uint32_t)(symbols[i].distance - distance_base[dcode]), distance_extra[dcode]); }
    }
    put_bits(out, reverse(literal_codes[256], literal_lengths[256]), literal_lengths[256]);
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

/* Writes one block of symbols covering `raw` (its bytes, for a stored block). */
static void write_block(bit_writer *out, const lz_symbol *symbols, size_t count, const unsigned char *raw, size_t raw_length, int last)
{
    uint32_t literals[288] = { 0 }, distances[32] = { 0 };
    for (size_t i = 0; i < count; i++)
    {
        if (symbols[i].distance == 0) { literals[symbols[i].length]++; }
        else
        {
            literals[257 + length_code(symbols[i].length)]++;
            distances[distance_code(symbols[i].distance)]++;
        }
    }
    literals[256] = 1;
    /* Every tree gets at least two codes, so each is complete, as decoders expect. */
    uint32_t dynamic_literals[288], dynamic_distances[32];
    memcpy(dynamic_literals, literals, sizeof literals);
    memcpy(dynamic_distances, distances, sizeof distances);
    int used = 0;
    for (int i = 0; i < 30; i++) { used += dynamic_distances[i] != 0; }
    if (used < 2) { if (!dynamic_distances[0]) { dynamic_distances[0] = 1; } else { dynamic_distances[1] = 1; } }
    if (used == 0) { dynamic_distances[1] = 1; }
    used = 0;
    for (int i = 0; i < 286; i++) { used += dynamic_literals[i] != 0; }
    if (used < 2) { dynamic_literals[dynamic_literals[0] ? 1 : 0] = 1; }
    uint8_t literal_lengths[288], distance_lengths[32];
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
    for (int i = 0; i < run_count; i++) { dynamic_bits += length_lengths[runs[i]] + (runs[i] == 16 ? 2 : runs[i] == 17 ? 3 : runs[i] == 18 ? 7 : 0); }
    uint8_t fixed_literals[288], fixed_distances[32];
    for (int i = 0; i < 288; i++) { fixed_literals[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8; }
    for (int i = 0; i < 32; i++) { fixed_distances[i] = 5; }
    uint64_t fixed_bits = 3 + block_bits(literals, distances, fixed_literals, fixed_distances);
    uint64_t stored_bits = raw_length <= 65535 ? 3 + 7 + 32 + (uint64_t)raw_length * 8 : UINT64_MAX;
    if (stored_bits <= dynamic_bits && stored_bits <= fixed_bits)
    {
        put_bits(out, (uint32_t)last, 1);
        put_bits(out, 0, 2);
        align_byte(out);
        put_byte(out, (unsigned char)raw_length);
        put_byte(out, (unsigned char)(raw_length >> 8));
        put_byte(out, (unsigned char)~raw_length);
        put_byte(out, (unsigned char)(~raw_length >> 8));
        for (size_t i = 0; i < raw_length; i++) { put_byte(out, raw[i]); }
        return;
    }
    uint16_t literal_codes[288] = { 0 }, distance_codes[32] = { 0 };
    if (fixed_bits <= dynamic_bits)
    {
        put_bits(out, (uint32_t)last, 1);
        put_bits(out, 1, 2);
        canonical_codes(fixed_literals, 288, literal_codes);
        canonical_codes(fixed_distances, 30, distance_codes);
        write_symbols(out, symbols, count, literal_codes, fixed_literals, distance_codes, fixed_distances);
        return;
    }
    put_bits(out, (uint32_t)last, 1);
    put_bits(out, 2, 2);
    put_bits(out, (uint32_t)(literal_count - 257), 5);
    put_bits(out, (uint32_t)(distance_count - 1), 5);
    put_bits(out, (uint32_t)(order_count - 4), 4);
    for (int i = 0; i < order_count; i++) { put_bits(out, length_lengths[length_order[i]], 3); }
    uint16_t length_codes[19] = { 0 };
    canonical_codes(length_lengths, 19, length_codes);
    for (int i = 0; i < run_count; i++)
    {
        put_bits(out, reverse(length_codes[runs[i]], length_lengths[runs[i]]), length_lengths[runs[i]]);
        if (runs[i] == 16) { put_bits(out, extra[i], 2); }
        else if (runs[i] == 17) { put_bits(out, extra[i], 3); }
        else if (runs[i] == 18) { put_bits(out, extra[i], 7); }
    }
    canonical_codes(literal_lengths, 286, literal_codes);
    canonical_codes(distance_lengths, 30, distance_codes);
    write_symbols(out, symbols, count, literal_codes, literal_lengths, distance_codes, distance_lengths);
}

static void deflate_into(bit_writer *out, const unsigned char *data, size_t length)
{
    matcher m = { data, length, malloc(sizeof(int32_t) * hash_size), malloc(sizeof(int32_t) * window_size) };
    lz_symbol *symbols = malloc(sizeof(lz_symbol) * block_symbols);
    if (!m.head || !m.previous || !symbols) { chi_trap("out of memory", 13); }
    for (int i = 0; i < hash_size; i++) { m.head[i] = -1; }
    size_t position = 0, block_start = 0, count = 0;
    while (position < length)
    {
        int distance = 0, match = longest_match(&m, position, &distance);
        /* Lazy matching: a longer match one byte on wins over this one. */
        if (match && match < 258 && position + 1 < length)
        {
            insert(&m, position);
            int next_distance = 0, next = longest_match(&m, position + 1, &next_distance);
            if (next > match)
            {
                symbols[count].length = data[position];
                symbols[count++].distance = 0;
                position++;
                match = next;
                distance = next_distance;
            }
            else { m.head[hash3(data + position)] = m.previous[position & (window_size - 1)]; }
        }
        if (match)
        {
            symbols[count].length = (uint16_t)match;
            symbols[count++].distance = (uint16_t)distance;
            for (int i = 0; i < match; i++) { insert(&m, position + (size_t)i); }
            position += (size_t)match;
        }
        else
        {
            insert(&m, position);
            symbols[count].length = data[position];
            symbols[count++].distance = 0;
            position++;
        }
        /* A block ends when its symbols fill the buffer, or before its input passes 65535 bytes, so it can be stored. */
        if (count >= block_symbols - 2 || position - block_start >= 65535 - 258)
        {
            write_block(out, symbols, count, data + block_start, position - block_start, position >= length);
            block_start = position;
            count = 0;
        }
    }
    if (count > 0 || length == 0) { write_block(out, symbols, count, data + block_start, position - block_start, 1); }
    align_byte(out);
    free(m.head);
    free(m.previous);
    free(symbols);
}

/* ---- Decompressing ---- */

typedef struct
{
    const unsigned char *data;
    size_t length, position;
    uint32_t bits;
    int count;
    unsigned char *out;
    size_t out_length, out_capacity, limit;
    const char *error;
} inflater;

static int get_bits(inflater *s, int count)
{
    uint32_t value = s->bits;
    while (s->count < count)
    {
        if (s->position >= s->length) { s->error = "the data ends early"; return 0; }
        value |= (uint32_t)s->data[s->position++] << s->count;
        s->count += 8;
    }
    s->bits = value >> count;
    s->count -= count;
    return (int)(value & ((1u << count) - 1));
}

typedef struct { int16_t counts[16]; int16_t symbols[288]; } huffman;

/* Builds a decoding table; 0 for a valid code (an incomplete one is allowed, as RFC 1951 lets a
   single-code distance tree be). */
static int build(huffman *h, const uint8_t *lengths, int count)
{
    int16_t offsets[16];
    memset(h->counts, 0, sizeof h->counts);
    for (int i = 0; i < count; i++) { h->counts[lengths[i]]++; }
    if (h->counts[0] == count) { return 0; }
    int left = 1;
    for (int bits = 1; bits < 16; bits++)
    {
        left <<= 1;
        left -= h->counts[bits];
        if (left < 0) { return -1; }
    }
    offsets[1] = 0;
    for (int bits = 1; bits < 15; bits++) { offsets[bits + 1] = (int16_t)(offsets[bits] + h->counts[bits]); }
    for (int i = 0; i < count; i++) { if (lengths[i]) { h->symbols[offsets[lengths[i]]++] = (int16_t)i; } }
    return 0;
}

static int decode(inflater *s, const huffman *h)
{
    int code = 0, first = 0, index = 0;
    for (int bits = 1; bits < 16; bits++)
    {
        code |= get_bits(s, 1);
        if (s->error) { return -1; }
        int count = h->counts[bits];
        if (code - count < first) { return h->symbols[index + (code - first)]; }
        index += count;
        first += count;
        first <<= 1;
        code <<= 1;
    }
    s->error = "the data has an invalid code";
    return -1;
}

static int emit(inflater *s, unsigned char byte)
{
    if (s->out_length >= s->limit) { s->error = "the data expands past the limit"; return 0; }
    if (s->out_length == s->out_capacity)
    {
        size_t capacity = s->out_capacity ? s->out_capacity * 2 : 4096;
        unsigned char *grown = realloc(s->out, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        s->out = grown;
        s->out_capacity = capacity;
    }
    s->out[s->out_length++] = byte;
    return 1;
}

static void inflate_codes(inflater *s, const huffman *literals, const huffman *distances)
{
    for (;;)
    {
        int symbol = decode(s, literals);
        if (symbol < 0) { return; }
        if (symbol < 256) { if (!emit(s, (unsigned char)symbol)) { return; } continue; }
        if (symbol == 256) { return; }
        symbol -= 257;
        if (symbol >= 29) { s->error = "the data has an invalid length code"; return; }
        int length = length_base[symbol] + get_bits(s, length_extra[symbol]);
        int dcode = decode(s, distances);
        if (dcode < 0 || dcode >= 30) { if (!s->error) { s->error = "the data has an invalid distance code"; } return; }
        size_t distance = (size_t)distance_base[dcode] + (size_t)get_bits(s, distance_extra[dcode]);
        if (s->error) { return; }
        if (distance > s->out_length) { s->error = "the data refers back past its start"; return; }
        for (int i = 0; i < length; i++) { if (!emit(s, s->out[s->out_length - distance])) { return; } }
    }
}

/* Tables shared by every call, built while the task baton is held (prepare), so two tasks
   working at once only ever read them. */
static huffman fixed_literals, fixed_distances;
static uint32_t crc_table[256];
static int tables_ready;

static void prepare(void)
{
    if (tables_ready) { return; }
    uint8_t lengths[288];
    for (int i = 0; i < 288; i++) { lengths[i] = i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8; }
    build(&fixed_literals, lengths, 288);
    for (int i = 0; i < 30; i++) { lengths[i] = 5; }
    build(&fixed_distances, lengths, 30);
    for (uint32_t i = 0; i < 256; i++)
    {
        uint32_t value = i;
        for (int bit = 0; bit < 8; bit++) { value = value & 1 ? 0xedb88320u ^ (value >> 1) : value >> 1; }
        crc_table[i] = value;
    }
    tables_ready = 1;
}

static void inflate_stream(inflater *s)
{
    int last;
    do
    {
        last = get_bits(s, 1);
        int type = get_bits(s, 2);
        if (s->error) { return; }
        if (type == 0)
        {
            s->bits = 0;
            s->count = 0;
            if (s->position + 4 > s->length) { s->error = "the data ends early"; return; }
            unsigned size = s->data[s->position] | (unsigned)s->data[s->position + 1] << 8;
            unsigned check = s->data[s->position + 2] | (unsigned)s->data[s->position + 3] << 8;
            s->position += 4;
            if ((size ^ 0xffffu) != check) { s->error = "a stored block's length is damaged"; return; }
            if (s->position + size > s->length) { s->error = "the data ends early"; return; }
            for (unsigned i = 0; i < size; i++) { if (!emit(s, s->data[s->position + i])) { return; } }
            s->position += size;
        }
        else if (type == 1) { inflate_codes(s, &fixed_literals, &fixed_distances); }
        else if (type == 2)
        {
            int literal_count = get_bits(s, 5) + 257, distance_count = get_bits(s, 5) + 1, order_count = get_bits(s, 4) + 4;
            if (s->error) { return; }
            if (literal_count > 286 || distance_count > 30) { s->error = "the data has too many codes"; return; }
            uint8_t lengths[320] = { 0 };
            for (int i = 0; i < order_count; i++) { lengths[length_order[i]] = (uint8_t)get_bits(s, 3); }
            huffman length_table, literals, distances;
            if (build(&length_table, lengths, 19) != 0) { s->error = "the data has an invalid code length code"; return; }
            memset(lengths, 0, sizeof lengths);
            for (int i = 0; i < literal_count + distance_count;)
            {
                int symbol = decode(s, &length_table);
                if (symbol < 0) { return; }
                if (symbol < 16) { lengths[i++] = (uint8_t)symbol; continue; }
                int value = 0, repeat;
                if (symbol == 16)
                {
                    if (i == 0) { s->error = "the data repeats a length that isn't there"; return; }
                    value = lengths[i - 1];
                    repeat = 3 + get_bits(s, 2);
                }
                else if (symbol == 17) { repeat = 3 + get_bits(s, 3); }
                else { repeat = 11 + get_bits(s, 7); }
                if (i + repeat > literal_count + distance_count) { s->error = "the data has too many code lengths"; return; }
                while (repeat--) { lengths[i++] = (uint8_t)value; }
            }
            if (lengths[256] == 0) { s->error = "the data has no end-of-block code"; return; }
            if (build(&literals, lengths, literal_count) != 0 || build(&distances, lengths + literal_count, distance_count) != 0)
            { s->error = "the data has an invalid Huffman code"; return; }
            inflate_codes(s, &literals, &distances);
        }
        else { s->error = "the data has an invalid block type"; return; }
        if (s->error) { return; }
    } while (!last);
}

/* ---- Formats ---- */

static uint32_t adler32(const unsigned char *data, size_t length)
{
    uint32_t a = 1, b = 0;
    for (size_t i = 0; i < length; i++)
    {
        a = (a + data[i]) % 65521;
        b = (b + a) % 65521;
    }
    return b << 16 | a;
}

static uint32_t crc32_of(const unsigned char *data, size_t length)
{
    uint32_t crc = 0xffffffffu;
    for (size_t i = 0; i < length; i++) { crc = crc_table[(crc ^ data[i]) & 0xff] ^ (crc >> 8); }
    return crc ^ 0xffffffffu;
}

enum { format_raw = 0, format_zlib = 1, format_gzip = 2 };

/* Compresses `bytes` in a format: raw DEFLATE, zlib or gzip. */
chi_list *chi_compress(chi_list *bytes, int64_t format)
{
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    size_t length = (size_t)chi_list_length(bytes);
    if (!data) { data = (const unsigned char *)""; }
    bit_writer out = { 0 };
    prepare();
    chi_blocking_begin();
    if (format == format_zlib) { put_byte(&out, 0x78); put_byte(&out, 0x9c); }
    else if (format == format_gzip)
    {
        static const unsigned char header[10] = { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 255 };
        for (int i = 0; i < 10; i++) { put_byte(&out, header[i]); }
    }
    deflate_into(&out, data, length);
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
    chi_list *result = chi_bytes_new(out.data ? out.data : (unsigned char *)"", (int64_t)out.length);
    free(out.data);
    return result;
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
    if (!s.error) { inflate_stream(&s); }
    if (!s.error && format == format_zlib)
    {
        if (s.position + 4 > s.length) { s.error = "the data ends early"; }
        else
        {
            uint32_t expected = (uint32_t)s.data[s.position] << 24 | (uint32_t)s.data[s.position + 1] << 16 | (uint32_t)s.data[s.position + 2] << 8 | s.data[s.position + 3];
            if (expected != adler32(s.out ? s.out : (unsigned char *)"", s.out_length)) { s.error = "the data is damaged: its checksum doesn't match"; }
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
            if (crc != crc32_of(s.out ? s.out : (unsigned char *)"", s.out_length) || size != (uint32_t)s.out_length)
            { s.error = "the data is damaged: its checksum doesn't match"; }
        }
    }
    chi_blocking_end();
    chi_list *result;
    if (s.error)
    {
        chi_set_status(status_other, s.error);
        result = chi_bytes_new("", 0);
    }
    else { result = chi_bytes_new(s.out ? s.out : (unsigned char *)"", (int64_t)s.out_length); }
    free(s.out);
    return result;
}
