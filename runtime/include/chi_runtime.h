#ifndef CHI_RUNTIME_H
#define CHI_RUNTIME_H

#include <stdint.h>

typedef void (*chi_value_fn)(void *);
typedef struct chi_header
{
    int64_t references;
    chi_value_fn destroy;
} chi_header;

typedef struct chi_string
{
    chi_header header;
    int64_t byte_length;
    int64_t char_length;
    char bytes[];
} chi_string;

typedef struct chi_list
{
    chi_header header;
    int64_t length;
    int64_t capacity;
    int64_t element_size;
    chi_value_fn retain_element;
    chi_value_fn release_element;
    unsigned char *elements;
} chi_list;

void chi_runtime_init(void);
void chi_print_text(const char *text, int64_t length, int32_t to_stderr);
void chi_print_int(int64_t value, int32_t to_stderr);
void chi_print_bool(int32_t value, int32_t to_stderr);
_Noreturn void chi_trap(const char *message, int64_t length);

void *chi_alloc(int64_t size, chi_value_fn destroy);
void *chi_data(void *object);
void chi_retain(void *object);
void chi_release(void *object);
/* Returns -1 unless the runtime was built with lifetime test instrumentation. */
int64_t chi_live_objects(void);
chi_string *chi_string_new(const char *bytes, int64_t length);
chi_string *chi_string_concat(chi_string *left, chi_string *right);
chi_string *chi_string_quote(chi_string *text);
chi_string *chi_int_string(int64_t value);
chi_string *chi_uint_string(uint64_t value);
chi_string *chi_float_string(double value, int32_t bits);
chi_string *chi_float_format(double value, int64_t decimals);
chi_string *chi_char_string(uint32_t value);
chi_string *chi_bool_string(int32_t value);
int32_t chi_string_compare(chi_string *left, chi_string *right);
int64_t chi_string_length(chi_string *text, int32_t bytes);
int32_t chi_string_contains(chi_string *text, chi_string *part, int32_t mode);
int64_t chi_string_index(chi_string *text, chi_string *part);
chi_string *chi_string_slice(chi_string *text, int64_t from, int64_t to);
chi_string *chi_string_trim(chi_string *text, int32_t mode);
chi_string *chi_string_case(chi_string *text, int32_t upper);
chi_string *chi_string_repeat(chi_string *text, int64_t count);
chi_string *chi_string_replace(chi_string *text, chi_string *old, chi_string *replacement);
chi_list *chi_string_split(chi_string *text, chi_string *separator);
chi_list *chi_string_chars(chi_string *text, int32_t bytes);
int32_t chi_int_parse(chi_string *text, int64_t *result);
int32_t chi_float_parse(chi_string *text, double *result);
void chi_print_string(chi_string *text, int32_t to_stderr);
_Noreturn void chi_trap_string(chi_string *text);

chi_list *chi_list_new(int64_t size, chi_value_fn retain, chi_value_fn release);
int64_t chi_list_length(chi_list *list);
void *chi_list_at(chi_list *list, int64_t index);
void chi_list_unique(chi_list **list);
void chi_list_push(chi_list **list, void *element);
void chi_list_insert(chi_list **list, int64_t index, void *element);
void chi_list_remove(chi_list **list, int64_t index, void *result);
void chi_list_clear(chi_list **list);
void chi_list_set(chi_list **list, int64_t index, void *element);
chi_list *chi_list_slice(chi_list *list, int64_t from, int64_t to);
void chi_string_value_retain(void *value);
void chi_string_value_release(void *value);
void chi_runtime_set_args(int64_t argc, char **argv);
chi_list *chi_args(void);

void *chi_error_new(int64_t type, void *payload, chi_string *message);
int64_t chi_error_type(void *error);
void *chi_error_payload(void *error);
chi_string *chi_error_message(void *error);
void chi_error_frame(void *error, chi_string *file, int64_t line, int64_t column, chi_string *function, int32_t thrown);
void chi_error_print(void *error, int32_t debug);

#endif
