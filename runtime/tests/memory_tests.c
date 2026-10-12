#include "chi_runtime.h"

#include <stdio.h>
#include <string.h>

#define CHECK(condition) do { if (!(condition)) { (void)fprintf(stderr, "runtime check failed at line %d: %s\n", __LINE__, #condition); return 1; } } while (0)

static int destroyed;
static void destroy_box(void *object) { (void)object; destroyed++; }

int main(void)
{
    chi_runtime_init();
    void *box = chi_alloc(8, destroy_box);
    *(int64_t *)chi_data(box) = 123;
    chi_retain(box);
    chi_release(box);
    CHECK(destroyed == 0);
    CHECK(*(int64_t *)chi_data(box) == 123);
    chi_release(box);
    CHECK(destroyed == 1);

    chi_string *text = chi_string_new("a\0\xf0\x9f\x98\x80", 6);
    CHECK(text->byte_length == 6 && text->char_length == 3);
    chi_string *slice = chi_string_slice(text, 2, 3);
    CHECK(slice->char_length == 1 && slice->byte_length == 4);
    chi_list *strings = chi_list_new((int64_t)sizeof(chi_string *), chi_string_value_retain, chi_string_value_release);
    chi_list_push(&strings, &text);
    chi_release(text);
    chi_list *copy = strings;
    chi_retain(copy);
    chi_list_push(&strings, &slice);
    CHECK(strings != copy);
    CHECK(strings->length == 2 && copy->length == 1);
    CHECK((*(chi_string **)chi_list_at(copy, 0))->char_length == 3);
    chi_string *removed = NULL;
    chi_list_remove(&strings, 0, &removed);
    CHECK(removed->char_length == 3 && strings->length == 1);
    chi_release(removed);
    chi_list_clear(&strings);
    chi_release(strings);
    chi_release(copy);
    chi_release(slice);

    chi_list *empty_values = chi_list_new(0, NULL, NULL);
    chi_list_push(&empty_values, NULL);
    chi_list_push(&empty_values, NULL);
    CHECK(empty_values->length == 2);
    chi_release(empty_values);

    chi_string *upper = chi_string_new("Stra\xc3\x9f" "e", 7);
    chi_string *converted = chi_string_case(upper, 1);
    CHECK(converted->byte_length == 7 && memcmp(converted->bytes, "STRASSE", 7) == 0);
    chi_release(upper); chi_release(converted);
    chi_string *sigma = chi_string_new("\xce\x9f\xce\xa3\xcc\x81", 6);
    converted = chi_string_case(sigma, 0);
    CHECK(converted->byte_length == 6 && memcmp(converted->bytes, "\xce\xbf\xcf\x82\xcc\x81", 6) == 0);
    chi_release(sigma); chi_release(converted);

    chi_string *number = chi_string_new("9223372036854775807", 19);
    int64_t parsed = 0;
    CHECK(chi_int_parse(number, &parsed) && parsed == INT64_MAX);
    chi_release(number);
    number = chi_string_new("9223372036854775808", 19);
    CHECK(!chi_int_parse(number, &parsed));
    chi_release(number);
    CHECK(chi_live_objects() == 0);
    (void)puts("memory, Unicode and copy-on-write OK");
    return 0;
}
