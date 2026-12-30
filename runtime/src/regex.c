#include "chi_runtime.h"
#include "regex.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* std.regex (21.4). Patterns compile to a program for a Pike VM, which runs every way a pattern
   could match in step through the text at once. An automaton made from the program (automaton.c)
   finds the matches much faster, so the program itself only runs for what groups captured, and
   for the few patterns that the automaton is no good for. A match takes time in proportion to the text's
   length times the pattern's, never more, so no pattern can make a search run away; in exchange
   there are no backreferences or lookaround, as in RE2 and Go. Positions count characters
   (Unicode scalar values), as Chimera's strings do. */

enum { max_instructions = 100000, max_repeat = 1000, max_depth = 500, max_finder = 20000 };

void *chi_regex_grow(void *items, int *capacity, int needed, size_t size)
{
    if (needed <= *capacity) { return items; }
    int count = *capacity ? *capacity : 8;
    while (count < needed) { count *= 2; }
    void *grown = realloc(items, (size_t)count * size);
    if (!grown) { chi_trap("out of memory", 13); }
    *capacity = count;
    return grown;
}

static uint32_t fold_case(uint32_t value) { return chi_simple_case(chi_simple_case(value, 1), 0); }

static uint32_t decode_at(const unsigned char *bytes, int64_t length, int64_t *offset)
{
    uint32_t value = bytes[(*offset)++];
    int extra = value >= 0xF0 ? 3 : value >= 0xE0 ? 2 : value >= 0xC0 ? 1 : 0;
    if (extra) { value &= 0x3Fu >> extra; }
    for (; extra > 0 && *offset < length; extra--) { value = (value << 6) | (bytes[(*offset)++] & 0x3Fu); }
    return value;
}

/* ---- Parsing ---- */

typedef enum { node_empty, node_char, node_any, node_class, node_concat, node_alternate, node_repeat, node_group, node_assert } node_kind;
typedef struct node
{
    node_kind kind;
    uint32_t value;
    int fold, dotall, index, min, max, greedy;
    struct node **children;
    int count, capacity;
} node;

typedef struct
{
    const unsigned char *pattern;
    int64_t length, offset, position;
    regex_program *program;
    char error[200];
    int fold, multiline, dotall, depth;
    node **nodes;
    int node_count, node_capacity;
} parser;

static void *fail(parser *p, const char *message)
{
    if (!p->error[0]) { snprintf(p->error, sizeof p->error, "%s, at character %lld", message, (long long)p->position + 1); }
    return NULL;
}

static int64_t peek(parser *p)
{
    if (p->offset >= p->length) { return -1; }
    int64_t offset = p->offset;
    return decode_at(p->pattern, p->length, &offset);
}

static int64_t peek_second(parser *p)
{
    if (p->offset >= p->length) { return -1; }
    int64_t offset = p->offset;
    (void)decode_at(p->pattern, p->length, &offset);
    return offset < p->length ? decode_at(p->pattern, p->length, &offset) : -1;
}

static uint32_t take(parser *p)
{
    p->position++;
    return decode_at(p->pattern, p->length, &p->offset);
}

static node *make(parser *p, node_kind kind)
{
    node *n = calloc(1, sizeof *n);
    if (!n) { chi_trap("out of memory", 13); }
    n->kind = kind;
    n->index = -1;
    n->fold = p->fold;
    n->dotall = p->dotall;
    p->nodes = chi_regex_grow(p->nodes, &p->node_capacity, p->node_count + 1, sizeof *p->nodes);
    p->nodes[p->node_count++] = n;
    return n;
}

static void add_child(node *parent, node *child)
{
    parent->children = chi_regex_grow(parent->children, &parent->capacity, parent->count + 1, sizeof *parent->children);
    parent->children[parent->count++] = child;
}

static int new_class(regex_program *program)
{
    program->classes = chi_regex_grow(program->classes, &program->class_capacity, program->class_count + 1, sizeof *program->classes);
    memset(&program->classes[program->class_count], 0, sizeof *program->classes);
    return program->class_count++;
}

static void add_range(char_class *set, uint32_t first, uint32_t last)
{
    set->ranges = chi_regex_grow(set->ranges, &set->capacity, set->count + 1, sizeof *set->ranges);
    set->ranges[set->count].first = first;
    set->ranges[set->count].last = last;
    set->count++;
}

/* \d, \w and \s are ASCII, as in RE2; the capital letters are everything else. */
static void add_named_set(char_class *set, uint32_t letter)
{
    static const char_range digits[] = { { '0', '9' } };
    static const char_range words[] = { { '0', '9' }, { 'A', 'Z' }, { '_', '_' }, { 'a', 'z' } };
    static const char_range spaces[] = { { '\t', '\r' }, { ' ', ' ' } };
    const char_range *ranges = letter == 'd' || letter == 'D' ? digits : letter == 'w' || letter == 'W' ? words : spaces;
    int count = ranges == digits ? 1 : ranges == words ? 4 : 2;
    if (letter >= 'a')
    {
        for (int i = 0; i < count; i++) { add_range(set, ranges[i].first, ranges[i].last); }
        return;
    }
    uint32_t next = 0;
    for (int i = 0; i < count; i++)
    {
        if (ranges[i].first > next) { add_range(set, next, ranges[i].first - 1); }
        next = ranges[i].last + 1;
    }
    add_range(set, next, 0x10FFFF);
}

static int hex_digit(int64_t c)
{
    if (c >= '0' && c <= '9') { return (int)(c - '0'); }
    if (c >= 'a' && c <= 'f') { return (int)(c - 'a' + 10); }
    if (c >= 'A' && c <= 'F') { return (int)(c - 'A' + 10); }
    return -1;
}

/* Reads an escape after its backslash: a character in *code, or a set letter (d, D, w, W, s, S)
   in *set, or an assertion in *assertion. Returns 0 on errors. */
static int escape(parser *p, int in_class, uint32_t *code, uint32_t *set, int *assertion)
{
    *set = 0;
    *assertion = -1;
    if (peek(p) < 0) { fail(p, "the pattern ends with `\\`"); return 0; }
    uint32_t c = take(p);
    switch (c)
    {
        case 'n': *code = '\n'; return 1;
        case 'r': *code = '\r'; return 1;
        case 't': *code = '\t'; return 1;
        case 'f': *code = '\f'; return 1;
        case 'v': *code = '\v'; return 1;
        case 'a': *code = 7; return 1;
        case 'e': *code = 27; return 1;
        case '0': *code = 0; return 1;
        case 'd': case 'D': case 'w': case 'W': case 's': case 'S': *set = c; return 1;
        case 'x': case 'u':
        {
            uint32_t value = 0;
            if (peek(p) == '{')
            {
                take(p);
                int digits = 0;
                while (hex_digit(peek(p)) >= 0 && digits < 8) { value = value * 16 + (uint32_t)hex_digit(peek(p)); take(p); digits++; }
                if (digits == 0 || peek(p) != '}') { fail(p, "expected hexadecimal digits and `}`"); return 0; }
                take(p);
            }
            else
            {
                int wanted = c == 'x' ? 2 : 4;
                for (int i = 0; i < wanted; i++)
                {
                    if (hex_digit(peek(p)) < 0) { fail(p, c == 'x' ? "expected two hexadecimal digits after `\\x`" : "expected four hexadecimal digits after `\\u`"); return 0; }
                    value = value * 16 + (uint32_t)hex_digit(peek(p));
                    take(p);
                }
            }
            if (value > 0x10FFFF || (value >= 0xD800 && value <= 0xDFFF)) { fail(p, "that isn't a Unicode character"); return 0; }
            *code = value;
            return 1;
        }
        case 'b': case 'B': case 'A': case 'z':
            if (in_class) { fail(p, "a class can't hold an assertion such as `\\b`"); return 0; }
            *assertion = c == 'b' ? at_word_boundary : c == 'B' ? at_not_word_boundary : c == 'A' ? at_text_start : at_text_end;
            return 1;
        default:
            if (c < 0x80 && ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')))
            {
                char message[64];
                snprintf(message, sizeof message, "unknown escape `\\%c`", (char)c);
                fail(p, message);
                return 0;
            }
            *code = c;
            return 1;
    }
}

static node *parse_alternation(parser *p);

static node *parse_class(parser *p)
{
    take(p);
    node *n = make(p, node_class);
    n->index = new_class(p->program);
    char_class *set = &p->program->classes[n->index];
    if (peek(p) == '^') { take(p); set->negated = 1; }
    for (int first = 1;; first = 0)
    {
        int64_t c = peek(p);
        if (c < 0) { return fail(p, "missing `]`"); }
        if (c == ']' && !first) { take(p); break; }
        uint32_t low = 0, named = 0;
        int assertion = -1;
        set = &p->program->classes[n->index];
        if (c == '\\')
        {
            take(p);
            if (!escape(p, 1, &low, &named, &assertion)) { return NULL; }
            if (named) { add_named_set(set, named); continue; }
        }
        else { low = take(p); }
        uint32_t high = low;
        if (peek(p) == '-' && peek_second(p) != ']' && peek_second(p) >= 0)
        {
            take(p);
            if (peek(p) == '\\')
            {
                take(p);
                if (!escape(p, 1, &high, &named, &assertion)) { return NULL; }
                if (named) { return fail(p, "a range can't end in a set such as `\\d`"); }
            }
            else { high = take(p); }
            if (high < low) { return fail(p, "the range is out of order"); }
        }
        add_range(&p->program->classes[n->index], low, high);
    }
    return n;
}

static void name_group(regex_program *program, int group, char *name)
{
    program->names = chi_regex_grow(program->names, &program->name_capacity, group + 1, sizeof *program->names);
    program->names[group] = name;
}

static node *parse_group(parser *p)
{
    take(p);
    int capture = 1;
    int fold = p->fold, multiline = p->multiline, dotall = p->dotall;
    char *name = NULL;
    if (peek(p) == '?')
    {
        take(p);
        int64_t c = peek(p);
        if (c == ':') { take(p); capture = 0; }
        else if (c == '<' || (c == 'P' && peek_second(p) == '<'))
        {
            if (c == 'P') { take(p); }
            take(p);
            int64_t start = p->offset;
            while (peek(p) >= 0 && peek(p) != '>')
            {
                int64_t letter = peek(p);
                int digit = letter >= '0' && letter <= '9';
                if (!(digit && p->offset > start) && !(letter >= 'a' && letter <= 'z') && !(letter >= 'A' && letter <= 'Z') && letter != '_')
                { return fail(p, "a group name has letters, digits and `_`, and starts with a letter"); }
                take(p);
            }
            if (peek(p) != '>' || p->offset == start) { return fail(p, "expected a group name and `>`"); }
            size_t size = (size_t)(p->offset - start);
            name = malloc(size + 1);
            if (!name) { chi_trap("out of memory", 13); }
            memcpy(name, p->pattern + start, size);
            name[size] = 0;
            take(p);
            for (int group = 1; group < p->program->groups; group++)
            {
                if (p->program->names[group] && strcmp(p->program->names[group], name) == 0)
                {
                    free(name);
                    return fail(p, "two groups have the same name");
                }
            }
        }
        else
        {
            int on = 1;
            for (;;)
            {
                c = peek(p);
                if (c == 'i') { p->fold = on; }
                else if (c == 'm') { p->multiline = on; }
                else if (c == 's') { p->dotall = on; }
                else if (c == '-' && on) { on = 0; }
                else { break; }
                take(p);
            }
            if (c == ')') { take(p); return make(p, node_empty); } /* (?i) lasts to the end of the group it's in. */
            if (c != ':') { return fail(p, "expected `:`, `<name>` or the flags i, m and s after `(?`"); }
            take(p);
            capture = 0;
        }
    }
    int group = -1;
    if (capture)
    {
        group = p->program->groups++;
        name_group(p->program, group, name);
    }
    if (++p->depth > max_depth) { return fail(p, "the groups nest too deeply"); }
    node *inner = parse_alternation(p);
    p->depth--;
    if (!inner) { return NULL; }
    if (peek(p) != ')') { return fail(p, "missing `)`"); }
    take(p);
    p->fold = fold;
    p->multiline = multiline;
    p->dotall = dotall;
    node *n = make(p, node_group);
    n->index = group;
    add_child(n, inner);
    return n;
}

static node *parse_atom(parser *p)
{
    int64_t c = peek(p);
    switch (c)
    {
        case '(': return parse_group(p);
        case '[': return parse_class(p);
        case '*': case '+': case '?': return fail(p, "nothing to repeat");
        case '.': take(p); return make(p, node_any);
        case '^': case '$':
        {
            take(p);
            node *n = make(p, node_assert);
            n->value = c == '^' ? (p->multiline ? at_line_start : at_text_start) : (p->multiline ? at_line_end : at_text_end);
            return n;
        }
        case '\\':
        {
            take(p);
            uint32_t code = 0, set = 0;
            int assertion = -1;
            if (!escape(p, 0, &code, &set, &assertion)) { return NULL; }
            if (assertion >= 0)
            {
                node *n = make(p, node_assert);
                n->value = (uint32_t)assertion;
                return n;
            }
            if (set)
            {
                node *n = make(p, node_class);
                n->index = new_class(p->program);
                add_named_set(&p->program->classes[n->index], set);
                return n;
            }
            node *n = make(p, node_char);
            n->value = code;
            return n;
        }
        default:
        {
            node *n = make(p, node_char);
            n->value = take(p);
            return n;
        }
    }
}

/* `{n}`, `{n,}` or `{n,m}`; anything else after `{` is a literal brace. */
static int counted(parser *p, int *min, int *max)
{
    int64_t offset = p->offset + 1, position = p->position + 1;
    int64_t numbers[2] = { -1, -1 };
    int comma = 0;
    for (int which = 0; which < 2; which++)
    {
        while (offset < p->length && p->pattern[offset] >= '0' && p->pattern[offset] <= '9')
        {
            numbers[which] = (numbers[which] < 0 ? 0 : numbers[which]) * 10 + (p->pattern[offset] - '0');
            if (numbers[which] > 100000) { numbers[which] = 100000; }
            offset++;
            position++;
        }
        if (which == 0 && offset < p->length && p->pattern[offset] == ',') { comma = 1; offset++; position++; continue; }
        break;
    }
    if (numbers[0] < 0 || offset >= p->length || p->pattern[offset] != '}') { return 0; }
    p->offset = offset + 1;
    p->position = position + 1;
    *min = (int)numbers[0];
    *max = comma ? (int)numbers[1] : (int)numbers[0];
    return 1;
}

static node *parse_repeats(parser *p, node *atom)
{
    for (;;)
    {
        int64_t c = peek(p);
        int min, max;
        if (c == '*' || c == '+' || c == '?')
        {
            take(p);
            min = c == '+' ? 1 : 0;
            max = c == '?' ? 1 : -1;
        }
        else if (c != '{' || !counted(p, &min, &max)) { return atom; }
        if (min > max_repeat || max > max_repeat) { return fail(p, "a repeat count is over 1000"); }
        if (max >= 0 && max < min) { return fail(p, "the repeat counts are out of order"); }
        if (atom->kind == node_repeat) { return fail(p, "repeat a repeat by putting it in a group first"); }
        node *n = make(p, node_repeat);
        n->min = min;
        n->max = max;
        n->greedy = 1;
        if (peek(p) == '?') { take(p); n->greedy = 0; }
        add_child(n, atom);
        atom = n;
    }
}

static node *parse_concat(parser *p)
{
    node *sequence = make(p, node_concat);
    for (;;)
    {
        int64_t c = peek(p);
        if (c < 0 || c == '|' || c == ')') { return sequence; }
        node *atom = parse_atom(p);
        if (!atom) { return NULL; }
        atom = parse_repeats(p, atom);
        if (!atom) { return NULL; }
        add_child(sequence, atom);
    }
}

static node *parse_alternation(parser *p)
{
    node *first = parse_concat(p);
    if (!first || peek(p) != '|') { return first; }
    node *choice = make(p, node_alternate);
    add_child(choice, first);
    while (peek(p) == '|')
    {
        take(p);
        node *branch = parse_concat(p);
        if (!branch) { return NULL; }
        add_child(choice, branch);
    }
    return choice;
}

/* ---- Compiling ---- */

static int emit(regex_program *program, uint8_t op, uint32_t value, int x, int y, int fold)
{
    if (program->length >= max_instructions) { return -1; }
    program->code = chi_regex_grow(program->code, &program->capacity, program->length + 1, sizeof *program->code);
    instruction *step = &program->code[program->length];
    step->op = op;
    step->value = value;
    step->x = x;
    step->y = y;
    step->fold = (uint8_t)fold;
    return program->length++;
}

static void prefer(regex_program *program, int split, int greedy)
{
    if (!greedy)
    {
        int32_t first = program->code[split].x;
        program->code[split].x = program->code[split].y;
        program->code[split].y = first;
    }
}

static int compile_node(regex_program *program, node *n)
{
    switch (n->kind)
    {
        case node_empty: return 1;
        case node_char: return emit(program, op_char, n->fold ? fold_case(n->value) : n->value, 0, 0, n->fold) >= 0;
        case node_any: return emit(program, n->dotall ? op_any : op_any_but_newline, 0, 0, 0, 0) >= 0;
        case node_class: return emit(program, op_class, 0, n->index, 0, n->fold) >= 0;
        case node_assert: return emit(program, op_assert, n->value, 0, 0, 0) >= 0;
        case node_concat:
            for (int i = 0; i < n->count; i++) { if (!compile_node(program, n->children[i])) { return 0; } }
            return 1;
        case node_group:
            if (n->index >= 0 && emit(program, op_save, (uint32_t)(2 * n->index), 0, 0, 0) < 0) { return 0; }
            if (!compile_node(program, n->children[0])) { return 0; }
            return n->index < 0 || emit(program, op_save, (uint32_t)(2 * n->index + 1), 0, 0, 0) >= 0;
        case node_alternate:
        {
            int *jumps = malloc(sizeof(int) * (size_t)n->count);
            if (!jumps) { chi_trap("out of memory", 13); }
            int done = 1;
            for (int i = 0; i < n->count - 1 && done; i++)
            {
                int split = emit(program, op_split, 0, program->length + 1, 0, 0);
                done = split >= 0 && compile_node(program, n->children[i]);
                if (done) { jumps[i] = emit(program, op_jump, 0, 0, 0, 0); done = jumps[i] >= 0; }
                if (done) { program->code[split].y = program->length; }
            }
            done = done && compile_node(program, n->children[n->count - 1]);
            for (int i = 0; i < n->count - 1 && done; i++) { program->code[jumps[i]].x = program->length; }
            free(jumps);
            return done;
        }
        case node_repeat:
        {
            node *child = n->children[0];
            for (int i = 0; i < n->min; i++) { if (!compile_node(program, child)) { return 0; } }
            if (n->max < 0)
            {
                int loop = emit(program, op_split, 0, program->length + 1, 0, 0);
                if (loop < 0 || !compile_node(program, child) || emit(program, op_jump, 0, loop, 0, 0) < 0) { return 0; }
                program->code[loop].y = program->length;
                prefer(program, loop, n->greedy);
                return 1;
            }
            int optional = n->max - n->min;
            if (optional == 0) { return 1; }
            int *splits = malloc(sizeof(int) * (size_t)optional);
            if (!splits) { chi_trap("out of memory", 13); }
            int done = 1;
            for (int i = 0; i < optional && done; i++)
            {
                splits[i] = emit(program, op_split, 0, program->length + 1, 0, 0);
                done = splits[i] >= 0 && compile_node(program, child);
            }
            for (int i = 0; i < optional && done; i++)
            {
                program->code[splits[i]].y = program->length;
                prefer(program, splits[i], n->greedy);
            }
            free(splits);
            return done;
        }
    }
    return 0;
}

/* ---- Matching ---- */

typedef struct { int *pcs; int64_t *caps; int count; } thread_list;
typedef struct { int pc, slot; int64_t old, old_byte; } pending;

/* Each thread's captures: `slots` character positions (start and end of each group), then the
   same positions in bytes, so Chimera can cut the text without counting characters again. */
struct machine
{
    const regex_program *program;
    int slots;
    int64_t *marks, generation;
    pending *stack;
    thread_list lists[2];
    int64_t *scratch, *found;
};

static void free_machine(machine *m)
{
    if (!m) { return; }
    for (int i = 0; i < 2; i++) { free(m->lists[i].pcs); free(m->lists[i].caps); }
    free(m->marks);
    free(m->stack);
    free(m->scratch);
    free(m->found);
    free(m);
}

static void free_program(regex_program *program)
{
    if (!program) { return; }
    for (int i = 0; i < program->class_count; i++) { free(program->classes[i].ranges); }
    for (int i = 0; i < program->groups && program->names; i++) { free(program->names[i]); }
    free(program->classes);
    free(program->names);
    free(program->code);
    chi_automaton_free(program->finder);
    free_machine(program->matcher);
    free(program);
}

/* Compiles a pattern; 0 with the status set when it isn't valid. */
int64_t chi_regex_compile(chi_string *pattern)
{
    chi_set_status(0, "");
    regex_program *program = calloc(1, sizeof *program);
    if (!program) { chi_trap("out of memory", 13); }
    program->groups = 1;
    name_group(program, 0, NULL);
    parser p = { 0 };
    p.pattern = (const unsigned char *)pattern->bytes;
    p.length = pattern->byte_length;
    p.program = program;
    node *root = parse_alternation(&p);
    if (root && peek(&p) == ')') { root = fail(&p, "this `)` has no `(`"); }
    int compiled = root && emit(program, op_save, 0, 0, 0, 0) >= 0 && compile_node(program, root) && emit(program, op_save, 1, 0, 0, 0) >= 0 &&
        emit(program, op_match, 0, 0, 0, 0) >= 0;
    if (root && !compiled) { snprintf(p.error, sizeof p.error, "the pattern is too big; it would take over %d steps", max_instructions); }
    for (int i = 0; i < p.node_count; i++) { free(p.nodes[i]->children); free(p.nodes[i]); }
    free(p.nodes);
    if (!compiled)
    {
        chi_set_status(4, p.error);
        free_program(program);
        return 0;
    }
    return (int64_t)(intptr_t)program;
}

void chi_regex_free(int64_t handle) { free_program((regex_program *)(intptr_t)handle); }

/* The number of capture groups, not counting the whole match. */
int64_t chi_regex_groups(int64_t handle) { return ((regex_program *)(intptr_t)handle)->groups - 1; }

/* Each group's name, or an empty line for an unnamed group, from group 1. */
chi_string *chi_regex_names(int64_t handle)
{
    regex_program *program = (regex_program *)(intptr_t)handle;
    size_t size = 1;
    for (int i = 1; i < program->groups; i++) { size += (program->names[i] ? strlen(program->names[i]) : 0) + 1; }
    char *text = malloc(size);
    if (!text) { chi_trap("out of memory", 13); }
    size_t length = 0;
    for (int i = 1; i < program->groups; i++)
    {
        if (i > 1) { text[length++] = '\n'; }
        if (program->names[i]) { memcpy(text + length, program->names[i], strlen(program->names[i])); length += strlen(program->names[i]); }
    }
    chi_string *names = chi_string_new(text, (int64_t)length);
    free(text);
    return names;
}

/* ---- Searching ---- */

static int is_word(int64_t c) { return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_'; }

static int holds(uint32_t kind, int64_t previous, int64_t next)
{
    switch (kind)
    {
        case at_text_start: return previous < 0;
        case at_text_end: return next < 0;
        case at_line_start: return previous < 0 || previous == '\n';
        case at_line_end: return next < 0 || next == '\n';
        case at_word_boundary: return is_word(previous) != is_word(next);
        default: return is_word(previous) == is_word(next);
    }
}

static int in_ranges(const char_class *set, uint32_t code)
{
    for (int i = 0; i < set->count; i++) { if (code >= set->ranges[i].first && code <= set->ranges[i].last) { return 1; } }
    return 0;
}

static int in_class(const char_class *set, uint32_t code, int fold)
{
    int inside = in_ranges(set, code);
    if (!inside && fold)
    {
        inside = in_ranges(set, chi_simple_case(code, 0)) || in_ranges(set, chi_simple_case(code, 1)) || in_ranges(set, fold_case(code));
    }
    return inside != set->negated;
}

/* Follows jumps, splits, saves and assertions from `pc` to the steps that read a character, and
   adds those to the list in priority order. `caps` is restored before this returns. */
static void add_thread(machine *m, thread_list *list, int pc, int64_t *caps, int64_t position, int64_t byte, int64_t previous, int64_t next,
    int64_t generation)
{
    int top = 0;
    m->stack[top++] = (pending){ pc, -1, 0, 0 };
    while (top > 0)
    {
        pending item = m->stack[--top];
        if (item.slot >= 0)
        {
            caps[item.slot] = item.old;
            caps[m->slots + item.slot] = item.old_byte;
            continue;
        }
        pc = item.pc;
        if (m->marks[pc] == generation) { continue; }
        m->marks[pc] = generation;
        const instruction *step = &m->program->code[pc];
        switch (step->op)
        {
            case op_jump: m->stack[top++] = (pending){ step->x, -1, 0, 0 }; break;
            case op_split:
                m->stack[top++] = (pending){ step->y, -1, 0, 0 };
                m->stack[top++] = (pending){ step->x, -1, 0, 0 };
                break;
            case op_save:
                m->stack[top++] = (pending){ 0, (int)step->value, caps[step->value], caps[m->slots + step->value] };
                caps[step->value] = position;
                caps[m->slots + step->value] = byte;
                m->stack[top++] = (pending){ pc + 1, -1, 0, 0 };
                break;
            case op_assert:
                if (holds(step->value, previous, next)) { m->stack[top++] = (pending){ pc + 1, -1, 0, 0 }; }
                break;
            default:
                list->pcs[list->count] = pc;
                memcpy(list->caps + (size_t)list->count * (size_t)m->slots * 2, caps, sizeof(int64_t) * (size_t)m->slots * 2);
                list->count++;
        }
    }
}

/* The leftmost match that starts at or after `index` (at `byte`, after the character
   `previous`), preferring earlier alternatives and greedy repeats as Perl does. With `whole`,
   only a match from `index` to the end counts, and with an `end` that isn't -1, only one from
   `index` that's known to end there. */
static int search(machine *m, const unsigned char *text, int64_t length, int64_t byte, int64_t index, int64_t previous, int whole, int64_t end, int64_t *found)
{
    const regex_program *program = m->program;
    thread_list *current = &m->lists[0], *following = &m->lists[1];
    current->count = 0;
    int matched = 0, first = 1;
    int64_t generation = ++m->generation;
    for (;;)
    {
        int64_t after = byte;
        int64_t code = byte < length ? (int64_t)decode_at(text, length, &after) : -1;
        int64_t next = -1;
        if (code >= 0 && after < length)
        {
            int64_t ahead = after;
            next = decode_at(text, length, &ahead);
        }
        int is_fixed = whole || end >= 0;
        if (!matched && (first || !is_fixed))
        {
            for (int i = 0; i < m->slots * 2; i++) { m->scratch[i] = -1; }
            add_thread(m, current, 0, m->scratch, index, byte, previous, code, generation);
        }
        first = 0;
        /* No thread left: done, unless a later position can still start a match. */
        if (current->count == 0 && (matched || is_fixed)) { break; }
        int64_t next_generation = ++m->generation;
        following->count = 0;
        for (int i = 0; i < current->count; i++)
        {
            int pc = current->pcs[i];
            int64_t *caps = current->caps + (size_t)i * (size_t)m->slots * 2;
            const instruction *step = &program->code[pc];
            int advance = 0;
            if (step->op == op_match)
            {
                if (whole && code >= 0) { continue; }
                memcpy(found, caps, sizeof(int64_t) * (size_t)m->slots * 2);
                matched = 1;
                break; /* Threads after this one have lower priority. */
            }
            if (code >= 0 && byte != end)
            {
                switch (step->op)
                {
                    case op_char: advance = step->fold ? fold_case((uint32_t)code) == step->value : (uint32_t)code == step->value; break;
                    case op_any: advance = 1; break;
                    case op_any_but_newline: advance = code != '\n'; break;
                    case op_class: advance = in_class(&program->classes[step->x], (uint32_t)code, step->fold); break;
                    default: break;
                }
            }
            if (advance) { add_thread(m, following, pc + 1, caps, index + 1, after, code, next, next_generation); }
        }
        thread_list *swap = current;
        current = following;
        following = swap;
        generation = next_generation;
        if (code < 0 || byte == end) { break; }
        previous = code;
        byte = after;
        index++;
    }
    return matched;
}

static void *room(size_t count, size_t size)
{
    void *memory = calloc(count, size);
    if (!memory) { chi_trap("out of memory", 13); }
    return memory;
}

static machine *machine_of(regex_program *program)
{
    if (program->matcher) { return program->matcher; }
    machine *m = room(1, sizeof *m);
    m->program = program;
    m->slots = program->groups * 2;
    size_t steps = (size_t)program->length, marks = (size_t)m->slots * 2;
    m->marks = room(steps, sizeof *m->marks);
    m->stack = room(2 * steps + 2, sizeof *m->stack);
    m->scratch = room(marks, sizeof *m->scratch);
    m->found = room(marks, sizeof *m->found);
    for (int i = 0; i < 2; i++)
    {
        m->lists[i].pcs = room(steps, sizeof *m->lists[i].pcs);
        m->lists[i].caps = room(steps * marks, sizeof *m->lists[i].caps);
    }
    return program->matcher = m;
}

/* The automaton, or NULL when the program has to do without. */
static automaton *finder_of(regex_program *program)
{
    if (!program->finder && program->length <= max_finder) { program->finder = chi_automaton_new(program); }
    return program->finder;
}

/* A position in a text, in characters and bytes. Moving it on counts only what's in between. */
typedef struct { const chi_string *text; int64_t index, byte; } cursor;

static void move_to_byte(cursor *c, int64_t byte)
{
    c->index += c->text->byte_length == c->text->char_length ? byte - c->byte : chi_text_count(c->text->bytes + c->byte, byte - c->byte);
    c->byte = byte;
}

static void move_to_index(cursor *c, int64_t index)
{
    if (c->text->byte_length == c->text->char_length) { c->byte += index - c->index; c->index = index; return; }
    while (c->index < index) { (void)decode_at((const unsigned char *)c->text->bytes, c->text->byte_length, &c->byte); c->index++; }
}

/* The character before a position, or -1 at the start. */
static int64_t before(const cursor *c)
{
    if (c->byte == 0) { return -1; }
    int64_t at = c->byte - 1;
    while (at > 0 && ((unsigned char)c->text->bytes[at] & 0xC0) == 0x80) { at--; }
    return decode_at((const unsigned char *)c->text->bytes, c->text->byte_length, &at);
}

/* Matches from character `start` on, at most `limit` of them (0 for all), as a flat list: for
   each match, the start and end of the whole match and of each group in characters, then the
   same in bytes; -1 for a group that didn't take part. Like Go, an empty match right where the
   previous one ended is skipped. */
chi_list *chi_regex_search(int64_t handle, chi_string *text, int64_t start, int64_t limit, int32_t whole)
{
    regex_program *program = (regex_program *)(intptr_t)handle;
    chi_list *result = chi_list_new(8, NULL, NULL);
    if (start < 0 || start > text->char_length) { return result; }
    const unsigned char *bytes = (const unsigned char *)text->bytes;
    int64_t length = text->byte_length, last_end = -1, count = 0, width = program->groups * 4;
    automaton *finder = finder_of(program);
    cursor at = { text, 0, 0 };
    move_to_index(&at, start);
    int64_t own[4], *found = own;
    while (limit <= 0 || count < limit)
    {
        int64_t first = -1, end = -1;
        int answer = -1;
        if (finder) { answer = whole ? chi_automaton_covers(finder, bytes, length) : chi_automaton_find(finder, bytes, length, at.byte, 0, &first, &end); }
        if (answer == 0) { break; }
        if (answer < 0)
        {
            machine *m = machine_of(program);
            if (!search(m, bytes, length, at.byte, at.index, before(&at), whole, -1, m->found)) { break; }
            found = m->found;
            finder = NULL;
            first = found[width / 2];
            end = found[width / 2 + 1];
        }
        else if (whole) { first = 0; end = length; }
        if (first == end && first == last_end)
        {
            if (at.index >= text->char_length) { break; }
            move_to_byte(&at, first);
            if (at.index >= text->char_length) { break; }
            move_to_index(&at, at.index + 1);
            continue;
        }
        if (answer > 0)
        {
            move_to_byte(&at, first);
            if (program->groups > 1)
            {
                machine *m = machine_of(program);
                found = m->found;
                if (!search(m, bytes, length, first, at.index, before(&at), whole, end, found)) { chi_trap("a pattern matched in two ways", 29); }
            }
            else
            {
                own[0] = at.index;
                own[2] = first;
                move_to_byte(&at, end);
                own[1] = at.index;
                own[3] = end;
                found = own;
            }
        }
        chi_list_reserve(result, result->length + width > result->capacity ? 2 * result->length + width : result->length + width);
        memcpy(result->elements + result->length * 8, found, sizeof(int64_t) * (size_t)width);
        result->length += width;
        count++;
        last_end = end;
        if (whole) { break; }
        /* On from the end, or after an empty match, from the next character. */
        at.index = found[1];
        at.byte = end;
        if (end == first)
        {
            if (at.index >= text->char_length) { break; }
            move_to_index(&at, at.index + 1);
        }
    }
    return result;
}

/* Whether there's a match anywhere. */
int32_t chi_regex_test(int64_t handle, chi_string *text)
{
    regex_program *program = (regex_program *)(intptr_t)handle;
    automaton *finder = finder_of(program);
    const unsigned char *bytes = (const unsigned char *)text->bytes;
    int64_t start, end;
    int answer = finder ? chi_automaton_find(finder, bytes, text->byte_length, 0, 1, &start, &end) : -1;
    if (answer >= 0) { return answer; }
    machine *m = machine_of(program);
    return search(m, bytes, text->byte_length, 0, 0, -1, 0, -1, m->found);
}

/* The text between two byte positions from chi_regex_search; -1 for the end. */
chi_string *chi_regex_piece(chi_string *text, int64_t from, int64_t to)
{
    if (to < 0) { to = text->byte_length; }
    if (from < 0 || from > to || to > text->byte_length) { chi_trap("regex piece out of range", 24); }
    return chi_string_new(text->bytes + from, to - from);
}
