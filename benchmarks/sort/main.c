#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

static int compare(const void *left, const void *right)
{
    int64_t a = *(const int64_t *)left, b = *(const int64_t *)right;
    return a < b ? -1 : a > b;
}

int main(void)
{
    size_t count = 3000000;
    int64_t *numbers = malloc(count * sizeof *numbers);
    uint64_t seed = 7;
    for (size_t i = 0; i < count; i++) { seed = seed * 6364136223846793005ULL + 1442695040888963407ULL; numbers[i] = (int64_t)(seed >> 33); }
    qsort(numbers, count, sizeof *numbers, compare);
    uint64_t checksum = 0;
    for (size_t i = 0; i < count; i += 1000) { checksum += (uint64_t)numbers[i]; }
    printf("%zu sorted, checksum %llu\n", count, (unsigned long long)checksum);
    return 0;
}
