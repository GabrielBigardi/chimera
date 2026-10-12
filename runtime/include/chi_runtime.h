#ifndef CHI_RUNTIME_H
#define CHI_RUNTIME_H

#include <stdint.h>

void chi_runtime_init(void);
void chi_print_text(const char *text, int64_t length, int32_t to_stderr);
void chi_print_int(int64_t value, int32_t to_stderr);
void chi_print_bool(int32_t value, int32_t to_stderr);
_Noreturn void chi_trap(const char *message, int64_t length);

#endif
