#include "chi_runtime.h"

#include <stdint.h>

int main(void)
{
    chi_runtime_init();
    chi_print_int(INT64_MAX, 0);
    chi_print_int(INT64_MIN, 0);
    chi_print_bool(1, 0);
    chi_print_bool(0, 0);
    chi_print_text("runtime OK", 10, 0);
    return 0;
}
