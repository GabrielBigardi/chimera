/* Floats and their decimal text, for the runtime's own files (floats.c). */
#ifndef CHI_FLOATS_H
#define CHI_FLOATS_H

#include <stdint.h>

/* A decimal number as it's written: digits * 10^exponent. */
typedef struct chi_decimal
{
    uint64_t digits;
    int64_t exponent;
    int32_t is_negative;
    /* Set when there were more digits than the 19 that fit, so the number lies between `digits` and `digits + 1`. */
    int32_t is_cut;
    /* How many digits were written before and after the point, and whether there was a point and an exponent. */
    int64_t whole, fraction;
    int32_t has_point, has_exponent;
} chi_decimal;

/* Reads digits from the start of a text into `*value`, which wraps around when there are too many, and returns where they
   end. */
const char *chi_digits_read(const char *text, const char *end, uint64_t *value);
/* How many zeros there are below the lowest bit of a number that isn't 0. */
int chi_trailing_zeros(uint64_t value);
/* Reads `-1.5e3` and the like from the start of a text, and returns where it stopped. An `e` without digits after it
   isn't part of the number. */
const char *chi_decimal_read(const char *text, const char *end, chi_decimal *decimal);
/* The nearest double, or 0 when that takes more than this knows: then strtod has to find it. That's so for one that's too
   large or too small for a normal double too. */
int chi_decimal_value(const chi_decimal *decimal, double *value);

/* Writes a whole number so that it ends at `end`, and returns where it starts. */
char *chi_decimal_write(char *end, uint64_t value);

enum { chi_float_room = 40 };
/* Writes the shortest text that reads back as the value, which is finite, into `out`, and returns its length. */
int chi_float_write(double value, int32_t bits, char *out);

#endif
