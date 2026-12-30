#ifndef CHI_VECTORS_H
#define CHI_VECTORS_H

/* Sixteen bytes at a time, with the compilers and processors that can. `has_vectors` says whether they're there; without, a
   loop over single bytes has to do. */

#include <stdint.h>
#include <string.h>
#if (defined(__clang__) || defined(__GNUC__)) && defined(__SSE2__)
#include <immintrin.h>
#define has_sse2 1
#define has_vectors 1
#elif defined(__clang__) && defined(__aarch64__)
#include <arm_neon.h>
#define has_vectors 1
#endif

#ifdef has_vectors
typedef uint8_t bytes16 __attribute__((vector_size(16)));

static inline bytes16 load16(const unsigned char *from)
{
    bytes16 bytes;
    memcpy(&bytes, from, sizeof bytes);
    return bytes;
}

/* The first place whose byte is set, all of its bits, or 16. */
static inline int first_set16(bytes16 found)
{
#ifdef has_sse2
    int bits = _mm_movemask_epi8((__m128i)found);
    return bits ? __builtin_ctz((unsigned)bits) : 16;
#else
    /* Four bits for each byte. */
    uint64_t bits = vget_lane_u64(vreinterpret_u64_u8(vshrn_n_u16(vreinterpretq_u16_u8((uint8x16_t)found), 4)), 0);
    return bits ? __builtin_ctzll(bits) / 4 : 16;
#endif
}
#endif

#endif
