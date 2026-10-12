#include "chi_runtime.h"

#include <stdio.h>

/* The bootstrap compiler emits this function with the C calling convention. */
extern int64_t chi_main(void);

int main(void)
{
    chi_runtime_init();
    int64_t exit_code = chi_main();
    (void)fflush(NULL);
    return (int)exit_code;
}
