#include "chi_runtime.h"

#include <inttypes.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#endif

/* The leak report of debug builds (18.5). A debug build calls chi_leak_start before `main`,
   records each class instance it creates with its type and where it was created
   (chi_leak_track), and forgets it when it's freed (chi_leak_untrack). When `main` has returned,
   every object should be freed; the report describes those that weren't.

   To find the reference cycles that keep them alive, the report runs each leaked instance's
   destroy function as a dry run (chi_leak_tracer): chi_release records a reference
   instead of releasing, so the instance's fields, and the lists, maps and boxes they hold, show
   which other instances it holds. Destructors, weak clearing and frees are skipped meanwhile.
   Instances are tracked in an array; each remembers its position in its second hidden word,
   which only debug builds give class objects, so forgetting one takes constant time. Everything runs with the baton held. */

static int tracking;

static void reach(void *object);
static void report(void);

typedef struct
{
    void *object;
    chi_string *type;
    chi_string *where;
} tracked_object;
static tracked_object *tracked;
static int64_t tracked_count, tracked_capacity;

static void *grow(void *items, int64_t *capacity, int64_t needed, size_t size)
{
    if (needed <= *capacity) { return items; }
    int64_t next = *capacity ? *capacity * 2 : 64;
    while (next < needed) { next *= 2; }
    void *grown = realloc(items, (size_t)next * size);
    if (!grown) { chi_trap("out of memory", 13); }
    *capacity = next;
    return grown;
}

/* A class object's second hidden word in a debug build, after the one for its weak cell and lock. */
static intptr_t *position_of(void *object) { return (intptr_t *)((void **)chi_data(object) + 1); }

void chi_leak_start(void)
{
    chi_leak_reporter = report;
    /* CHIMERA_LEAK_REPORT=0 turns the report off. */
#ifdef _WIN32
    char setting[4] = "";
    DWORD length = GetEnvironmentVariableA("CHIMERA_LEAK_REPORT", setting, sizeof setting);
    tracking = !(length == 1 && setting[0] == '0');
#else
    const char *setting = getenv("CHIMERA_LEAK_REPORT");
    tracking = !(setting && strcmp(setting, "0") == 0);
#endif
}

void chi_leak_track(void *object, chi_string *type, chi_string *where)
{
    if (!tracking || !object) { return; }
    tracked = grow(tracked, &tracked_capacity, tracked_count + 1, sizeof *tracked);
    tracked[tracked_count] = (tracked_object){ object, type, where };
    *position_of(object) = (intptr_t)(tracked_count + 1);
    tracked_count++;
}

void chi_leak_untrack(void *object)
{
    if (!tracking || chi_leak_tracer) { return; }
    intptr_t position = *position_of(object) - 1;
    if (position < 0 || position >= tracked_count || tracked[position].object != object) { return; }
    tracked[position] = tracked[--tracked_count];
    if (position < tracked_count) { *position_of(tracked[position].object) = position + 1; }
    *position_of(object) = 0;
}

/* Pointer tables, by open addressing. */
typedef struct
{
    void **keys;
    int64_t *values;
    int64_t capacity, count;
    int64_t *used;
    int64_t used_count, used_capacity;
} pointer_table;

static size_t hash_pointer(const void *pointer)
{
    uint64_t value = (uint64_t)(uintptr_t)pointer;
    value ^= value >> 33;
    value *= 0xff51afd7ed558ccdULL;
    value ^= value >> 33;
    return (size_t)value;
}

static int64_t table_find(const pointer_table *table, const void *key)
{
    if (table->capacity == 0) { return -1; }
    size_t mask = (size_t)table->capacity - 1;
    for (size_t slot = hash_pointer(key) & mask;; slot = (slot + 1) & mask)
    {
        if (!table->keys[slot]) { return -1; }
        if (table->keys[slot] == key) { return table->values[slot]; }
    }
}

static void table_put(pointer_table *table, void *key, int64_t value);

static void table_resize(pointer_table *table, int64_t capacity)
{
    pointer_table old = *table;
    table->keys = calloc((size_t)capacity, sizeof(void *));
    table->values = calloc((size_t)capacity, sizeof(int64_t));
    if (!table->keys || !table->values) { chi_trap("out of memory", 13); }
    table->capacity = capacity;
    table->count = 0;
    table->used_count = 0;
    for (int64_t i = 0; i < old.capacity; i++) { if (old.keys[i]) { table_put(table, old.keys[i], old.values[i]); } }
    free(old.keys);
    free(old.values);
}

static void table_put(pointer_table *table, void *key, int64_t value)
{
    if ((table->count + 1) * 2 > table->capacity) { table_resize(table, table->capacity ? table->capacity * 2 : 64); }
    size_t mask = (size_t)table->capacity - 1;
    size_t slot = hash_pointer(key) & mask;
    while (table->keys[slot] && table->keys[slot] != key) { slot = (slot + 1) & mask; }
    if (!table->keys[slot])
    {
        table->count++;
        table->used = grow(table->used, &table->used_capacity, table->used_count + 1, sizeof *table->used);
        table->used[table->used_count++] = (int64_t)slot;
    }
    table->keys[slot] = key;
    table->values[slot] = value;
}

/* Empties the table in time proportional to what it held. */
static void table_reset(pointer_table *table)
{
    for (int64_t i = 0; i < table->used_count; i++) { table->keys[table->used[i]] = NULL; }
    table->used_count = 0;
    table->count = 0;
}

static void table_free(pointer_table *table)
{
    free(table->keys);
    free(table->values);
    free(table->used);
}

/* The dry run's state: the instance being traced, the field being released, the references
   found, and the lists, maps and boxes still to look inside. */
typedef struct
{
    int64_t from, to;
    chi_string *label;
} reference;
typedef struct
{
    void *object;
    chi_string *label;
} pending_object;

static pointer_table instances, visited;
static int64_t tracing_from;
static chi_string *tracing_label;
static reference *references;
static int64_t reference_count, reference_capacity;
static pending_object *pending;
static int64_t pending_count, pending_capacity;

void chi_leak_field(chi_string *name)
{
    if (chi_leak_tracer) { tracing_label = name; }
}

int32_t chi_leak_tracing(void) { return chi_leak_tracer != NULL; }

/* chi_release's work during the dry run. */
static void reach(void *object)
{
    int64_t target = table_find(&instances, object);
    if (target >= 0)
    {
        references = grow(references, &reference_capacity, reference_count + 1, sizeof *references);
        references[reference_count++] = (reference){ tracing_from, target, tracing_label };
        return;
    }
    if (!((chi_header *)object)->destroy || table_find(&visited, object) >= 0) { return; }
    table_put(&visited, object, 0);
    pending = grow(pending, &pending_capacity, pending_count + 1, sizeof *pending);
    pending[pending_count++] = (pending_object){ object, tracing_label };
}

/* Strongly connected components (Tarjan's algorithm, without recursion). */
static int64_t *component_of(int64_t count, const int64_t *offsets, const reference *edges, int64_t *component_total)
{
    int64_t *index = malloc((size_t)count * sizeof(int64_t)), *low = malloc((size_t)count * sizeof(int64_t));
    int64_t *component = malloc((size_t)count * sizeof(int64_t)), *stack = malloc((size_t)count * sizeof(int64_t));
    int64_t *calls = malloc((size_t)count * sizeof(int64_t)), *next_edge = malloc((size_t)count * sizeof(int64_t));
    char *on_stack = calloc((size_t)count, 1);
    if (!index || !low || !component || !stack || !calls || !next_edge || !on_stack) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++) { index[i] = -1; }
    int64_t counter = 0, depth = 0, call_depth = 0, components = 0;
    for (int64_t start = 0; start < count; start++)
    {
        if (index[start] >= 0) { continue; }
        calls[call_depth++] = start;
        index[start] = low[start] = counter++;
        next_edge[start] = offsets[start];
        stack[depth++] = start;
        on_stack[start] = 1;
        while (call_depth > 0)
        {
            int64_t node = calls[call_depth - 1];
            if (next_edge[node] < offsets[node + 1])
            {
                int64_t to = edges[next_edge[node]++].to;
                if (index[to] < 0)
                {
                    index[to] = low[to] = counter++;
                    next_edge[to] = offsets[to];
                    stack[depth++] = to;
                    on_stack[to] = 1;
                    calls[call_depth++] = to;
                }
                else if (on_stack[to] && index[to] < low[node]) { low[node] = index[to]; }
                continue;
            }
            call_depth--;
            if (call_depth > 0)
            {
                int64_t parent = calls[call_depth - 1];
                if (low[node] < low[parent]) { low[parent] = low[node]; }
            }
            if (low[node] == index[node])
            {
                int64_t member;
                do
                {
                    member = stack[--depth];
                    on_stack[member] = 0;
                    component[member] = components;
                } while (member != node);
                components++;
            }
        }
    }
    free(index); free(low); free(stack); free(calls); free(next_edge); free(on_stack);
    *component_total = components;
    return component;
}

/* Text built up for the report. */
typedef struct
{
    char *text;
    size_t length, capacity;
} buffer;

static void append(buffer *out, const char *format, ...)
{
    va_list arguments;
    for (;;)
    {
        size_t room = out->capacity - out->length;
        va_start(arguments, format);
        int written = vsnprintf(out->text ? out->text + out->length : NULL, room, format, arguments);
        va_end(arguments);
        if (written < 0) { return; }
        if ((size_t)written < room) { out->length += (size_t)written; return; }
        size_t capacity = out->capacity ? out->capacity * 2 : 256;
        while (capacity < out->length + (size_t)written + 1) { capacity *= 2; }
        char *grown = realloc(out->text, capacity);
        if (!grown) { chi_trap("out of memory", 13); }
        out->text = grown;
        out->capacity = capacity;
    }
}

static const char *text_of(chi_string *string) { return string ? string->bytes : ""; }

/* A shortest loop of references from `start` back to it, through its component; gives the
   references in order and returns how many there are. */
static int64_t shortest_cycle(int64_t start, int64_t count, const int64_t *offsets, const reference *edges,
    const int64_t *component, int64_t *path_edges)
{
    int64_t *previous_edge = malloc((size_t)count * sizeof(int64_t)), *queue = malloc((size_t)count * sizeof(int64_t));
    if (!previous_edge || !queue) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++) { previous_edge[i] = -1; }
    int64_t head = 0, tail = 0, closing = -1;
    queue[tail++] = start;
    while (head < tail && closing < 0)
    {
        int64_t node = queue[head++];
        for (int64_t e = offsets[node]; e < offsets[node + 1]; e++)
        {
            int64_t to = edges[e].to;
            if (component[to] != component[start]) { continue; }
            if (to == start) { closing = e; break; }
            if (previous_edge[to] < 0) { previous_edge[to] = e; queue[tail++] = to; }
        }
    }
    int64_t length = 0;
    if (closing >= 0)
    {
        /* Back from the reference that closes the loop, then in order. */
        for (int64_t e = closing;; e = previous_edge[edges[e].from])
        {
            path_edges[length++] = e;
            if (edges[e].from == start) { break; }
        }
        for (int64_t a = 0, b = length - 1; a < b; a++, b--)
        {
            int64_t swap = path_edges[a];
            path_edges[a] = path_edges[b];
            path_edges[b] = swap;
        }
    }
    free(previous_edge);
    free(queue);
    return length;
}

static void describe(buffer *out, int64_t instance)
{
    append(out, "%s created at %s", text_of(tracked[instance].type), text_of(tracked[instance].where));
}

typedef struct
{
    char *text;
    int64_t count;
} group;

static void add_to_groups(group **groups, int64_t *group_count, int64_t *capacity, char *text)
{
    for (int64_t i = 0; i < *group_count; i++)
    {
        if (strcmp((*groups)[i].text, text) == 0) { (*groups)[i].count++; free(text); return; }
    }
    *groups = grow(*groups, capacity, *group_count + 1, sizeof **groups);
    (*groups)[(*group_count)++] = (group){ text, 1 };
}

enum { shown_groups = 10 };

static void report(void)
{
    int64_t live = chi_live_objects();
    if (!tracking || live <= 0) { return; }
    chi_flush_output();
    int64_t count = tracked_count;

    /* The dry run: which instances each leaked instance holds. */
    for (int64_t i = 0; i < count; i++) { table_put(&instances, tracked[i].object, i); }
    chi_leak_tracer = reach;
    for (int64_t i = 0; i < count; i++)
    {
        tracing_from = i;
        tracing_label = NULL;
        table_reset(&visited);
        chi_header *header = tracked[i].object;
        if (header->destroy) { header->destroy(tracked[i].object); }
        while (pending_count > 0)
        {
            pending_object item = pending[--pending_count];
            tracing_label = item.label;
            ((chi_header *)item.object)->destroy(item.object);
        }
    }
    chi_leak_tracer = NULL;

    /* References by the instance that holds them. */
    int64_t *offsets = calloc((size_t)count + 1, sizeof(int64_t));
    reference *edges = malloc((size_t)(reference_count ? reference_count : 1) * sizeof(reference));
    if (!offsets || !edges) { chi_trap("out of memory", 13); }
    for (int64_t e = 0; e < reference_count; e++) { offsets[references[e].from + 1]++; }
    for (int64_t i = 0; i < count; i++) { offsets[i + 1] += offsets[i]; }
    int64_t *fill = malloc(((size_t)count + 1) * sizeof(int64_t));
    if (!fill) { chi_trap("out of memory", 13); }
    memcpy(fill, offsets, ((size_t)count + 1) * sizeof(int64_t));
    for (int64_t e = 0; e < reference_count; e++) { edges[fill[references[e].from]++] = references[e]; }
    free(fill);

    int64_t components = 0;
    int64_t *component = count ? component_of(count, offsets, edges, &components) : NULL;
    int64_t *sizes = calloc((size_t)(components ? components : 1), sizeof(int64_t));
    char *cyclic = calloc((size_t)(components ? components : 1), 1);
    if (!sizes || !cyclic) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++) { sizes[component[i]]++; }
    for (int64_t i = 0; i < count; i++)
    {
        if (sizes[component[i]] > 1) { cyclic[component[i]] = 1; }
        for (int64_t e = offsets[i]; e < offsets[i + 1]; e++) { if (edges[e].to == i) { cyclic[component[i]] = 1; } }
    }

    /* Instances that cycles keep alive, without being part of one. */
    char *kept = calloc((size_t)(count ? count : 1), 1);
    int64_t *queue = malloc((size_t)(count ? count : 1) * sizeof(int64_t));
    if (!kept || !queue) { chi_trap("out of memory", 13); }
    int64_t head = 0, tail = 0;
    for (int64_t i = 0; i < count; i++) { if (cyclic[component[i]]) { kept[i] = 1; queue[tail++] = i; } }
    while (head < tail)
    {
        int64_t node = queue[head++];
        for (int64_t e = offsets[node]; e < offsets[node + 1]; e++) { if (!kept[edges[e].to]) { kept[edges[e].to] = 1; queue[tail++] = edges[e].to; } }
    }

    /* Each cycle once, by the shortest loop through its first instance, and grouped when the
       loops read alike. */
    group *cycles = NULL, *held = NULL, *outside = NULL;
    int64_t cycle_groups = 0, cycle_capacity = 0, held_groups = 0, held_capacity = 0, outside_groups = 0, outside_capacity = 0;
    int64_t cycle_total = 0, outside_total = 0;
    int64_t *path_edges = malloc((size_t)(count ? count : 1) * sizeof(int64_t));
    char *described = calloc((size_t)(components ? components : 1), 1);
    if (!path_edges || !described) { chi_trap("out of memory", 13); }
    for (int64_t i = 0; i < count; i++)
    {
        int64_t c = component[i];
        if (cyclic[c])
        {
            if (described[c]) { continue; }
            described[c] = 1;
            cycle_total++;
            int64_t length = shortest_cycle(i, count, offsets, edges, component, path_edges);
            buffer text = { 0 };
            append(&text, "  ");
            describe(&text, i);
            append(&text, "\n");
            for (int64_t step = 0; step < length; step++)
            {
                const reference *edge = &edges[path_edges[step]];
                append(&text, "    ");
                if (edge->label) { append(&text, ".%s ", edge->label->bytes); }
                if (edge->to == edge->from) { append(&text, "holds itself\n"); }
                else if (edge->to == i) { append(&text, "holds the first %s\n", text_of(tracked[i].type)); }
                else { append(&text, "holds "); describe(&text, edge->to); append(&text, "\n"); }
            }
            if (sizes[c] > length && sizes[c] > 1) { append(&text, "    (one loop among %" PRId64 " objects that hold each other)\n", sizes[c]); }
            add_to_groups(&cycles, &cycle_groups, &cycle_capacity, text.text);
            continue;
        }
        buffer text = { 0 };
        describe(&text, i);
        if (kept[i]) { add_to_groups(&held, &held_groups, &held_capacity, text.text); }
        else { outside_total++; add_to_groups(&outside, &outside_groups, &outside_capacity, text.text); }
    }

    buffer out = { 0 };
    int64_t values = live - count;
    append(&out, "leak report: %" PRId64 " %s never freed", live, live == 1 ? "object was" : "objects were");
    if (cycle_total > 0) { append(&out, ", because of %s:\n", cycle_total == 1 ? "a reference cycle" : "reference cycles"); }
    else { append(&out, ":\n"); }
    for (int64_t g = 0; g < cycle_groups && g < shown_groups; g++)
    {
        append(&out, "%s", cycles[g].text);
        if (cycles[g].count > 1) { append(&out, "    (%" PRId64 " cycles like this one)\n", cycles[g].count); }
    }
    if (cycle_groups > shown_groups) { append(&out, "  and %" PRId64 " more kinds of cycle\n", cycle_groups - shown_groups); }
    for (int64_t g = 0; g < held_groups && g < shown_groups; g++)
    {
        append(&out, "  kept alive by %s: %s", cycle_total == 1 ? "it" : "them", held[g].text);
        if (held[g].count > 1) { append(&out, " (%" PRId64 " of them)", held[g].count); }
        append(&out, "\n");
    }
    if (held_groups > shown_groups) { append(&out, "  and %" PRId64 " more kinds of object kept alive\n", held_groups - shown_groups); }
    for (int64_t g = 0; g < outside_groups && g < shown_groups; g++)
    {
        append(&out, "  held from outside Chimera code: %s", outside[g].text);
        if (outside[g].count > 1) { append(&out, " (%" PRId64 " of them)", outside[g].count); }
        append(&out, "\n");
    }
    if (outside_groups > shown_groups) { append(&out, "  and %" PRId64 " more kinds of object held from outside\n", outside_groups - shown_groups); }
    if (values > 0)
    {
        if (count > 0) { append(&out, "  and %" PRId64 " %s (strings, lists, maps, closures) that %s\n", values, values == 1 ? "value" : "values", count == 1 ? "it holds" : "they hold"); }
        else { append(&out, "  %" PRId64 " %s (strings, lists, maps, closures), held from outside Chimera code\n", values, values == 1 ? "value" : "values"); }
    }
    if (cycle_total > 0) { append(&out, "help: objects that hold each other are never freed; make one reference in each cycle `weak`, such as a child's reference to its parent (14.5)\n"); }
    if (outside_total > 0 || (count == 0 && values > 0)) { append(&out, "note: objects held from outside Chimera code were kept by a C library or `unsafe` code\n"); }
    append(&out, "note: debug builds report leaks when the program ends; CHIMERA_LEAK_REPORT=0 turns this off\n");
    (void)fwrite(out.text, 1, out.length, stderr);
    (void)fflush(stderr);

    free(out.text);
    for (int64_t g = 0; g < cycle_groups; g++) { free(cycles[g].text); }
    for (int64_t g = 0; g < held_groups; g++) { free(held[g].text); }
    for (int64_t g = 0; g < outside_groups; g++) { free(outside[g].text); }
    free(cycles); free(held); free(outside);
    free(path_edges); free(described); free(kept); free(queue);
    free(sizes); free(cyclic); free(component); free(offsets); free(edges);
    free(references); references = NULL; reference_count = reference_capacity = 0;
    free(pending); pending = NULL; pending_count = pending_capacity = 0;
    table_free(&instances); table_free(&visited);
    memset(&instances, 0, sizeof instances);
    memset(&visited, 0, sizeof visited);
}
