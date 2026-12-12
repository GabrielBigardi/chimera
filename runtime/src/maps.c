#include "chi_runtime.h"

#include <stdlib.h>
#include <string.h>

/* Maps and sets: keys and values are stored in insertion order, in two parallel arrays, and
   indexed by an open-addressing table of entry positions, so iteration order is predictable
   (6.9). A set has no values. A constant map compiled into the program has no index and is
   searched linearly; changing it first makes an indexed copy. */

static unsigned char *key_at(chi_map *map, int64_t index) { return map->keys + (size_t)(index * map->key_size); }
static unsigned char *value_at(chi_map *map, int64_t index) { return map->values + (size_t)(index * map->value_size); }

static void destroy_map(void *object)
{
    chi_map *map = object;
    for (int64_t i = 0; i < map->length; i++)
    {
        if (map->release_key) { map->release_key(key_at(map, i)); }
        if (map->release_value) { map->release_value(value_at(map, i)); }
    }
    if (chi_leak_tracing_active) { return; }
    free(map->keys);
    free(map->values);
    free(map->slots);
}

chi_map *chi_map_new(int64_t key_size, int64_t value_size, chi_value_fn retain_key, chi_value_fn release_key,
    chi_value_fn retain_value, chi_value_fn release_value, chi_hash_fn hash, chi_equal_fn equal)
{
    chi_map *map = chi_alloc((int64_t)(sizeof(chi_map) - sizeof(chi_header)), destroy_map);
    map->key_size = key_size;
    map->value_size = value_size;
    map->retain_key = retain_key;
    map->release_key = release_key;
    map->retain_value = retain_value;
    map->release_value = release_value;
    map->hash = hash;
    map->equal = equal;
    return map;
}

int64_t chi_map_length(chi_map *map) { return map->length; }
void *chi_map_key_at(chi_map *map, int64_t index)
{
    if (index < 0 || index >= map->length) { chi_trap("map index out of range", 22); }
    return key_at(map, index);
}
void *chi_map_value_at(chi_map *map, int64_t index)
{
    if (index < 0 || index >= map->length) { chi_trap("map index out of range", 22); }
    return value_at(map, index);
}

static uint64_t spread(int64_t hash)
{
    uint64_t value = (uint64_t)hash;
    value ^= value >> 33;
    value *= 0xff51afd7ed558ccdULL;
    value ^= value >> 33;
    return value;
}

/* Returns the entry index of `key`, or -1; `slot` receives where the key is or would go. */
static int64_t locate(chi_map *map, void *key, int64_t *slot)
{
    if (map->slot_count == 0)
    {
        if (slot) { *slot = -1; }
        for (int64_t i = 0; i < map->length; i++) { if (map->equal(key_at(map, i), key)) { return i; } }
        return -1;
    }
    uint64_t mask = (uint64_t)map->slot_count - 1;
    uint64_t position = spread(map->hash(key)) & mask;
    for (;;)
    {
        int64_t stored = map->slots[position];
        if (stored == 0) { if (slot) { *slot = (int64_t)position; } return -1; }
        if (map->equal(key_at(map, stored - 1), key)) { if (slot) { *slot = (int64_t)position; } return stored - 1; }
        position = (position + 1) & mask;
    }
}

static void reindex(chi_map *map, int64_t minimum)
{
    int64_t count = 8;
    while (count < minimum * 2) { count *= 2; }
    free(map->slots);
    map->slots = calloc((size_t)count, sizeof(int64_t));
    if (!map->slots) { chi_trap("out of memory", 13); }
    map->slot_count = count;
    uint64_t mask = (uint64_t)count - 1;
    for (int64_t i = 0; i < map->length; i++)
    {
        uint64_t position = spread(map->hash(key_at(map, i))) & mask;
        while (map->slots[position] != 0) { position = (position + 1) & mask; }
        map->slots[position] = i + 1;
    }
}

static void reserve(chi_map *map, int64_t count)
{
    if (count <= map->capacity) { return; }
    int64_t capacity = map->capacity < 4 ? 4 : map->capacity * 2;
    while (capacity < count) { capacity *= 2; }
    unsigned char *keys = realloc(map->keys, (size_t)(capacity * (map->key_size ? map->key_size : 1)));
    if (!keys) { chi_trap("out of memory", 13); }
    map->keys = keys;
    if (map->value_size > 0)
    {
        unsigned char *values = realloc(map->values, (size_t)(capacity * map->value_size));
        if (!values) { chi_trap("out of memory", 13); }
        map->values = values;
    }
    map->capacity = capacity;
}

void chi_map_unique(chi_map **place)
{
    chi_map *map = *place;
    if (map->header.references == 1) { return; }
    chi_map *copy = chi_map_new(map->key_size, map->value_size, map->retain_key, map->release_key,
        map->retain_value, map->release_value, map->hash, map->equal);
    if (map->length > 0)
    {
        reserve(copy, map->length);
        memcpy(copy->keys, map->keys, (size_t)(map->length * map->key_size));
        if (map->value_size > 0) { memcpy(copy->values, map->values, (size_t)(map->length * map->value_size)); }
        copy->length = map->length;
        for (int64_t i = 0; i < copy->length; i++)
        {
            if (copy->retain_key) { copy->retain_key(key_at(copy, i)); }
            if (copy->retain_value) { copy->retain_value(value_at(copy, i)); }
        }
    }
    reindex(copy, copy->length);
    chi_release(map);
    *place = copy;
}

void *chi_map_find(chi_map *map, void *key)
{
    int64_t index = locate(map, key, NULL);
    if (index < 0) { return NULL; }
    /* A set has no values: its key's address marks the hit. */
    return map->value_size > 0 ? (void *)value_at(map, index) : (void *)key_at(map, index);
}

void chi_map_put(chi_map **place, void *key, void *value)
{
    chi_map_unique(place);
    chi_map *map = *place;
    int64_t index = locate(map, key, NULL);
    if (index >= 0)
    {
        if (map->value_size > 0 && value)
        {
            unsigned char *target = value_at(map, index);
            if (map->retain_value) { map->retain_value(value); }
            if (map->release_value) { map->release_value(target); }
            memcpy(target, value, (size_t)map->value_size);
        }
        return;
    }
    reserve(map, map->length + 1);
    unsigned char *stored = key_at(map, map->length);
    if (map->key_size > 0) { memcpy(stored, key, (size_t)map->key_size); }
    if (map->retain_key) { map->retain_key(stored); }
    if (map->value_size > 0)
    {
        unsigned char *target = value_at(map, map->length);
        if (value) { memcpy(target, value, (size_t)map->value_size); } else { memset(target, 0, (size_t)map->value_size); }
        if (value && map->retain_value) { map->retain_value(target); }
    }
    map->length++;
    if (map->length * 2 > map->slot_count) { reindex(map, map->length); }
    else
    {
        int64_t slot;
        (void)locate(map, key, &slot);
        map->slots[slot] = map->length;
    }
}

int32_t chi_map_remove(chi_map **place, void *key, void *value)
{
    if (locate(*place, key, NULL) < 0) { return 0; }
    chi_map_unique(place);
    chi_map *map = *place;
    int64_t index = locate(map, key, NULL);
    if (map->release_key) { map->release_key(key_at(map, index)); }
    if (map->value_size > 0)
    {
        /* Ownership of the value moves to the caller when it asks for it. */
        if (value) { memcpy(value, value_at(map, index), (size_t)map->value_size); }
        else if (map->release_value) { map->release_value(value_at(map, index)); }
        memmove(value_at(map, index), value_at(map, index + 1), (size_t)((map->length - index - 1) * map->value_size));
    }
    memmove(key_at(map, index), key_at(map, index + 1), (size_t)((map->length - index - 1) * map->key_size));
    map->length--;
    reindex(map, map->length);
    return 1;
}

void chi_map_clear(chi_map **place)
{
    chi_map_unique(place);
    chi_map *map = *place;
    for (int64_t i = 0; i < map->length; i++)
    {
        if (map->release_key) { map->release_key(key_at(map, i)); }
        if (map->release_value) { map->release_value(value_at(map, i)); }
    }
    map->length = 0;
    if (map->slots) { memset(map->slots, 0, (size_t)map->slot_count * sizeof(int64_t)); }
}

int32_t chi_map_equal(chi_map *left, chi_map *right, chi_equal_fn value_equal)
{
    if (left->length != right->length) { return 0; }
    for (int64_t i = 0; i < left->length; i++)
    {
        void *other = chi_map_find(right, key_at(left, i));
        if (!other) { return 0; }
        if (value_equal && !value_equal(value_at(left, i), other)) { return 0; }
    }
    return 1;
}

int64_t chi_hash_int(int64_t value) { return (int64_t)spread(value); }
