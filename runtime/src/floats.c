#include "floats.h"

#include <math.h>
#include <string.h>

#include "powers_of_five.h"

#if defined(_MSC_VER) && !defined(__clang__)
#include <intrin.h>
static uint64_t multiply(uint64_t left, uint64_t right, uint64_t *high)
{
#ifdef _M_X64
    return _umul128(left, right, high);
#else
    *high = __umulh(left, right);
    return left * right;
#endif
}
int chi_trailing_zeros(uint64_t value) { unsigned long index; _BitScanForward64(&index, value); return (int)index; }
static int leading_zeros(uint64_t value) { unsigned long index; _BitScanReverse64(&index, value); return 63 - (int)index; }
#else
__extension__ typedef unsigned __int128 wide;
static uint64_t multiply(uint64_t left, uint64_t right, uint64_t *high)
{
    wide product = (wide)left * right;
    *high = (uint64_t)(product >> 64);
    return (uint64_t)product;
}
int chi_trailing_zeros(uint64_t value) { return __builtin_ctzll(value); }
static int leading_zeros(uint64_t value) { return __builtin_clzll(value); }
#endif

/* Reading */

static int is_digit(char c) { return c >= '0' && c <= '9'; }

/* Eight digits at once. The lowest byte has the first one: every system that programs run on is little-endian. */
static int are_digits(uint64_t bytes)
{
    return ((bytes & 0xF0F0F0F0F0F0F0F0) | (((bytes + 0x0606060606060606) & 0xF0F0F0F0F0F0F0F0) >> 4)) == 0x3333333333333333;
}
static uint64_t eight_digits(uint64_t bytes)
{
    bytes -= 0x3030303030303030;
    bytes = bytes * 10 + (bytes >> 8);
    return (((bytes & 0x000000FF000000FF) * 0x000F424000000064) + (((bytes >> 16) & 0x000000FF000000FF) * 0x0000271000000001)) >> 32;
}
const char *chi_digits_read(const char *at, const char *end, uint64_t *value)
{
    uint64_t result = *value;
    while (end - at >= 8)
    {
        uint64_t bytes;
        memcpy(&bytes, at, 8);
        if (!are_digits(bytes)) { break; }
        result = result * 100000000 + eight_digits(bytes);
        at += 8;
    }
    for (; at < end && is_digit(*at); at++) { result = result * 10 + (uint64_t)(*at - '0'); }
    *value = result;
    return at;
}

const char *chi_decimal_read(const char *text, const char *end, chi_decimal *decimal)
{
    memset(decimal, 0, sizeof *decimal);
    const char *at = text;
    if (at < end && *at == '-') { decimal->is_negative = 1; at++; }
    const char *first = at;
    uint64_t digits = 0;
    at = chi_digits_read(at, end, &digits);
    decimal->whole = at - first;
    if (at < end && *at == '.')
    {
        const char *start = at + 1;
        at = chi_digits_read(start, end, &digits);
        decimal->has_point = 1;
        decimal->fraction = at - start;
    }
    const char *last = at;
    if (at < end && (*at == 'e' || *at == 'E'))
    {
        const char *exponent = at + 1;
        int is_negative = exponent < end && *exponent == '-';
        if (exponent < end && (*exponent == '-' || *exponent == '+')) { exponent++; }
        if (exponent < end && is_digit(*exponent))
        {
            int64_t value = 0;
            for (; exponent < end && is_digit(*exponent); exponent++) { if (value < 1000000) { value = value * 10 + (*exponent - '0'); } }
            decimal->exponent = is_negative ? -value : value;
            decimal->has_exponent = 1;
            at = exponent;
        }
    }
    int64_t dropped = 0;
    if (decimal->whole + decimal->fraction > 19)
    {
        /* Zeros in front don't count. When there are still too many digits, the first 19 do. */
        const char *digit = first;
        while (digit < last && (*digit == '0' || *digit == '.')) { digit++; }
        int count = 0;
        digits = 0;
        for (; digit < last; digit++)
        {
            if (*digit == '.') { continue; }
            if (count < 19) { digits = digits * 10 + (uint64_t)(*digit - '0'); count++; }
            else { dropped++; }
        }
        decimal->is_cut = dropped > 0;
    }
    decimal->digits = digits;
    decimal->exponent += dropped - decimal->fraction;
    return at;
}

static double from_bits(uint64_t bits) { double value; memcpy(&value, &bits, sizeof value); return value; }

/* The method of Daniel Lemire's "Number Parsing at a Gigabyte per Second", after an idea by Michael Eisel: the digits times
   the first 128 bits of the power of five have enough correct bits to round to a double, but for rare cases that are
   recognized. The power of two only adds to the exponent. */
static int nearest(uint64_t digits, int64_t exponent, double *value)
{
    static const double exact[] = { 1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11,
        1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22 };
    if (digits == 0) { *value = 0; return 1; }
    /* Both are exact doubles, so one operation rounds once. */
    if (exponent >= -22 && exponent <= 22 && digits <= (uint64_t)1 << 53)
    {
        *value = exponent < 0 ? (double)digits / exact[-exponent] : (double)digits * exact[exponent];
        return 1;
    }
    if (exponent < first_power || exponent > 308) { return 0; }
    int shift = leading_zeros(digits);
    digits <<= shift;
    const uint64_t *power = powers_of_five[exponent - first_power];
    uint64_t high, low = multiply(digits, power[0], &high);
    if ((high & 0x1FF) == 0x1FF)
    {
        uint64_t more;
        (void)multiply(digits, power[1], &more);
        low += more;
        if (low < more) { high++; }
    }
    if (low == UINT64_MAX && (exponent < -27 || exponent > 55)) { return 0; }
    int top = (int)(high >> 63);
    uint64_t mantissa = high >> (top + 9);
    int64_t biased = ((217706 * exponent) >> 16) + 63 + top - shift + 1023;
    if (biased <= 0) { return 0; }
    /* Exactly between two doubles, the one whose last bit is 0 is nearest. */
    if (low <= 1 && exponent >= -4 && exponent <= 23 && (mantissa & 3) == 1 && mantissa << (top + 9) == high) { mantissa &= ~(uint64_t)1; }
    mantissa += mantissa & 1;
    mantissa >>= 1;
    if (mantissa >= (uint64_t)1 << 53) { mantissa = (uint64_t)1 << 52; biased++; }
    if (biased >= 2047) { return 0; }
    *value = from_bits((mantissa & (((uint64_t)1 << 52) - 1)) | (uint64_t)biased << 52);
    return 1;
}

int chi_decimal_value(const chi_decimal *decimal, double *value)
{
    double result, next;
    if (!nearest(decimal->digits, decimal->exponent, &result)) { return 0; }
    /* The digits that were cut off only matter when they'd lead to another double. */
    if (decimal->is_cut && (!nearest(decimal->digits + 1, decimal->exponent, &next) || next != result)) { return 0; }
    *value = decimal->is_negative ? -result : result;
    return 1;
}

/* Writing */

char *chi_decimal_write(char *end, uint64_t value)
{
    static const char pairs[] = "0001020304050607080910111213141516171819202122232425262728293031323334353637383940414243444546474849"
        "5051525354555657585960616263646566676869707172737475767778798081828384858687888990919293949596979899";
    while (value >= 100) { end -= 2; memcpy(end, pairs + value % 100 * 2, 2); value /= 100; }
    if (value >= 10) { end -= 2; memcpy(end, pairs + value * 2, 2); }
    else { *--end = (char)('0' + value); }
    return end;
}

/* The product's high part, with its last bit set when anything follows: enough to compare it with multiples of 2. */
static uint64_t scaled(const uint64_t power[2], uint64_t value)
{
    uint64_t high, carry, low = multiply(power[0], value, &high);
    (void)multiply(power[1], value, &carry);
    low += carry;
    if (low < carry) { high++; }
    return high | (low > 1);
}

/* The method of Raffaello Giulietti's "The Schubfach way to render doubles": among the numbers that read back as
   significand * 2^exponent, the shortest, and of those the nearest. The numbers below the first one of a power of two
   are closer to it than those above. */
static uint64_t shortest(uint64_t significand, int exponent, int is_first, int *decimal_exponent)
{
    int k = (exponent * 1262611 - (is_first ? 524031 : 0)) >> 22;
    int shift = exponent + ((-k * 1741647) >> 19) + 1;
    uint64_t power[2] = { powers_of_five[-k - first_power][0], powers_of_five[-k - first_power][1] };
    if (-k > 55) { power[1]++; }
    int is_even = !(significand & 1);
    uint64_t least = scaled(power, (4 * significand - 2 + (uint64_t)is_first) << shift) + !is_even;
    uint64_t value = scaled(power, (4 * significand) << shift);
    uint64_t most = scaled(power, (4 * significand + 2) << shift) - !is_even;
    uint64_t digits = value / 4;
    if (digits >= 10)
    {
        uint64_t fewer = digits / 10;
        int is_below = least <= 40 * fewer, is_above = 40 * fewer + 40 <= most;
        if (is_below != is_above) { *decimal_exponent = k + 1; return fewer + (uint64_t)is_above; }
    }
    *decimal_exponent = k;
    int is_below = least <= 4 * digits, is_above = 4 * digits + 4 <= most;
    if (is_below != is_above) { return digits + (uint64_t)is_above; }
    uint64_t middle = 4 * digits + 2;
    return digits + (value > middle || (value == middle && (digits & 1)));
}

int chi_float_write(double value, int32_t bits, char *out)
{
    char *start = out;
    if (signbit(value)) { *out++ = '-'; value = -value; }
    if (value == 0) { memcpy(out, "0.0", 3); return (int)(out - start) + 3; }
    uint64_t digits;
    int exponent;
    if (bits == 32)
    {
        float narrow = (float)value;
        uint32_t raw;
        memcpy(&raw, &narrow, sizeof raw);
        uint32_t fraction = raw & 0x7FFFFF, biased = raw >> 23;
        digits = shortest(biased ? fraction | 0x800000 : fraction, biased ? (int)biased - 150 : -149, fraction == 0 && biased > 1, &exponent);
    }
    else
    {
        uint64_t raw;
        memcpy(&raw, &value, sizeof raw);
        uint64_t fraction = raw & (((uint64_t)1 << 52) - 1), biased = raw >> 52;
        digits = shortest(biased ? fraction | (uint64_t)1 << 52 : fraction, biased ? (int)biased - 1075 : -1074, fraction == 0 && biased > 1, &exponent);
    }
    while (digits % 10 == 0) { digits /= 10; exponent++; }
    char text[20];
    int first = (int)(chi_decimal_write(text + sizeof text, digits) - text), count = (int)sizeof text - first;
    /* Where the point is, counted from the first digit. */
    int point = count + exponent;
    if (value < 1e-6 || value >= 1e21)
    {
        *out++ = text[first];
        if (count > 1) { *out++ = '.'; memcpy(out, text + first + 1, (size_t)count - 1); out += count - 1; }
        int power = point - 1;
        *out++ = 'e';
        *out++ = power < 0 ? '-' : '+';
        if (power < 0) { power = -power; }
        if (power >= 100) { *out++ = (char)('0' + power / 100); }
        if (power >= 10) { *out++ = (char)('0' + power / 10 % 10); }
        *out++ = (char)('0' + power % 10);
        return (int)(out - start);
    }
    if (point <= 0)
    {
        *out++ = '0'; *out++ = '.';
        for (int i = point; i < 0; i++) { *out++ = '0'; }
        memcpy(out, text + first, (size_t)count);
        return (int)(out - start) + count;
    }
    int whole = count < point ? count : point;
    memcpy(out, text + first, (size_t)whole);
    out += whole;
    for (int i = whole; i < point; i++) { *out++ = '0'; }
    *out++ = '.';
    if (whole == count) { *out++ = '0'; }
    else { memcpy(out, text + first + whole, (size_t)(count - whole)); out += count - whole; }
    return (int)(out - start);
}
