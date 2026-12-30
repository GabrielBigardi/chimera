/* Looking for the places where a match can start (automaton.c), which includes this for each width of the processor's
   vectors. `block` is a vector of `width` bytes; the names of the functions here end in SUFFIX. */

#define JOIN_NAMES(name, suffix) name##suffix
#define JOIN(name, suffix) JOIN_NAMES(name, suffix)
#define NAME(name) JOIN(name, SUFFIX)

typedef uint8_t NAME(block) __attribute__((vector_size(WIDTH)));

TARGET static inline NAME(block) NAME(load_block)(const uint8_t *from)
{
    NAME(block) bytes;
    memcpy(&bytes, from, sizeof bytes);
    return bytes;
}

TARGET static inline NAME(block) NAME(passes)(const uint8_t *from, const byte_test *test)
{
    NAME(block) rest = (NAME(load_block)(from) | test->mask) - test->low;
    return (NAME(block))(rest <= test->span);
}

TARGET static inline NAME(block) NAME(same)(const uint8_t *from, const byte_test *test) { return (NAME(block))(NAME(load_block)(from) == test->low); }

/* Goes on from `at` while whole vectors fit in the text. Returns the first place that passes, or -1 with `*rest` where the
   vectors ended. */
TARGET static int64_t NAME(find_place)(const filter *f, const unsigned char *text, int64_t length, int64_t at, int64_t *rest)
{
    int64_t last = length - f->reach - WIDTH;
    int count = f->count;
    if (count == 1 && f->is_plain)
    {
        const byte_test first = f->needles[0].tests[0], second = f->needles[0].tests[1];
        const unsigned char *one = text + f->needles[0].first, *two = text + f->needles[0].second;
        for (; at + 3 * WIDTH <= last; at += 4 * WIDTH)
        {
            NAME(block) a = NAME(same)(one + at, &first) & NAME(same)(two + at, &second);
            NAME(block) b = NAME(same)(one + at + WIDTH, &first) & NAME(same)(two + at + WIDTH, &second);
            NAME(block) c = NAME(same)(one + at + 2 * WIDTH, &first) & NAME(same)(two + at + 2 * WIDTH, &second);
            NAME(block) d = NAME(same)(one + at + 3 * WIDTH, &first) & NAME(same)(two + at + 3 * WIDTH, &second);
            if (NAME(first_set)(a | b | c | d) < WIDTH) { break; }
        }
        for (; at <= last; at += WIDTH)
        {
            int found = NAME(first_set)(NAME(same)(one + at, &first) & NAME(same)(two + at, &second));
            if (found < WIDTH) { return at + found; }
        }
    }
    else if (f->is_plain)
    {
        for (; at <= last; at += WIDTH)
        {
            NAME(block) all = { 0 };
            for (int i = 0; i < count; i++)
            {
                const needle *n = &f->needles[i];
                all |= NAME(same)(text + at + n->first, &n->tests[0]) & NAME(same)(text + at + n->second, &n->tests[1]);
            }
            int found = NAME(first_set)(all);
            if (found < WIDTH) { return at + found; }
        }
    }
    else
    {
        for (; at <= last; at += WIDTH)
        {
            NAME(block) all = { 0 };
            for (int i = 0; i < count; i++)
            {
                const needle *n = &f->needles[i];
                all |= NAME(passes)(text + at + n->first, &n->tests[0]) & NAME(passes)(text + at + n->second, &n->tests[1]);
            }
            int found = NAME(first_set)(all);
            if (found < WIDTH) { return at + found; }
        }
    }
    *rest = at;
    return -1;
}

#undef NAME
#undef JOIN
#undef JOIN_NAMES
#undef SUFFIX
#undef WIDTH
#undef TARGET
