#ifndef CHI_REGEX_H
#define CHI_REGEX_H

#include <stdint.h>

/* What std.regex's parts share: the program that a pattern compiles to (regex.c), and the automaton that finds where it
   matches (automaton.c). */

enum { op_char, op_any, op_any_but_newline, op_class, op_split, op_jump, op_save, op_assert, op_match };
enum { at_text_start, at_text_end, at_line_start, at_line_end, at_word_boundary, at_not_word_boundary };

typedef struct { uint8_t op, fold; uint32_t value; int32_t x, y; } instruction;
typedef struct { uint32_t first, last; } char_range;
typedef struct { char_range *ranges; int count, capacity, negated; } char_class;

typedef struct automaton automaton;
typedef struct machine machine;

typedef struct
{
    instruction *code;
    int length, capacity;
    char_class *classes;
    int class_count, class_capacity;
    int groups;
    char **names;
    int name_capacity;
    /* Made by the first search that needs them. */
    automaton *finder;
    machine *matcher;
} regex_program;

/* Makes room for `needed` items, keeping what's there. */
void *chi_regex_grow(void *items, int *capacity, int needed, size_t size);

/* A pattern's automaton, or NULL for one that's too large for it. */
automaton *chi_automaton_new(const regex_program *program);
void chi_automaton_free(automaton *finder);

/* The leftmost match that starts at byte `from` or later, as the bytes it starts at and ends before: 1 when there is one,
   0 when there isn't, and -1 when finding out would take the automaton longer than the program does. With `only_whether`,
   `start` and `end` don't matter, and the search ends as soon as the answer is known. */
int chi_automaton_find(automaton *finder, const unsigned char *text, int64_t length, int64_t from, int only_whether, int64_t *start, int64_t *end);

/* Whether a match covers all of the text: 1, 0, or -1 as above. */
int chi_automaton_covers(automaton *finder, const unsigned char *text, int64_t length);

#endif
