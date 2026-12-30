#ifndef CHI_RUNTIME_H
#define CHI_RUNTIME_H

#include <stddef.h>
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

typedef int64_t (*chi_hash_fn)(void *);
typedef int32_t (*chi_equal_fn)(void *, void *);
/* The compiler emits constant maps with this exact layout (selfhost/src/llvm/constants.chi). */
typedef struct chi_map
{
    chi_header header;
    int64_t length;
    int64_t capacity;
    int64_t key_size;
    int64_t value_size;
    chi_value_fn retain_key;
    chi_value_fn release_key;
    chi_value_fn retain_value;
    chi_value_fn release_value;
    chi_hash_fn hash;
    chi_equal_fn equal;
    unsigned char *keys;
    unsigned char *values;
    int64_t *slots;
    int64_t slot_count;
} chi_map;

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
void *chi_object_adopt(void *memory, size_t size);
size_t chi_object_capacity(void *object);
void *chi_object_resize(void *object, size_t size);
void *chi_object_trim(void *object, size_t size);
int32_t chi_char_upper(int32_t code);
int32_t chi_char_lower(int32_t code);
int32_t chi_char_is_upper(int32_t code);
int32_t chi_char_is_lower(int32_t code);
int32_t chi_char_is_whitespace(int32_t code);
chi_list *chi_range_list(int64_t first, int64_t last, int32_t inclusive);
int64_t chi_range_length(int64_t first, int64_t last, int32_t inclusive);
void chi_list_sort(chi_list *list, chi_list *keys, int32_t (*compare)(const void *, const void *), int32_t descending, int32_t kind);
/* The leak report's functions: what chi_release does with an object instead while the report traces references, and what
   writes the report when the program ends. Null unless chi_leak_start ran, so that release builds don't carry the report. */
extern void (*chi_leak_tracer)(void *object);
extern void (*chi_leak_reporter)(void);
void chi_leak_start(void);
void chi_leak_track(void *object, chi_string *type, chi_string *where);
void chi_leak_untrack(void *object);
void chi_leak_field(chi_string *name);
int32_t chi_leak_tracing(void);
chi_string *chi_string_new(const char *bytes, int64_t length);
chi_string *chi_string_concat(chi_string *left, chi_string *right);
/* One piece of an interpolated string: text (a chi_string pointer), or a number or character
   chi_text_join writes itself, as print does, so it needs no string of its own. */
typedef struct chi_text_piece
{
    int64_t kind;
    int64_t value;
} chi_text_piece;
enum { CHI_PIECE_TEXT = 0, CHI_PIECE_INT = 1, CHI_PIECE_UINT = 2, CHI_PIECE_CHAR = 3 };
/* The pieces joined into one string, allocated once. */
chi_string *chi_text_join(const chi_text_piece *pieces, int64_t count);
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
chi_list *chi_string_list(void);
int64_t chi_string_size(chi_string *text);
uint8_t chi_string_byte(chi_string *text, int64_t index);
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
void chi_list_room(chi_list **place);
void chi_list_reserve(chi_list *list, int64_t count);
void chi_list_append(chi_list **list, chi_list *items);
chi_list *chi_list_concat(chi_list *left, chi_list *right);
void chi_list_insert(chi_list **list, int64_t index, void *element);
void chi_list_remove(chi_list **list, int64_t index, void *result);
void chi_list_clear(chi_list **list);
void chi_list_set(chi_list **list, int64_t index, void *element);
chi_list *chi_list_slice(chi_list *list, int64_t from, int64_t to);
void chi_string_value_retain(void *value);
void chi_string_value_release(void *value);
void chi_runtime_set_args(int64_t argc, char **argv);
/* The name the program was started with (argv[0]), or NULL. */
const char *chi_runtime_program_name(void);
/* A `chi test` program runs the test whose number is its first argument, which this removes from
   the program's arguments; -1 when there's none. */
int64_t chi_test_index(void);
chi_list *chi_args(void);

void *chi_error_new(int64_t type, void *payload, chi_string *message);
int64_t chi_error_type(void *error);
void *chi_error_payload(void *error);
chi_string *chi_error_message(void *error);
void chi_error_frame(void *error, chi_string *file, int64_t line, int64_t column, chi_string *function, int32_t thrown);
void chi_error_print(void *error, int32_t debug);

chi_map *chi_map_new(int64_t key_size, int64_t value_size, chi_value_fn retain_key, chi_value_fn release_key,
    chi_value_fn retain_value, chi_value_fn release_value, chi_hash_fn hash, chi_equal_fn equal);
int64_t chi_map_length(chi_map *map);
void *chi_map_key_at(chi_map *map, int64_t index);
void *chi_map_value_at(chi_map *map, int64_t index);
void chi_map_unique(chi_map **place);
void *chi_map_find(chi_map *map, void *key);
void chi_map_put(chi_map **place, void *key, void *value);
int32_t chi_map_remove(chi_map **place, void *key, void *value);
void chi_map_clear(chi_map **place);
int32_t chi_map_equal(chi_map *left, chi_map *right, chi_equal_fn value_equal);
int64_t chi_hash_int(int64_t value);
int64_t chi_string_hash(chi_string *text);

void *chi_weak_of(void *object);
/* A class object's hidden word points at this record, made the first time the object needs a
   weak reference or a lock (14.5, 14.6), so objects that need neither carry one word for both. */
typedef struct chi_object_extra
{
    void *cell;
    void *lock;
} chi_object_extra;
chi_object_extra *chi_object_extra_of(void *object);
void *chi_weak_load(void *cell);
void chi_weak_clear(void *object);
int32_t chi_format_enter(void *object);
void chi_format_leave(void *object);
chi_string *chi_pointer_string(void *pointer);
char *chi_string_bytes(chi_string *text);
void *chi_list_data(chi_list *list);
chi_string *chi_json_quote(chi_string *text);

#if defined(_MSC_VER) && !defined(__clang__)
#define chi_thread_local __declspec(thread)
#else
#define chi_thread_local _Thread_local
#endif
/* Where the main thread's stack starts; null on every other thread. */
extern chi_thread_local const char *chi_main_stack;
void *chi_task_spawn(void (*entry)(void *), void *arguments, int64_t result_size, chi_value_fn release_result);
void *chi_task_arguments(void *task);
void *chi_task_result(void *task);
void chi_task_fail(void *task, void *error);
void chi_task_await(void *task);
void *chi_task_error(void *task);
int64_t chi_scope_enter(void);
void *chi_scope_exit(int64_t marker);
void chi_global_lock(void);
void chi_global_unlock(void);
void chi_object_lock(void *object);
void chi_object_unlock(void *object);
void chi_object_wait(void *object);
void chi_object_wake(void *object, int32_t all);
chi_string *chi_int_format(int64_t value, int64_t radix, int32_t is_unsigned);
chi_string *chi_string_pad(chi_string *text, int64_t width, chi_string *fill, int32_t at_start);
chi_list *chi_fs_list(chi_string *path);
int32_t chi_fs_is_directory(chi_string *path);
int64_t chi_fs_create_directory(chi_string *path);
int64_t chi_fs_delete_directory(chi_string *path, int32_t recursive);
int64_t chi_fs_rename(chi_string *path, chi_string *destination);
int64_t chi_fs_copy(chi_string *path, chi_string *destination);
int64_t chi_fs_size(chi_string *path);
int64_t chi_process_run(chi_string *program, chi_list *arguments, chi_string *input, chi_string *directory, chi_list *environment);
chi_string *chi_process_output(void);
chi_string *chi_process_error_output(void);
uint64_t chi_random_entropy(void);
void chi_set_status(int64_t status, const char *message);
enum { chi_text_room = 8 + sizeof(chi_string) };
chi_string *chi_string_of_utf8(const char *bytes, int64_t length);
chi_string *chi_string_adopt(char *memory, int64_t length);
int32_t chi_utf8_valid(const char *bytes, int64_t length);
chi_string *chi_env_current_directory(void);
chi_string *chi_env_os(void);
int64_t chi_time_local_offset(int64_t milliseconds);
int64_t chi_net_connect(chi_string *host, int64_t port, int64_t timeout_ms);
int64_t chi_net_listen(chi_string *host, int64_t port);
int64_t chi_net_local_port(int64_t handle);
int64_t chi_net_accept(int64_t handle);
chi_string *chi_net_peer(int64_t handle);
void chi_net_set_timeout(int64_t handle, int64_t timeout_ms);
chi_list *chi_net_read(int64_t handle, int64_t limit);
chi_string *chi_net_read_line(int64_t handle);
int64_t chi_net_write(int64_t handle, chi_list *bytes);
void chi_net_finish(int64_t handle);
void chi_net_close(int64_t handle);
void chi_net_free(int64_t handle);
int64_t chi_net_udp(chi_string *host, int64_t port);
int64_t chi_net_send_to(int64_t handle, chi_list *bytes, chi_string *host, int64_t port);
chi_list *chi_net_receive_from(int64_t handle, int64_t limit);
chi_string *chi_net_peer_host(int64_t handle);
int64_t chi_net_peer_port(int64_t handle);
int64_t chi_net_connect_tls(chi_string *host, int64_t port, int64_t timeout_ms, int32_t verify);
int64_t chi_net_listen_tls(chi_string *host, int64_t port, chi_string *certificate, chi_string *key);
int64_t chi_sqlite_open(chi_string *path);
int32_t chi_sqlite_enter(int64_t handle);
void chi_sqlite_leave(int64_t handle);
void chi_sqlite_close(int64_t handle);
void chi_sqlite_free(int64_t handle);
int64_t chi_sqlite_execute_script(int64_t handle, chi_string *sql);
int64_t chi_sqlite_prepare(int64_t handle, chi_string *sql);
int64_t chi_sqlite_parameter_count(int64_t statement);
int32_t chi_sqlite_bind_null(int64_t statement, int64_t index);
int32_t chi_sqlite_bind_int(int64_t statement, int64_t index, int64_t value);
int32_t chi_sqlite_bind_float(int64_t statement, int64_t index, double value);
int32_t chi_sqlite_bind_text(int64_t statement, int64_t index, chi_string *value);
int32_t chi_sqlite_bind_blob(int64_t statement, int64_t index, chi_list *value);
int64_t chi_sqlite_step(int64_t statement);
int64_t chi_sqlite_column_count(int64_t statement);
chi_string *chi_sqlite_column_name(int64_t statement, int64_t index);
chi_string *chi_sqlite_column_declared_type(int64_t statement, int64_t index);
int64_t chi_sqlite_column_type(int64_t statement, int64_t index);
int64_t chi_sqlite_column_int(int64_t statement, int64_t index);
double chi_sqlite_column_float(int64_t statement, int64_t index);
chi_string *chi_sqlite_column_text(int64_t statement, int64_t index);
chi_list *chi_sqlite_column_blob(int64_t statement, int64_t index);
void chi_sqlite_finalize(int64_t statement);
int64_t chi_sqlite_changes(int64_t handle);
int64_t chi_sqlite_last_insert_id(int64_t handle);
chi_string *chi_sqlite_version(void);
int64_t chi_csv_open(chi_string *text, int64_t separator);
chi_list *chi_csv_next(int64_t handle);
int64_t chi_csv_state(int64_t handle, int64_t which);
void chi_csv_close(int64_t handle);
chi_list *chi_compress(chi_list *bytes, int64_t format, int64_t level);
chi_list *chi_decompress(chi_list *bytes, int64_t format, int64_t limit);
int64_t chi_child_start(chi_string *program, chi_list *arguments, chi_string *directory, chi_list *environment, int64_t errors);
int64_t chi_child_id(int64_t handle);
int64_t chi_child_write(int64_t handle, chi_list *bytes);
void chi_child_close_input(int64_t handle);
chi_list *chi_child_read(int64_t handle, int64_t stream, int64_t limit);
chi_string *chi_child_read_line(int64_t handle, int64_t stream);
int64_t chi_child_wait(int64_t handle);
int32_t chi_child_running(int64_t handle);
void chi_child_kill(int64_t handle);
void chi_child_free(int64_t handle);
uint32_t chi_simple_case(uint32_t value, int32_t upper);
int64_t chi_next_cased(int64_t *at);
int64_t chi_regex_compile(chi_string *pattern);
void chi_regex_free(int64_t handle);
int64_t chi_regex_groups(int64_t handle);
chi_string *chi_regex_names(int64_t handle);
int32_t chi_regex_test(int64_t handle, chi_string *text);
chi_list *chi_regex_search(int64_t handle, chi_string *text, int64_t start, int64_t limit, int32_t whole);
chi_string *chi_regex_piece(chi_string *text, int64_t from, int64_t to);
chi_string *chi_list_join(chi_list *list, chi_string *separator);
chi_string *chi_string_append(chi_string *left, chi_string *right);
chi_list *chi_hash_digest(int64_t algorithm, chi_list *bytes);
int64_t chi_hash_crc32(chi_list *bytes);
int64_t chi_hash_fnv1a(chi_list *bytes);
chi_string *chi_encode_hex(chi_list *bytes);
chi_list *chi_decode_hex(chi_string *text);
chi_string *chi_encode_base64(chi_list *bytes, int32_t url);
chi_list *chi_decode_base64(chi_string *text);
chi_string *chi_string_new_lossy(const char *bytes, int64_t length);
int64_t chi_text_count(const char *bytes, int64_t length);
int64_t chi_char_count(const char *bytes, int64_t length);
int32_t chi_list_valid_utf8(chi_list *bytes);
chi_string *chi_string_from_list(chi_list *bytes, int32_t lossy);
chi_list *chi_bytes_new(const void *bytes, int64_t length);
chi_list *chi_bytes_adopt(unsigned char *bytes, int64_t length);
chi_list *chi_fs_read_bytes(chi_string *path);
int64_t chi_fs_write_bytes(chi_string *path, chi_list *bytes);
int64_t chi_fs_append_bytes(chi_string *path, chi_list *bytes);
int64_t chi_http_request(chi_string *method, chi_string *url, chi_list *body, chi_string *headers, int64_t timeout_ms);
chi_list *chi_http_body(void);
chi_string *chi_http_headers(void);
int64_t chi_time_monotonic(void);
int64_t chi_time_now(void);
void chi_flush_output(void);
void chi_blocking_begin(void);
void chi_blocking_end(void);
void chi_time_sleep(int64_t milliseconds);

void *chi_json_reader_new(chi_string *text);
void chi_json_reader_free(void *reader);
int32_t chi_json_failed(void *reader);
void chi_json_fail(void *reader, chi_string *message);
chi_string *chi_json_message(void *reader);
int64_t chi_json_position(void *reader);
void chi_json_seek(void *reader, int64_t position);
int64_t chi_json_peek(void *reader);
int32_t chi_json_read_null(void *reader);
int32_t chi_json_read_bool(void *reader);
double chi_json_read_float(void *reader);
int64_t chi_json_read_int(void *reader, int64_t minimum, int64_t maximum, int32_t is_unsigned);
int64_t chi_json_read_char(void *reader);
chi_string *chi_json_read_string(void *reader);
int32_t chi_json_begin_array(void *reader);
int32_t chi_json_begin_object(void *reader);
int32_t chi_json_next_item(void *reader, int64_t index);
chi_string *chi_json_next_key(void *reader, int64_t index);
int64_t chi_json_next_field(void *reader, int64_t index, chi_string *const *names, int64_t count, int64_t expected);
int32_t chi_json_next_member(void *reader, int64_t index);
chi_string *chi_json_member_key(void *reader);
int32_t chi_json_skip(void *reader);
int32_t chi_json_finish(void *reader);
void chi_json_write(void *writer, chi_string *text);
void chi_json_write_int(void *writer, int64_t value, int32_t is_unsigned);
void chi_json_write_float(void *writer, double value, int32_t bits);
void chi_json_write_bool(void *writer, int32_t value);
void chi_json_write_string(void *writer, chi_string *text);
void chi_json_write_char(void *writer, uint32_t value);
chi_string *chi_json_written(void *writer);

#endif
