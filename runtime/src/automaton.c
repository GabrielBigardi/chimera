#include "chi_runtime.h"
#include "regex.h"
#include "vectors.h"

#include <stdlib.h>
#include <string.h>
#ifdef has_sse2
#include <cpuid.h>
#endif
/* Finds where a pattern matches, for std.regex (21.4). The program that a pattern compiles to can be at many steps at once.
   Here each set of steps that a text can lead to is one state of an automaton, which goes to the next with one look into a
   table for each byte of the text. States are made when a text first leads to them, since there can be far too many to make
   them all, and are forgotten when they take too much memory.

   An automaton knows where a match ends but not where it started, so a second one, for the pattern read backwards, goes from
   the end back to the start. What the groups captured is left to the program (regex.c), which then only has to look at the
   match itself.

   Both read the text's bytes: a character outside ASCII is a sequence of steps. */

enum { edge_limit = 60000, cache_limit = 1 << 21, stack_room = 64 };

/* ---- The graph of a program's steps ---- */

/* What's on one side of a position in the text, as far as assertions care. */
enum { side_none, side_line, side_word, side_other };
enum { always = -1 };

typedef struct { uint8_t low, high; int target, next; } byte_edge;
typedef struct { int target, condition, next; } empty_edge;
typedef struct { int bytes, last_bytes, empties, last_empties; } step;

typedef struct
{
    step *steps;
    byte_edge *bytes;
    empty_edge *empties;
    int step_count, step_capacity, byte_count, byte_capacity, empty_count, empty_capacity;
    int start, accept;
} graph;

static int new_step(graph *g)
{
    g->steps = chi_regex_grow(g->steps, &g->step_capacity, g->step_count + 1, sizeof *g->steps);
    g->steps[g->step_count] = (step){ -1, -1, -1, -1 };
    return g->step_count++;
}

/* Edges keep the order they're added in, which is that of preference. */
static void add_bytes(graph *g, int from, int low, int high, int target)
{
    g->bytes = chi_regex_grow(g->bytes, &g->byte_capacity, g->byte_count + 1, sizeof *g->bytes);
    g->bytes[g->byte_count] = (byte_edge){ (uint8_t)low, (uint8_t)high, target, -1 };
    if (g->steps[from].last_bytes < 0) { g->steps[from].bytes = g->byte_count; }
    else { g->bytes[g->steps[from].last_bytes].next = g->byte_count; }
    g->steps[from].last_bytes = g->byte_count++;
}

static void add_empty(graph *g, int from, int target, int condition)
{
    g->empties = chi_regex_grow(g->empties, &g->empty_capacity, g->empty_count + 1, sizeof *g->empties);
    g->empties[g->empty_count] = (empty_edge){ target, condition, -1 };
    if (g->steps[from].last_empties < 0) { g->steps[from].empties = g->empty_count; }
    else { g->empties[g->steps[from].last_empties].next = g->empty_count; }
    g->steps[from].last_empties = g->empty_count++;
}

static void free_graph(graph *g)
{
    free(g->steps);
    free(g->bytes);
    free(g->empties);
}

/* The bytes of a character of `size` bytes. Texts are valid UTF-8, so the first characters of each size needn't be exact. */
static void encode(uint32_t code, int size, int *bytes)
{
    static const int leads[] = { 0, 0, 0xC0, 0xE0, 0xF0 };
    for (int i = size - 1; i > 0; i--) { bytes[i] = (int)(0x80 | (code & 63)); code >>= 6; }
    bytes[0] = size == 1 ? (int)code : (int)(leads[size] | code);
}

/* Edges for the characters from `first` to `last`, all of `size` bytes, split until each byte of the sequence can be
   anything in a range of its own. Backwards, the last byte comes first. */
static void add_sequences(graph *g, int from, int target, uint32_t first, uint32_t last, int size, int backwards)
{
    for (int i = 1; i < size; i++)
    {
        uint32_t rest = (1u << (6 * i)) - 1;
        if ((first & ~rest) == (last & ~rest)) { continue; }
        if (first & rest)
        {
            add_sequences(g, from, target, first, first | rest, size, backwards);
            add_sequences(g, from, target, (first | rest) + 1, last, size, backwards);
            return;
        }
        if ((last & rest) != rest)
        {
            add_sequences(g, from, target, first, (last & ~rest) - 1, size, backwards);
            add_sequences(g, from, target, last & ~rest, last, size, backwards);
            return;
        }
    }
    int low[4], high[4];
    encode(first, size, low);
    encode(last, size, high);
    for (int i = 0; i < size; i++)
    {
        int at = backwards ? size - 1 - i : i;
        int next = i == size - 1 ? target : new_step(g);
        add_bytes(g, from, low[at], high[at], next);
        from = next;
    }
}

static void add_characters(graph *g, int from, int target, uint32_t first, uint32_t last, int backwards)
{
    static const uint32_t limits[] = { 0x7F, 0x7FF, 0xFFFF, 0x10FFFF };
    static const uint32_t starts[] = { 0, 0x80, 0x800, 0x10000 };
    for (int size = 1; size <= 4; size++)
    {
        uint32_t low = first > starts[size - 1] ? first : starts[size - 1], high = last < limits[size - 1] ? last : limits[size - 1];
        if (low > high) { continue; }
        if (size > 2 && low == starts[size - 1]) { low = 0; }
        if (high == 0x10FFFF) { high = 0x13FFFF; }
        add_sequences(g, from, target, low, high, size, backwards);
    }
}

/* ---- Characters that differ in case ---- */

typedef struct { uint32_t code, lower, upper, folded; } cased;
static cased *cased_table;
static int cased_count;

static uint32_t fold(uint32_t code) { return chi_simple_case(chi_simple_case(code, 1), 0); }

/* Every character with another case, made the first time that a pattern ignores case. */
static void prepare_cases(void)
{
    if (cased_table) { return; }
    int capacity = 0;
    for (int64_t at = 0;;)
    {
        int64_t code = chi_next_cased(&at);
        if (code < 0) { return; }
        cased_table = chi_regex_grow(cased_table, &capacity, cased_count + 1, sizeof *cased_table);
        cased_table[cased_count++] = (cased){ (uint32_t)code, chi_simple_case((uint32_t)code, 0), chi_simple_case((uint32_t)code, 1), fold((uint32_t)code) };
    }
}

static int by_first(const void *left, const void *right)
{
    uint32_t a = ((const char_range *)left)->first, b = ((const char_range *)right)->first;
    return a < b ? -1 : a > b;
}

static int contains(const char_range *ranges, int count, uint32_t code)
{
    for (int i = 0; i < count; i++) { if (code >= ranges[i].first && code <= ranges[i].last) { return 1; } }
    return 0;
}

/* Edges for the characters that a step of the program reads. */
static void add_step(graph *g, const regex_program *program, const instruction *read, int from, int target, int backwards)
{
    if (read->op == op_any) { add_characters(g, from, target, 0, 0x10FFFF, backwards); return; }
    if (read->op == op_any_but_newline)
    {
        add_characters(g, from, target, 0, '\n' - 1, backwards);
        add_characters(g, from, target, '\n' + 1, 0x10FFFF, backwards);
        return;
    }
    if (read->fold) { prepare_cases(); }
    if (read->op == op_char)
    {
        if (!read->fold) { add_characters(g, from, target, read->value, read->value, backwards); return; }
        int has_itself = 0;
        for (int i = 0; i < cased_count; i++)
        {
            if (cased_table[i].folded != read->value) { continue; }
            add_characters(g, from, target, cased_table[i].code, cased_table[i].code, backwards);
            has_itself |= cased_table[i].code == read->value;
        }
        if (!has_itself) { add_characters(g, from, target, read->value, read->value, backwards); }
        return;
    }
    const char_class *set = &program->classes[read->x];
    int capacity = 0, count = set->count;
    char_range *ranges = chi_regex_grow(NULL, &capacity, count + 1, sizeof *ranges);
    if (count > 0) { memcpy(ranges, set->ranges, (size_t)count * sizeof *ranges); }
    if (read->fold)
    {
        for (int i = 0; i < cased_count; i++)
        {
            const cased *c = &cased_table[i];
            if (contains(set->ranges, set->count, c->lower) || contains(set->ranges, set->count, c->upper) || contains(set->ranges, set->count, c->folded))
            {
                ranges = chi_regex_grow(ranges, &capacity, count + 1, sizeof *ranges);
                ranges[count++] = (char_range){ c->code, c->code };
            }
        }
    }
    qsort(ranges, (size_t)count, sizeof *ranges, by_first);
    uint32_t next = 0; /* The first character that isn't in the ranges so far. */
    for (int i = 0; i < count;)
    {
        uint32_t first = ranges[i].first, last = ranges[i].last;
        for (i++; i < count && ranges[i].first <= last + 1; i++) { if (ranges[i].last > last) { last = ranges[i].last; } }
        if (!set->negated) { add_characters(g, from, target, first, last, backwards); }
        else if (first > next) { add_characters(g, from, target, next, first - 1, backwards); }
        next = last + 1;
    }
    if (set->negated && next <= 0x10FFFF) { add_characters(g, from, target, next, 0x10FFFF, backwards); }
    free(ranges);
}

/* The program's steps, each under its own number, and the ones between a character's bytes after them. Backwards, every edge
   goes the other way, from the program's end to its start. Returns 0 when it's too large. */
static int make_graph(graph *g, const regex_program *program, int backwards)
{
    memset(g, 0, sizeof *g);
    for (int i = 0; i < program->length; i++) { new_step(g); }
    g->start = backwards ? program->length - 1 : 0;
    g->accept = backwards ? 0 : program->length - 1;
    for (int i = 0; i < program->length; i++)
    {
        const instruction *code = &program->code[i];
        if (g->byte_count > edge_limit) { return 0; }
#define ADD_EMPTY(to, condition) add_empty(g, backwards ? (to) : i, backwards ? i : (to), condition)
        switch (code->op)
        {
            case op_match: break;
            case op_split: ADD_EMPTY(code->x, always); ADD_EMPTY(code->y, always); break;
            case op_jump: ADD_EMPTY(code->x, always); break;
            case op_save: ADD_EMPTY(i + 1, always); break;
            case op_assert: ADD_EMPTY(i + 1, (int)code->value); break;
            default: add_step(g, program, code, backwards ? i + 1 : i, backwards ? i : i + 1, backwards);
        }
#undef ADD_EMPTY
    }
    return g->byte_count <= edge_limit;
}

/* Before a match, the search goes from one character to the next, and a match can start at each. */
static void add_search(graph *g)
{
    int again = new_step(g), rest = new_step(g), one = new_step(g), two = new_step(g), three = new_step(g);
    add_empty(g, again, g->start, always);
    add_empty(g, again, rest, always);
    add_bytes(g, rest, 0, 0xBF, again);
    add_bytes(g, rest, 0xC0, 0xDF, one);
    add_bytes(g, rest, 0xE0, 0xEF, two);
    add_bytes(g, rest, 0xF0, 0xF7, three);
    add_bytes(g, rest, 0xF8, 0xFF, again);
    add_bytes(g, three, 0x80, 0xBF, two);
    add_bytes(g, two, 0x80, 0xBF, one);
    add_bytes(g, one, 0x80, 0xBF, again);
    g->start = again;
}

/* ---- States ---- */

/* An entry of the table: where the state's row starts, and what's special about the state, if anything. */
#define unknown 0xFFFFFFFFu
#define is_match 0x80000000u
#define is_dead 0x40000000u
#define is_start 0x20000000u
#define special_from 0x20000000u
#define row_bits 0x1FFFFFFFu

/* A state's steps, in order of preference: those that read a byte or accept. When an assertion stands before some of them,
   it depends on the next byte which are reached, and in which order, so the state has the steps that the last byte led to
   instead, and what that byte was. */
typedef struct { int first, count; uint8_t side, has_conditions, matched; } state;

typedef struct
{
    graph steps;
    int is_forward;
    /* Bytes that no edge or assertion tells apart are of one kind. The end of the text is a kind too, the last. */
    uint8_t kinds[256];
    uint8_t examples[257];
    int kind_count;
    /* A row for each state, with the entry of the state that each kind of byte leads to. */
    uint32_t *entries;
    int entry_capacity;
    state *states;
    int state_count, state_capacity;
    int *members;
    int member_count, member_capacity;
    int *slots;
    int slot_count;
    uint32_t starts[4];
    /* The states with these steps are where nothing has matched yet. */
    int *start_steps, start_count, start_asks, marks_starts;
    /* Working memory */
    int *marks, mark, *stack, stack_capacity, *resolved, *reached, *entered, resolved_count, reached_count, entered_count, asks;
    /* How often the states were forgotten, how many there were in all, and how many bytes they were good for. */
    int64_t clear_count, made_count, byte_count;
} table;


static void *allocate(size_t count, size_t size)
{
    void *memory = calloc(count ? count : 1, size);
    if (!memory) { chi_trap("out of memory", 13); }
    return memory;
}

static int is_word_byte(int byte) { return (byte >= '0' && byte <= '9') || (byte >= 'A' && byte <= 'Z') || (byte >= 'a' && byte <= 'z') || byte == '_'; }

static int side_of(int byte) { return byte < 0 ? side_none : byte == '\n' ? side_line : is_word_byte(byte) ? side_word : side_other; }

static int holds(int condition, int left, int right)
{
    switch (condition)
    {
        case always: return 1;
        case at_text_start: return left == side_none;
        case at_text_end: return right == side_none;
        case at_line_start: return left == side_none || left == side_line;
        case at_line_end: return right == side_none || right == side_line;
        case at_word_boundary: return (left == side_word) != (right == side_word);
        default: return (left == side_word) == (right == side_word);
    }
}

/* Follows the empty edges from a step, in order of preference, to the steps that read a byte or accept, and adds those to a
   list. With `left` and `right` known, edges whose condition holds are followed too; without, `asks` tells that there are
   conditions. */
static int follow(table *t, int from, int *list, int count, int left, int right)
{
    const graph *g = &t->steps;
    int top = 0;
    t->stack[top++] = from;
    while (top > 0)
    {
        int at = t->stack[--top];
        if (t->marks[at] == t->mark) { continue; }
        t->marks[at] = t->mark;
        const step *s = &g->steps[at];
        int pushed = 0;
        for (int e = s->empties; e >= 0; e = g->empties[e].next)
        {
            if (g->empties[e].condition != always)
            {
                if (left < 0) { t->asks = 1; }
                if (left < 0 || !holds(g->empties[e].condition, left, right)) { continue; }
            }
            t->stack = chi_regex_grow(t->stack, &t->stack_capacity, top + pushed + 1, sizeof *t->stack);
            t->stack[top + pushed++] = g->empties[e].target;
        }
        /* The preferred one comes off the stack first. */
        for (int i = 0, j = pushed - 1; i < j; i++, j--) { int swap = t->stack[top + i]; t->stack[top + i] = t->stack[top + j]; t->stack[top + j] = swap; }
        top += pushed;
        if (s->bytes >= 0 || at == g->accept) { list[count++] = at; }
    }
    return count;
}

static void find_kinds(table *t, int uses_line, int uses_word)
{
    uint8_t starts[257] = { 0 };
    for (int i = 0; i < t->steps.byte_count; i++) { starts[t->steps.bytes[i].low] = 1; starts[t->steps.bytes[i].high + 1] = 1; }
    if (uses_line) { starts['\n'] = starts['\n' + 1] = 1; }
    if (uses_word) { for (int i = 1; i < 256; i++) { if (is_word_byte(i) != is_word_byte(i - 1)) { starts[i] = 1; } } }
    int kind = 0;
    for (int i = 0; i < 256; i++)
    {
        if (i > 0 && starts[i]) { kind++; }
        t->kinds[i] = (uint8_t)kind;
        if (i == 0 || starts[i]) { t->examples[kind] = (uint8_t)i; }
    }
    t->kind_count = kind + 2;
}

static void forget_states(table *t)
{
    t->state_count = 0;
    t->member_count = 0;
    for (int i = 0; i < t->slot_count; i++) { t->slots[i] = -1; }
    for (int i = 0; i < 4; i++) { t->starts[i] = unknown; }
}

static void open_table(table *t, int is_forward, int uses_line, int uses_word)
{
    t->is_forward = is_forward;
    find_kinds(t, uses_line, uses_word);
    size_t steps = (size_t)t->steps.step_count;
    t->marks = allocate(steps, sizeof *t->marks);
    t->resolved = allocate(steps, sizeof *t->resolved);
    t->reached = allocate(steps, sizeof *t->reached);
    t->entered = allocate(steps, sizeof *t->entered);
    t->start_steps = allocate(steps, sizeof *t->start_steps);
    t->stack = chi_regex_grow(NULL, &t->stack_capacity, stack_room, sizeof *t->stack);
    t->slot_count = 256;
    t->slots = allocate((size_t)t->slot_count, sizeof *t->slots);
    t->mark = 1;
    t->asks = 0;
    t->start_count = follow(t, t->steps.start, t->start_steps, 0, -1, -1);
    if (t->asks) { t->start_steps[0] = t->steps.start; t->start_count = 1; }
    t->start_asks = t->asks;
    forget_states(t);
}

static void close_table(table *t)
{
    free_graph(&t->steps);
    free(t->entries);
    free(t->states);
    free(t->members);
    free(t->slots);
    free(t->start_steps);
    free(t->marks);
    free(t->stack);
    free(t->resolved);
    free(t->reached);
    free(t->entered);
}

static uint32_t hash_of(const int *members, int count, int side, int matched, int asks)
{
    uint32_t hash = 2166136261u ^ (uint32_t)(side * 4 + matched * 2 + asks);
    for (int i = 0; i < count; i++) { hash = (hash ^ (uint32_t)members[i]) * 16777619u; }
    return hash ^ hash >> 15;
}

static int compare_steps(const void *left, const void *right) { return (*(const int *)left > *(const int *)right) - (*(const int *)left < *(const int *)right); }

/* The entry of the state with these steps: the one there is, or a new one. */
static uint32_t state_with(table *t, int *steps, int count, int asks, int side, int matched, int *was_cleared)
{
    if (count == 0 && !matched) { return is_dead; }
    /* Backwards, the longest match counts, so the steps' order doesn't matter. */
    if (!t->is_forward) { qsort(steps, (size_t)count, sizeof *steps, compare_steps); }
    if (!asks) { side = side_other; }
    uint32_t hash = hash_of(steps, count, side, matched, asks);
    int found = -1;
    for (uint32_t i = hash & (uint32_t)(t->slot_count - 1); t->slots[i] >= 0; i = (i + 1) & (uint32_t)(t->slot_count - 1))
    {
        const state *s = &t->states[t->slots[i]];
        if (s->count == count && s->side == side && s->matched == matched && s->has_conditions == asks && memcmp(t->members + s->first, steps, sizeof(int) * (size_t)s->count) == 0)
        { found = t->slots[i]; break; }
    }
    if (found < 0)
    {
        if (((size_t)t->state_count + 1) * (size_t)t->kind_count * sizeof(uint32_t) + ((size_t)t->member_count + (size_t)count) * sizeof(int) > cache_limit &&
            t->state_count > 0)
        {
            forget_states(t);
            t->clear_count++;
            *was_cleared = 1;
        }
        found = t->state_count++;
        t->made_count++;
        t->states = chi_regex_grow(t->states, &t->state_capacity, t->state_count, sizeof *t->states);
        t->members = chi_regex_grow(t->members, &t->member_capacity, t->member_count + count, sizeof *t->members);
        if (count) { memcpy(t->members + t->member_count, steps, sizeof(int) * (size_t)count); }
        t->states[found] = (state){ t->member_count, count, (uint8_t)side, (uint8_t)asks, (uint8_t)matched };
        t->member_count += count;
        t->entries = chi_regex_grow(t->entries, &t->entry_capacity, t->state_count * t->kind_count, sizeof *t->entries);
        memset(t->entries + (size_t)found * (size_t)t->kind_count, 0xFF, sizeof(uint32_t) * (size_t)t->kind_count);
        if (t->state_count * 2 > t->slot_count)
        {
            t->slot_count *= 2;
            free(t->slots);
            t->slots = allocate((size_t)t->slot_count, sizeof *t->slots);
            for (int i = 0; i < t->slot_count; i++) { t->slots[i] = -1; }
            for (int i = 0; i < t->state_count; i++)
            {
                const state *s = &t->states[i];
                uint32_t at = hash_of(t->members + s->first, s->count, s->side, s->matched, s->has_conditions) & (uint32_t)(t->slot_count - 1);
                while (t->slots[at] >= 0) { at = (at + 1) & (uint32_t)(t->slot_count - 1); }
                t->slots[at] = i;
            }
        }
        else
        {
            uint32_t at = hash & (uint32_t)(t->slot_count - 1);
            while (t->slots[at] >= 0) { at = (at + 1) & (uint32_t)(t->slot_count - 1); }
            t->slots[at] = found;
        }
    }
    uint32_t entry = (uint32_t)found * (uint32_t)t->kind_count;
    if (matched) { entry |= is_match; }
    else if (t->marks_starts && count == t->start_count && memcmp(steps, t->start_steps, sizeof(int) * (size_t)t->start_count) == 0) { entry |= is_start; }
    return entry;
}

static uint32_t start_state(table *t, int side)
{
    if (t->starts[side] == unknown)
    {
        int was_cleared = 0;
        memcpy(t->entered, t->start_steps, sizeof(int) * (size_t)t->start_count);
        uint32_t entry = state_with(t, t->entered, t->start_count, t->start_asks, side, 0, &was_cleared);
        t->starts[side] = entry;
    }
    return t->starts[side];
}

/* The entry that a kind of byte leads to from the state with a row. A match shows one byte late, in the state after the byte that follows it, because
   an assertion at its end can depend on that byte. */
static uint32_t next_state(table *t, uint32_t row, int kind)
{
    int from = (int)(row / (uint32_t)t->kind_count);
    const state s = t->states[from];
    int is_end = kind == t->kind_count - 1, byte = is_end ? -1 : t->examples[kind], side = side_of(byte);
    const int *list = t->members + s.first;
    int count = s.count;
    if (s.has_conditions)
    {
        t->mark++;
        t->resolved_count = 0;
        for (int i = 0; i < count; i++)
        {
            t->resolved_count = follow(t, list[i], t->resolved, t->resolved_count, t->is_forward ? s.side : side, t->is_forward ? side : s.side);
        }
        list = t->resolved;
        count = t->resolved_count;
    }
    t->mark++;
    t->reached_count = 0;
    t->entered_count = 0;
    t->asks = 0;
    int matched = 0;
    for (int i = 0; i < count; i++)
    {
        if (list[i] == t->steps.accept)
        {
            matched = 1;
            /* What comes after it is less preferred. */
            if (t->is_forward) { break; }
            continue;
        }
        if (is_end) { continue; }
        for (int e = t->steps.steps[list[i]].bytes; e >= 0; e = t->steps.bytes[e].next)
        {
            const byte_edge *edge = &t->steps.bytes[e];
            if (byte < edge->low || byte > edge->high || t->marks[edge->target] == t->mark) { continue; }
            t->entered[t->entered_count++] = edge->target;
            t->reached_count = follow(t, edge->target, t->reached, t->reached_count, -1, -1);
        }
    }
    if (t->mark > INT32_MAX - 4) { memset(t->marks, 0, sizeof(int) * (size_t)t->steps.step_count); t->mark = 1; }
    int was_cleared = 0;
    uint32_t next = t->asks ? state_with(t, t->entered, t->entered_count, 1, side, matched, &was_cleared) :
        state_with(t, t->reached, t->reached_count, 0, side, matched, &was_cleared);
    if (!was_cleared) { t->entries[row + (uint32_t)kind] = next; }
    return next;
}

/* ---- Where a match can start ---- */

/* Most patterns start with a few bytes that are rare in the text. Looking for two of those at once, sixteen places at a time,
   takes far less time than a step for each byte. */
enum { needle_limit = 8, needle_depth = 8 };

/* What a byte has to be: with the bits of `mask` set, one of `span` + 1 bytes from `low`. */
typedef struct { uint8_t mask, low, span; } byte_test;
typedef struct { int first, second; byte_test tests[2]; } needle;
typedef struct
{
    int count, reach, is_plain;
    needle needles[needle_limit];
} filter;

struct automaton
{
    table forward, backward;
    int has_backward, only_at_start, uses_line, uses_word, has_filter;
    filter filter;
    /* For a filter that looks for something inside matches: goes back from there to where the match can start. */
    table inner;
    int has_inner;
    /* The bytes that it looks for. */
    uint8_t inner_bytes[256];
    const regex_program *program;
};

/* The first bytes of matches: at each place the set of bytes that can be there, and the step after them. */
typedef struct { uint32_t sets[needle_depth][8]; int length, at; } prefix;

/* About how many of a thousand bytes of text or source code are this one. */
static double share_of(int byte)
{
    static const uint8_t letters[26] = { 65, 14, 28, 35, 100, 18, 17, 40, 60, 2, 8, 40, 22, 60, 62, 20, 2, 52, 55, 75, 25, 9, 14, 3, 14, 2 };
    if (byte >= 'a' && byte <= 'z') { return letters[byte - 'a']; }
    if (byte >= 'A' && byte <= 'Z') { return 4; }
    if (byte >= '0' && byte <= '9') { return 8; }
    return byte == ' ' ? 150 : byte == '\n' ? 25 : byte >= 0x80 ? 2 : byte < ' ' ? 1 : 7;
}

/* The test for a set of bytes, if there's one: a range, or one where a bit makes no difference, as between cases. */
static int test_for(const uint32_t *set, byte_test *test)
{
    int count = 0;
    for (int i = 0; i < 256; i++) { count += set[i >> 5] >> (i & 31) & 1; }
    for (int bit = 0; bit <= 8; bit++)
    {
        int mask = bit ? 1 << (bit - 1) : 0, low = -1, high = -1, matching = 0;
        for (int i = 0; i < 256; i++)
        {
            if (!(set[i >> 5] >> (i & 31) & 1) || (i & mask) != mask) { continue; }
            if (low < 0) { low = i; }
            high = i;
        }
        if (low < 0) { continue; }
        for (int i = 0; i < 256; i++)
        {
            int is_in = (uint8_t)((i | mask) - low) <= high - low;
            if (is_in && !(set[i >> 5] >> (i & 31) & 1)) { matching = -1; break; }
            matching += is_in;
        }
        if (matching == count) { *test = (byte_test){ (uint8_t)mask, (uint8_t)low, (uint8_t)(high - low) }; return 1; }
    }
    return 0;
}

/* The needles for prefixes, and about what they cost: which part of all places pass them, and a little for each needle, since
   it takes time as well. 1 when some prefix has no byte to look for. */
static double choose_needles(const prefix *prefixes, int count, filter *chosen)
{
    double total = 0;
    chosen->count = count;
    chosen->reach = 0;
    chosen->is_plain = 1;
    for (int i = 0; i < count; i++)
    {
        double best[2] = { 1, 1 };
        needle *n = &chosen->needles[i];
        int found = 0;
        for (int at = 0; at < prefixes[i].length; at++)
        {
            byte_test test;
            if (!test_for(prefixes[i].sets[at], &test)) { continue; }
            double share = 0;
            for (int byte = 0; byte < 256; byte++) { if (prefixes[i].sets[at][byte >> 5] >> (byte & 31) & 1) { share += share_of(byte) / 1000; } }
            if (share > 1) { share = 1; }
            if (!found || share < best[0])
            {
                best[1] = best[0]; n->second = n->first; n->tests[1] = n->tests[0];
                best[0] = share; n->first = at; n->tests[0] = test;
                if (!found) { best[1] = 1; n->second = at; n->tests[1] = test; }
                found = 1;
            }
            else
            {
                /* The same byte again says less: there are rows of dashes, and of spaces. */
                if (memcmp(&test, &n->tests[0], sizeof test) == 0 && share < 0.3) { share = 0.3; }
                if (share < best[1]) { best[1] = share; n->second = at; n->tests[1] = test; }
            }
        }
        if (!found) { return 1; }
        total += best[0] * best[1] + 0.0008;
        for (int k = 0; k < 2; k++)
        {
            int at = k ? n->second : n->first;
            if (at > chosen->reach) { chosen->reach = at; }
            if (n->tests[k].mask || n->tests[k].span) { chosen->is_plain = 0; }
        }
    }
    return total;
}

/* The prefixes with one more byte each. Returns how many there are then, or 0 when there are too many or a match can end. */
static int lengthen(table *t, prefix *prefixes, int count)
{
    prefix longer[needle_limit];
    int length = 0;
    const graph *g = &t->steps;
    for (int i = 0; i < count; i++)
    {
        /* As if every assertion held: more places than can match are fine, fewer aren't. */
        int first = length, top = 0;
        t->mark++;
        t->stack[top++] = prefixes[i].at;
        while (top > 0)
        {
            int at = t->stack[--top];
            if (t->marks[at] == t->mark) { continue; }
            t->marks[at] = t->mark;
            if (at == g->accept) { return 0; }
            for (int e = g->steps[at].empties; e >= 0; e = g->empties[e].next)
            {
                t->stack = chi_regex_grow(t->stack, &t->stack_capacity, top + 1, sizeof *t->stack);
                t->stack[top++] = g->empties[e].target;
            }
            for (int e = g->steps[at].bytes; e >= 0; e = g->bytes[e].next)
            {
                int to = first;
                while (to < length && longer[to].at != g->bytes[e].target) { to++; }
                if (to == length)
                {
                    if (length == needle_limit) { return 0; }
                    longer[length] = prefixes[i];
                    longer[length].length++;
                    longer[length].at = g->bytes[e].target;
                    memset(longer[length].sets[prefixes[i].length], 0, sizeof longer[length].sets[0]);
                    length++;
                }
                for (int byte = g->bytes[e].low; byte <= g->bytes[e].high; byte++) { longer[to].sets[prefixes[i].length][byte >> 5] |= 1u << (byte & 31); }
            }
        }
    }
    memcpy(prefixes, longer, (size_t)length * sizeof *prefixes);
    return length;
}

/* The best filter for the bytes from a step on, and what it costs; `best` when that isn't less. */
static double filter_from(table *t, int at, double best, filter *chosen)
{
    prefix prefixes[needle_limit];
    prefixes[0].length = 0;
    prefixes[0].at = at;
    int count = 1;
    for (int length = 1; length <= needle_depth; length++)
    {
        count = lengthen(t, prefixes, count);
        if (count == 0) { break; }
        filter candidate;
        memset(&candidate, 0, sizeof candidate);
        double share = choose_needles(prefixes, count, &candidate);
        if (share < best) { best = share; *chosen = candidate; }
    }
    return best;
}

/* Whether every match reads a byte with step `at`, and none of the steps before it can read the same byte. The byte is then
   the first of its kind in the match, so the match with the first one of the text is the leftmost. */
static int is_first_of_its_kind(table *t, int at)
{
    const graph *g = &t->steps;
    int top = 0;
    t->mark++;
    t->marks[at] = t->mark;
    t->stack[top++] = 0;
    while (top > 0)
    {
        int from = t->stack[--top];
        if (t->marks[from] == t->mark) { continue; }
        t->marks[from] = t->mark;
        if (from == g->accept) { return 0; }
        for (int e = g->steps[from].bytes; e >= 0; e = g->bytes[e].next)
        {
            for (int own = g->steps[at].bytes; own >= 0; own = g->bytes[own].next)
            {
                if (g->bytes[e].low <= g->bytes[own].high && g->bytes[own].low <= g->bytes[e].high) { return 0; }
            }
            t->stack = chi_regex_grow(t->stack, &t->stack_capacity, top + 1, sizeof *t->stack);
            t->stack[top++] = g->bytes[e].target;
        }
        for (int e = g->steps[from].empties; e >= 0; e = g->empties[e].next)
        {
            t->stack = chi_regex_grow(t->stack, &t->stack_capacity, top + 1, sizeof *t->stack);
            t->stack[top++] = g->empties[e].target;
        }
    }
    return 1;
}

/* How a match starts, or, when that's too common to look for, something that's in every match. */
static void find_filter(automaton *a)
{
    enum { inner_steps = 64 };
    double best = filter_from(&a->forward, 0, 0.04, &a->filter);
    a->has_filter = a->filter.count > 0;
    if (a->has_filter) { return; }
    int inner = -1;
    best = 0.02;
    for (int i = 1; i < a->program->length && i < inner_steps; i++)
    {
        if (a->program->code[i].op != op_char && a->program->code[i].op != op_class) { continue; }
        filter candidate;
        memset(&candidate, 0, sizeof candidate);
        double share = filter_from(&a->forward, i, best, &candidate);
        if (share < best && is_first_of_its_kind(&a->forward, i)) { best = share; a->filter = candidate; inner = i; }
    }
    if (inner < 0 || !make_graph(&a->inner.steps, a->program, 1)) { free_graph(&a->inner.steps); memset(&a->inner, 0, sizeof a->inner); return; }
    a->inner.steps.start = inner;
    open_table(&a->inner, 0, a->uses_line, a->uses_word);
    a->has_filter = a->has_inner = 1;
    for (int e = a->forward.steps.steps[inner].bytes; e >= 0; e = a->forward.steps.bytes[e].next)
    {
        for (int byte = a->forward.steps.bytes[e].low; byte <= a->forward.steps.bytes[e].high; byte++) { a->inner_bytes[byte] = 1; }
    }
}

#ifdef has_vectors
#define SUFFIX 16
#define WIDTH 16
#define TARGET
#include "places.h"
#endif

#ifdef has_sse2
__attribute__((target("avx2"))) static inline int first_set32(uint8_t __attribute__((vector_size(32))) found)
{
    int bits = _mm256_movemask_epi8((__m256i)found);
    return bits ? __builtin_ctz((unsigned)bits) : 32;
}
#define SUFFIX 32
#define WIDTH 32
#define TARGET __attribute__((target("avx2")))
#include "places.h"

/* Whether the processor has AVX2, and the system keeps its registers. */
static int has_avx2(void)
{
    static int known = -1;
    if (known >= 0) { return known; }
    unsigned a, b, c, d;
    known = 0;
    if (!__get_cpuid(1, &a, &b, &c, &d) || !(c & 1u << 27) || !(c & 1u << 28)) { return known; }
    __asm__("xgetbv" : "=a"(a), "=d"(d) : "c"(0));
    if ((a & 6) != 6 || !__get_cpuid_count(7, 0, &a, &b, &c, &d)) { return known; }
    return known = (b & 1u << 5) != 0;
}
#endif

enum { nothing = -1, gave_up = -2 };

static int64_t find_start(table *t, const unsigned char *text, int64_t length, int64_t from, int64_t end);

static int passes_at(const filter *f, const unsigned char *text, int64_t length, int64_t at)
{
    for (int i = 0; i < f->count; i++)
    {
        const needle *n = &f->needles[i];
        int64_t first = at + n->first, second = at + n->second;
        if (first >= length || second >= length) { continue; }
        if ((uint8_t)((text[first] | n->tests[0].mask) - n->tests[0].low) <= n->tests[0].span &&
            (uint8_t)((text[second] | n->tests[1].mask) - n->tests[1].low) <= n->tests[1].span) { return 1; }
    }
    return 0;
}

/* The first place from `at` on that passes a filter, or -1. */
static int64_t passing_place(const filter *f, const unsigned char *text, int64_t length, int64_t at)
{
#ifdef has_sse2
    int64_t found = has_avx2() ? find_place32(f, text, length, at, &at) : find_place16(f, text, length, at, &at);
    if (found >= 0) { return found; }
#elif defined(has_vectors)
    int64_t found = find_place16(f, text, length, at, &at);
    if (found >= 0) { return found; }
#endif
    for (; at < length; at++) { if (passes_at(f, text, length, at)) { return at; } }
    return nothing;
}

/* The first place from `at` on where a match can start: none starts before it. */
static int64_t next_place(automaton *a, const unsigned char *text, int64_t length, int64_t at)
{
    int64_t from = at;
    for (;;)
    {
        int64_t place = passing_place(&a->filter, text, length, from);
        if (place < 0 || !a->has_inner) { return place; }
        from = place + 1;
        /* The filter looks at two of the bytes that follow, so the place itself can still be something else. */
        if (!a->inner_bytes[text[place]]) { continue; }
        int64_t start = find_start(&a->inner, text, length, at, place);
        if (start != nothing) { return start; }
        /* A match can't have the byte twice, so none that starts up to here gets past it. */
        at = from;
    }
}

/* ---- Searching ---- */


/* Whether the automaton makes so many states that the program would be faster. */
static int is_wasted(table *t, int64_t bytes)
{
    t->byte_count += bytes;
    return t->clear_count >= 3 && t->byte_count < t->made_count * 10;
}

static int side_before(const unsigned char *text, int64_t at) { return side_of(at > 0 ? text[at - 1] : -1); }

/* Where the leftmost match from `from` on ends. */
static int64_t find_end(automaton *a, const unsigned char *text, int64_t length, int64_t from, int only_whether)
{
    table *t = &a->forward;
    int64_t at = from, end = nothing, counted = from, skipped = 0, stops = 0, pause = 1024, resume = a->has_filter ? 0 : INT64_MAX;
    if (a->has_filter)
    {
        at = next_place(a, text, length, at);
        if (at < 0) { return at; }
    }
    uint32_t row = start_state(t, side_before(text, at)) & row_bits;
    const uint32_t *entries = t->entries;
    const uint8_t *kinds = t->kinds;
    while (at < length)
    {
        /* Most of the time goes by here. */
        const unsigned char *byte = text + at, *stop = text + length;
        uint32_t next;
        do { next = entries[row + kinds[*byte++]]; } while (next < special_from && (row = next, byte < stop));
        at = byte - text;
        if (next < special_from) { break; }
        if (next == unknown)
        {
            int64_t cleared = t->clear_count;
            next = next_state(t, row, kinds[text[at - 1]]);
            entries = t->entries;
            if (t->clear_count != cleared)
            {
                if (is_wasted(t, at - counted)) { return gave_up; }
                counted = at;
            }
        }
        if (next & is_match)
        {
            end = at - 1;
            if (only_whether) { return end; }
        }
        else if (next & is_dead) { return end; }
        else if ((next & is_start) && at >= resume)
        {
            int64_t place = next_place(a, text, length, at);
            if (place < 0) { return place; }
            skipped += place - at;
            /* Where matches can start everywhere, looking for the places takes longer than it saves, so it stops for a while. */
            if (++stops > 64)
            {
                if (skipped < stops * 16) { resume = at + pause; pause *= 2; }
                stops = skipped = 0;
            }
            if (place > at)
            {
                at = place;
                next = start_state(t, side_before(text, at));
                entries = t->entries;
            }
        }
        row = next & row_bits;
    }
    uint32_t last = entries[row + (uint32_t)(t->kind_count - 1)];
    if (last == unknown) { last = next_state(t, row, t->kind_count - 1); }
    return last & is_match ? length : end;
}

/* Where the longest match that ends before `end` starts, not before `from`, with a table that goes backwards. */
static int64_t find_start(table *t, const unsigned char *text, int64_t length, int64_t from, int64_t end)
{
    int64_t at = end, start = nothing, counted = end;
    uint32_t row = start_state(t, side_of(end < length ? text[end] : -1)) & row_bits;
    const uint32_t *entries = t->entries;
    const uint8_t *kinds = t->kinds;
    while (at > from)
    {
        uint32_t next = entries[row + kinds[text[--at]]];
        if (next < special_from) { row = next; continue; }
        if (next == unknown)
        {
            int64_t cleared = t->clear_count;
            next = next_state(t, row, kinds[text[at]]);
            entries = t->entries;
            if (t->clear_count != cleared)
            {
                if (is_wasted(t, counted - at)) { return gave_up; }
                counted = at;
            }
        }
        if (next & is_match) { start = at + 1; }
        else if (next & is_dead) { return start; }
        row = next & row_bits;
    }
    int kind = from > 0 ? kinds[text[from - 1]] : t->kind_count - 1;
    uint32_t last = entries[row + (uint32_t)kind];
    if (last == unknown) { last = next_state(t, row, kind); }
    return last & is_match ? from : start;
}

/* Whether every way into the pattern starts with `^` or `\A`, so that only the text's start is of interest. */
static int starts_text(table *t)
{
    const graph *g = &t->steps;
    int top = 0;
    t->mark++;
    t->stack[top++] = 0;
    while (top > 0)
    {
        int at = t->stack[--top];
        if (t->marks[at] == t->mark) { continue; }
        t->marks[at] = t->mark;
        if (at == g->accept || g->steps[at].bytes >= 0) { return 0; }
        for (int e = g->steps[at].empties; e >= 0; e = g->empties[e].next)
        {
            if (g->empties[e].condition == at_text_start) { continue; }
            t->stack = chi_regex_grow(t->stack, &t->stack_capacity, top + 1, sizeof *t->stack);
            t->stack[top++] = g->empties[e].target;
        }
    }
    return 1;
}

automaton *chi_automaton_new(const regex_program *program)
{
    automaton *a = allocate(1, sizeof *a);
    a->program = program;
    for (int i = 0; i < program->length; i++)
    {
        if (program->code[i].op != op_assert) { continue; }
        a->uses_line |= program->code[i].value == at_line_start || program->code[i].value == at_line_end;
        a->uses_word |= program->code[i].value == at_word_boundary || program->code[i].value == at_not_word_boundary;
    }
    if (!make_graph(&a->forward.steps, program, 0)) { free_graph(&a->forward.steps); free(a); return NULL; }
    add_search(&a->forward.steps);
    open_table(&a->forward, 1, a->uses_line, a->uses_word);
    find_filter(a);
    a->forward.marks_starts = a->has_filter;
    a->only_at_start = starts_text(&a->forward);
    return a;
}

void chi_automaton_free(automaton *a)
{
    if (!a) { return; }
    close_table(&a->forward);
    if (a->has_backward) { close_table(&a->backward); }
    if (a->has_inner) { close_table(&a->inner); }
    free(a);
}

/* Only a pattern whose matches' starts matter needs the automaton that goes backwards. */
static int prepare_backward(automaton *a)
{
    if (a->has_backward) { return 1; }
    if (!make_graph(&a->backward.steps, a->program, 1)) { free_graph(&a->backward.steps); memset(&a->backward, 0, sizeof a->backward); return 0; }
    open_table(&a->backward, 0, a->uses_line, a->uses_word);
    a->has_backward = 1;
    return 1;
}

int chi_automaton_find(automaton *a, const unsigned char *text, int64_t length, int64_t from, int only_whether, int64_t *start, int64_t *end)
{
    if (a->only_at_start && from > 0) { return 0; }
    int64_t found = find_end(a, text, length, from, only_whether);
    if (found == gave_up) { return -1; }
    if (found == nothing) { return 0; }
    if (only_whether) { return 1; }
    if (!prepare_backward(a)) { return -1; }
    int64_t first = find_start(&a->backward, text, length, from, found);
    if (first < 0) { return -1; }
    *start = first;
    *end = found;
    return 1;
}

int chi_automaton_covers(automaton *a, const unsigned char *text, int64_t length)
{
    if (!prepare_backward(a)) { return -1; }
    int64_t start = find_start(&a->backward, text, length, 0, length);
    return start == gave_up ? -1 : start == 0;
}
