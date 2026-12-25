#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

/* std.hash and std.encoding (21.3): message digests, checksums, hexadecimal and base64. */

enum { status_ok = 0, status_other = 4 };
enum { algorithm_md5, algorithm_sha1, algorithm_sha256, algorithm_sha512 };

static uint32_t rotl32(uint32_t x, int n) { return (x << n) | (x >> (32 - n)); }
static uint32_t rotr32(uint32_t x, int n) { return (x >> n) | (x << (32 - n)); }
static uint64_t rotr64(uint64_t x, int n) { return (x >> n) | (x << (64 - n)); }
static uint32_t load32_big(const unsigned char *p) { return (uint32_t)p[0] << 24 | (uint32_t)p[1] << 16 | (uint32_t)p[2] << 8 | p[3]; }
static uint32_t load32_little(const unsigned char *p) { return (uint32_t)p[3] << 24 | (uint32_t)p[2] << 16 | (uint32_t)p[1] << 8 | p[0]; }
static uint64_t load64_big(const unsigned char *p) { return (uint64_t)load32_big(p) << 32 | load32_big(p + 4); }

typedef void (*compress_fn)(void *state, const unsigned char *block);

/* Runs the blocks of a message through `compress`, then the padding MD5 and the SHA family share:
   a 1 bit, zeros, and the message's length in bits at the end of the last block. */
static void run(void *state, compress_fn compress, const unsigned char *data, size_t length, size_t block, int big_endian)
{
    size_t full = length / block * block;
    for (size_t offset = 0; offset < full; offset += block) { compress(state, data + offset); }
    unsigned char tail[256] = { 0 };
    size_t rest = length - full;
    if (rest) { memcpy(tail, data + full, rest); }
    tail[rest] = 0x80;
    size_t length_bytes = block == 128 ? 16 : 8;
    size_t tail_length = rest + 1 + length_bytes <= block ? block : 2 * block;
    uint64_t bits = (uint64_t)length << 3;
    for (int i = 0; i < 8; i++)
    {
        unsigned char byte = (unsigned char)(bits >> (8 * i));
        if (big_endian) { tail[tail_length - 1 - i] = byte; }
        else { tail[tail_length - 8 + i] = byte; }
    }
    if (block == 128) { tail[tail_length - 9] = (unsigned char)((uint64_t)length >> 61); }
    for (size_t offset = 0; offset < tail_length; offset += block) { compress(state, tail + offset); }
}

static const uint32_t md5_k[64] = {
    0xd76aa478, 0xe8c7b756, 0x242070db, 0xc1bdceee, 0xf57c0faf, 0x4787c62a, 0xa8304613, 0xfd469501,
    0x698098d8, 0x8b44f7af, 0xffff5bb1, 0x895cd7be, 0x6b901122, 0xfd987193, 0xa679438e, 0x49b40821,
    0xf61e2562, 0xc040b340, 0x265e5a51, 0xe9b6c7aa, 0xd62f105d, 0x02441453, 0xd8a1e681, 0xe7d3fbc8,
    0x21e1cde6, 0xc33707d6, 0xf4d50d87, 0x455a14ed, 0xa9e3e905, 0xfcefa3f8, 0x676f02d9, 0x8d2a4c8a,
    0xfffa3942, 0x8771f681, 0x6d9d6122, 0xfde5380c, 0xa4beea44, 0x4bdecfa9, 0xf6bb4b60, 0xbebfbc70,
    0x289b7ec6, 0xeaa127fa, 0xd4ef3085, 0x04881d05, 0xd9d4d039, 0xe6db99e5, 0x1fa27cf8, 0xc4ac5665,
    0xf4292244, 0x432aff97, 0xab9423a7, 0xfc93a039, 0x655b59c3, 0x8f0ccc92, 0xffeff47d, 0x85845dd1,
    0x6fa87e4f, 0xfe2ce6e0, 0xa3014314, 0x4e0811a1, 0xf7537e82, 0xbd3af235, 0x2ad7d2bb, 0xeb86d391,
};
static const unsigned char md5_shift[16] = { 7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21 };

static void md5_block(void *context, const unsigned char *block)
{
    uint32_t *h = context, w[16];
    for (int i = 0; i < 16; i++) { w[i] = load32_little(block + 4 * i); }
    uint32_t a = h[0], b = h[1], c = h[2], d = h[3];
    for (int i = 0; i < 64; i++)
    {
        uint32_t f;
        int g;
        if (i < 16) { f = (b & c) | (~b & d); g = i; }
        else if (i < 32) { f = (d & b) | (~d & c); g = (5 * i + 1) % 16; }
        else if (i < 48) { f = b ^ c ^ d; g = (3 * i + 5) % 16; }
        else { f = c ^ (b | ~d); g = (7 * i) % 16; }
        uint32_t next = d;
        d = c;
        c = b;
        b = b + rotl32(a + f + md5_k[i] + w[g], md5_shift[i / 16 * 4 + i % 4]);
        a = next;
    }
    h[0] += a;
    h[1] += b;
    h[2] += c;
    h[3] += d;
}

static void sha1_block(void *context, const unsigned char *block)
{
    uint32_t *h = context, w[80];
    for (int i = 0; i < 16; i++) { w[i] = load32_big(block + 4 * i); }
    for (int i = 16; i < 80; i++) { w[i] = rotl32(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1); }
    uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4];
    for (int i = 0; i < 80; i++)
    {
        uint32_t f, k;
        if (i < 20) { f = (b & c) | (~b & d); k = 0x5a827999; }
        else if (i < 40) { f = b ^ c ^ d; k = 0x6ed9eba1; }
        else if (i < 60) { f = (b & c) | (b & d) | (c & d); k = 0x8f1bbcdc; }
        else { f = b ^ c ^ d; k = 0xca62c1d6; }
        uint32_t next = rotl32(a, 5) + f + e + k + w[i];
        e = d;
        d = c;
        c = rotl32(b, 30);
        b = a;
        a = next;
    }
    h[0] += a;
    h[1] += b;
    h[2] += c;
    h[3] += d;
    h[4] += e;
}

static const uint32_t sha256_k[64] = {
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
};

static void sha256_block(void *context, const unsigned char *block)
{
    uint32_t *h = context, w[64];
    for (int i = 0; i < 16; i++) { w[i] = load32_big(block + 4 * i); }
    for (int i = 16; i < 64; i++)
    {
        uint32_t s0 = rotr32(w[i - 15], 7) ^ rotr32(w[i - 15], 18) ^ (w[i - 15] >> 3);
        uint32_t s1 = rotr32(w[i - 2], 17) ^ rotr32(w[i - 2], 19) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    /* Each round's result takes the place of the last of the eight values, so they trade places by name. */
    uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], last = h[7];
#define ROUND(a, b, c, d, e, f, g, h, n) \
    { \
        uint32_t first = h + (rotr32(e, 6) ^ rotr32(e, 11) ^ rotr32(e, 25)) + ((e & f) ^ (~e & g)) + sha256_k[i + n] + w[i + n]; \
        d += first; \
        h = first + (rotr32(a, 2) ^ rotr32(a, 13) ^ rotr32(a, 22)) + ((a & b) ^ (a & c) ^ (b & c)); \
    }
    for (int i = 0; i < 64; i += 8)
    {
        ROUND(a, b, c, d, e, f, g, last, 0)
        ROUND(last, a, b, c, d, e, f, g, 1)
        ROUND(g, last, a, b, c, d, e, f, 2)
        ROUND(f, g, last, a, b, c, d, e, 3)
        ROUND(e, f, g, last, a, b, c, d, 4)
        ROUND(d, e, f, g, last, a, b, c, 5)
        ROUND(c, d, e, f, g, last, a, b, 6)
        ROUND(b, c, d, e, f, g, last, a, 7)
    }
#undef ROUND
    h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += last;
}

static const uint64_t sha512_k[80] = {
    0x428a2f98d728ae22, 0x7137449123ef65cd, 0xb5c0fbcfec4d3b2f, 0xe9b5dba58189dbbc, 0x3956c25bf348b538, 0x59f111f1b605d019,
    0x923f82a4af194f9b, 0xab1c5ed5da6d8118, 0xd807aa98a3030242, 0x12835b0145706fbe, 0x243185be4ee4b28c, 0x550c7dc3d5ffb4e2,
    0x72be5d74f27b896f, 0x80deb1fe3b1696b1, 0x9bdc06a725c71235, 0xc19bf174cf692694, 0xe49b69c19ef14ad2, 0xefbe4786384f25e3,
    0x0fc19dc68b8cd5b5, 0x240ca1cc77ac9c65, 0x2de92c6f592b0275, 0x4a7484aa6ea6e483, 0x5cb0a9dcbd41fbd4, 0x76f988da831153b5,
    0x983e5152ee66dfab, 0xa831c66d2db43210, 0xb00327c898fb213f, 0xbf597fc7beef0ee4, 0xc6e00bf33da88fc2, 0xd5a79147930aa725,
    0x06ca6351e003826f, 0x142929670a0e6e70, 0x27b70a8546d22ffc, 0x2e1b21385c26c926, 0x4d2c6dfc5ac42aed, 0x53380d139d95b3df,
    0x650a73548baf63de, 0x766a0abb3c77b2a8, 0x81c2c92e47edaee6, 0x92722c851482353b, 0xa2bfe8a14cf10364, 0xa81a664bbc423001,
    0xc24b8b70d0f89791, 0xc76c51a30654be30, 0xd192e819d6ef5218, 0xd69906245565a910, 0xf40e35855771202a, 0x106aa07032bbd1b8,
    0x19a4c116b8d2d0c8, 0x1e376c085141ab53, 0x2748774cdf8eeb99, 0x34b0bcb5e19b48a8, 0x391c0cb3c5c95a63, 0x4ed8aa4ae3418acb,
    0x5b9cca4f7763e373, 0x682e6ff3d6b2b8a3, 0x748f82ee5defb2fc, 0x78a5636f43172f60, 0x84c87814a1f0ab72, 0x8cc702081a6439ec,
    0x90befffa23631e28, 0xa4506cebde82bde9, 0xbef9a3f7b2c67915, 0xc67178f2e372532b, 0xca273eceea26619c, 0xd186b8c721c0c207,
    0xeada7dd6cde0eb1e, 0xf57d4f7fee6ed178, 0x06f067aa72176fba, 0x0a637dc5a2c898a6, 0x113f9804bef90dae, 0x1b710b35131c471b,
    0x28db77f523047d84, 0x32caab7b40c72493, 0x3c9ebe0a15c9bebc, 0x431d67c49c100d4c, 0x4cc5d4becb3e42b6, 0x597f299cfc657e2a,
    0x5fcb6fab3ad6faec, 0x6c44198c4a475817,
};

static void sha512_block(void *context, const unsigned char *block)
{
    uint64_t *h = context, w[80];
    for (int i = 0; i < 16; i++) { w[i] = load64_big(block + 8 * i); }
    for (int i = 16; i < 80; i++)
    {
        uint64_t s0 = rotr64(w[i - 15], 1) ^ rotr64(w[i - 15], 8) ^ (w[i - 15] >> 7);
        uint64_t s1 = rotr64(w[i - 2], 19) ^ rotr64(w[i - 2], 61) ^ (w[i - 2] >> 6);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    /* Each round's result takes the place of the last of the eight values, so they trade places by name. */
    uint64_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], last = h[7];
#define ROUND(a, b, c, d, e, f, g, h, n) \
    { \
        uint64_t first = h + (rotr64(e, 14) ^ rotr64(e, 18) ^ rotr64(e, 41)) + ((e & f) ^ (~e & g)) + sha512_k[i + n] + w[i + n]; \
        d += first; \
        h = first + (rotr64(a, 28) ^ rotr64(a, 34) ^ rotr64(a, 39)) + ((a & b) ^ (a & c) ^ (b & c)); \
    }
    for (int i = 0; i < 80; i += 8)
    {
        ROUND(a, b, c, d, e, f, g, last, 0)
        ROUND(last, a, b, c, d, e, f, g, 1)
        ROUND(g, last, a, b, c, d, e, f, 2)
        ROUND(f, g, last, a, b, c, d, e, 3)
        ROUND(e, f, g, last, a, b, c, d, 4)
        ROUND(d, e, f, g, last, a, b, c, 5)
        ROUND(c, d, e, f, g, last, a, b, 6)
        ROUND(b, c, d, e, f, g, last, a, 7)
    }
#undef ROUND
    h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += last;
}

/* The digest of a list of bytes with MD5 (0), SHA-1 (1), SHA-256 (2) or SHA-512 (3). */
chi_list *chi_hash_digest(int64_t algorithm, chi_list *bytes)
{
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    size_t length = (size_t)chi_list_length(bytes);
    if (!data) { data = (const unsigned char *)""; }
    unsigned char digest[64];
    if (algorithm == algorithm_md5)
    {
        uint32_t h[4] = { 0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476 };
        run(h, md5_block, data, length, 64, 0);
        for (int i = 0; i < 16; i++) { digest[i] = (unsigned char)(h[i / 4] >> (8 * (i % 4))); }
        return chi_bytes_new(digest, 16);
    }
    if (algorithm == algorithm_sha1)
    {
        uint32_t h[5] = { 0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476, 0xc3d2e1f0 };
        run(h, sha1_block, data, length, 64, 1);
        for (int i = 0; i < 20; i++) { digest[i] = (unsigned char)(h[i / 4] >> (24 - 8 * (i % 4))); }
        return chi_bytes_new(digest, 20);
    }
    if (algorithm == algorithm_sha256)
    {
        uint32_t h[8] = { 0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19 };
        run(h, sha256_block, data, length, 64, 1);
        for (int i = 0; i < 32; i++) { digest[i] = (unsigned char)(h[i / 4] >> (24 - 8 * (i % 4))); }
        return chi_bytes_new(digest, 32);
    }
    uint64_t h[8] = { 0x6a09e667f3bcc908, 0xbb67ae8584caa73b, 0x3c6ef372fe94f82b, 0xa54ff53a5f1d36f1,
                      0x510e527fade682d1, 0x9b05688c2b3e6c1f, 0x1f83d9abfb41bd6b, 0x5be0cd19137e2179 };
    run(h, sha512_block, data, length, 128, 1);
    for (int i = 0; i < 64; i++) { digest[i] = (unsigned char)(h[i / 8] >> (56 - 8 * (i % 8))); }
    return chi_bytes_new(digest, 64);
}

/* CRC-32 as zip, gzip and PNG use it. */
int64_t chi_hash_crc32(chi_list *bytes)
{
    static uint32_t table[256];
    static int ready;
    if (!ready)
    {
        for (uint32_t i = 0; i < 256; i++)
        {
            uint32_t value = i;
            for (int bit = 0; bit < 8; bit++) { value = value & 1 ? 0xedb88320u ^ (value >> 1) : value >> 1; }
            table[i] = value;
        }
        ready = 1;
    }
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    int64_t length = chi_list_length(bytes);
    uint32_t crc = 0xffffffffu;
    for (int64_t i = 0; i < length; i++) { crc = table[(crc ^ data[i]) & 0xff] ^ (crc >> 8); }
    return (int64_t)(crc ^ 0xffffffffu);
}

/* 64-bit FNV-1a: fast and well spread, for hash tables, not for security. */
int64_t chi_hash_fnv1a(chi_list *bytes)
{
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    int64_t length = chi_list_length(bytes);
    uint64_t hash = 0xcbf29ce484222325u;
    for (int64_t i = 0; i < length; i++) { hash = (hash ^ data[i]) * 0x100000001b3u; }
    return (int64_t)hash;
}

chi_string *chi_encode_hex(chi_list *bytes)
{
    static const char digits[] = "0123456789abcdef";
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    int64_t length = chi_list_length(bytes);
    char *text = malloc((size_t)length * 2 + 1);
    if (!text) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < length; i++)
    {
        text[2 * i] = digits[data[i] >> 4];
        text[2 * i + 1] = digits[data[i] & 15];
    }
    chi_string *result = chi_string_new(text, length * 2);
    free(text);
    return result;
}

static int hex_value(unsigned char c)
{
    if (c >= '0' && c <= '9') { return c - '0'; }
    if (c >= 'a' && c <= 'f') { return c - 'a' + 10; }
    if (c >= 'A' && c <= 'F') { return c - 'A' + 10; }
    return -1;
}

/* Bytes from hexadecimal text; status 4 when it isn't an even number of hex digits. */
chi_list *chi_decode_hex(chi_string *text)
{
    chi_set_status(status_ok, "");
    const unsigned char *data = (const unsigned char *)text->bytes;
    int64_t length = text->byte_length;
    if (length % 2) { chi_set_status(status_other, "odd length"); return chi_bytes_new("", 0); }
    unsigned char *bytes = malloc((size_t)length / 2 + 1);
    if (!bytes) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < length / 2; i++)
    {
        int high = hex_value(data[2 * i]), low = hex_value(data[2 * i + 1]);
        if (high < 0 || low < 0)
        {
            free(bytes);
            chi_set_status(status_other, "not hexadecimal");
            return chi_bytes_new("", 0);
        }
        bytes[i] = (unsigned char)(high << 4 | low);
    }
    chi_list *result = chi_bytes_new(bytes, length / 2);
    free(bytes);
    return result;
}

/* Base64 with `+` and `/` and padding, or with `url` the URL-safe `-` and `_` without padding. */
chi_string *chi_encode_base64(chi_list *bytes, int32_t url)
{
    const char *alphabet = url ? "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_"
                               : "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    const unsigned char *data = (const unsigned char *)chi_list_data(bytes);
    int64_t length = chi_list_length(bytes);
    char *text = malloc((size_t)(length + 2) / 3 * 4 + 1);
    if (!text) { chi_trap("out of memory", 13); }
    int64_t written = 0;
    for (int64_t i = 0; i < length; i += 3)
    {
        uint32_t group = (uint32_t)data[i] << 16;
        int64_t count = length - i < 3 ? length - i : 3;
        if (count > 1) { group |= (uint32_t)data[i + 1] << 8; }
        if (count > 2) { group |= data[i + 2]; }
        for (int part = 0; part < 4; part++)
        {
            if (part <= count) { text[written++] = alphabet[(group >> (18 - 6 * part)) & 63]; }
            else if (!url) { text[written++] = '='; }
        }
    }
    chi_string *result = chi_string_new(text, written);
    free(text);
    return result;
}

static int base64_value(unsigned char c)
{
    if (c >= 'A' && c <= 'Z') { return c - 'A'; }
    if (c >= 'a' && c <= 'z') { return c - 'a' + 26; }
    if (c >= '0' && c <= '9') { return c - '0' + 52; }
    if (c == '+' || c == '-') { return 62; }
    if (c == '/' || c == '_') { return 63; }
    return -1;
}

/* Bytes from base64 in either alphabet, with or without padding; line breaks and spaces are
   skipped. Status 4 when it isn't base64. */
chi_list *chi_decode_base64(chi_string *text)
{
    chi_set_status(status_ok, "");
    const unsigned char *data = (const unsigned char *)text->bytes;
    int64_t length = text->byte_length;
    unsigned char *bytes = malloc((size_t)length / 4 * 3 + 3);
    if (!bytes) { chi_trap("out of memory", 13); }
    int64_t written = 0, padding = 0;
    uint32_t group = 0;
    int count = 0;
    for (int64_t i = 0; i < length; i++)
    {
        unsigned char c = data[i];
        if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { continue; }
        if (c == '=') { padding++; continue; }
        int value = base64_value(c);
        if (value < 0 || padding > 0) { count = -1; break; }
        group = group << 6 | (uint32_t)value;
        if (++count == 4)
        {
            bytes[written++] = (unsigned char)(group >> 16);
            bytes[written++] = (unsigned char)(group >> 8);
            bytes[written++] = (unsigned char)group;
            group = 0;
            count = 0;
        }
    }
    /* What's left is 2 or 3 characters for 1 or 2 bytes, and padding, if any, fills its group. */
    if (count == 1 || count < 0 || padding > 2 || (padding > 0 && count + padding != 4))
    {
        free(bytes);
        chi_set_status(status_other, "not base64");
        return chi_bytes_new("", 0);
    }
    if (count == 2) { bytes[written++] = (unsigned char)(group >> 4); }
    if (count == 3)
    {
        bytes[written++] = (unsigned char)(group >> 10);
        bytes[written++] = (unsigned char)(group >> 2);
    }
    chi_list *result = chi_bytes_new(bytes, written);
    free(bytes);
    return result;
}
