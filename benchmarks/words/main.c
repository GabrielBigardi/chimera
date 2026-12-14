#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef struct { char *word; int count; } entry;

int main(void)
{
    size_t capacity = 16384, length = 0;
    entry *table = calloc(capacity, sizeof *table);
    uint64_t seed = 42;
    char word[32];
    for (int i = 0; i < 1000000; i++)
    {
        seed = seed * 6364136223846793005ULL + 1442695040888963407ULL;
        int size = snprintf(word, sizeof word, "word%llu", (unsigned long long)((seed >> 33) % 5000));
        uint64_t hash = 1469598103934665603ULL;
        for (int c = 0; c < size; c++) { hash = (hash ^ (unsigned char)word[c]) * 1099511628211ULL; }
        size_t slot = hash & (capacity - 1);
        while (table[slot].word && strcmp(table[slot].word, word) != 0) { slot = (slot + 1) & (capacity - 1); }
        if (!table[slot].word) { table[slot].word = strdup(word); length++; }
        table[slot].count++;
    }
    const char *best = "";
    int most = 0;
    for (size_t i = 0; i < capacity; i++)
    {
        if (table[i].word && (table[i].count > most || (table[i].count == most && strcmp(table[i].word, best) < 0))) { best = table[i].word; most = table[i].count; }
    }
    printf("%zu words, the most common is %s (%d times)\n", length, best, most);
    return 0;
}
