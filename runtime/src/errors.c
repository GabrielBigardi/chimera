#include "chi_runtime.h"

#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef struct chi_error
{
    chi_header header;
    int64_t type;
    void *payload;
    chi_string *message;
    chi_string *trace;
} chi_error;

static void destroy_error(void *object)
{
    chi_error *error = object;
    chi_release(error->payload);
    chi_release(error->message);
    chi_release(error->trace);
}

void *chi_error_new(int64_t type, void *payload, chi_string *message)
{
    chi_error *error = chi_alloc((int64_t)(sizeof(chi_error) - sizeof(chi_header)), destroy_error);
    error->type = type;
    error->payload = payload;
    error->message = message;
    error->trace = chi_string_new("", 0);
    return error;
}
int64_t chi_error_type(void *object) { return object ? ((chi_error *)object)->type : 0; }
void *chi_error_payload(void *object) { return chi_data(((chi_error *)object)->payload); }
chi_string *chi_error_message(void *object)
{
    chi_string *message = ((chi_error *)object)->message;
    chi_retain(message);
    return message;
}

void chi_error_frame(void *object, chi_string *file, int64_t line, int64_t column, chi_string *function, int32_t thrown)
{
    chi_error *error = object;
    int64_t length = file->byte_length + function->byte_length + 128;
    char *buffer = malloc((size_t)length);
    if (!buffer) { chi_trap("out of memory", 13); }
    int written = snprintf(buffer, (size_t)length, "  %s %s:%" PRId64 ":%" PRId64 " in %s\n",
        thrown ? "thrown at" : "called from", file->bytes, line, column, function->bytes);
    chi_string *frame = chi_string_new(buffer, written);
    chi_string *trace = chi_string_concat(error->trace, frame);
    chi_release(error->trace);
    chi_release(frame);
    error->trace = trace;
    free(buffer);
}

void chi_error_print(void *object, int32_t debug)
{
    chi_error *error = object;
    (void)fputs("error: ", stderr);
    chi_print_string(error->message, 1);
    if (debug && error->trace->byte_length > 0)
    { (void)fwrite(error->trace->bytes, 1, (size_t)error->trace->byte_length, stderr); }
}
