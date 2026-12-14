/* What programs that chi links with a Windows target kit (chi build --target) need from outside
   the runtime, in place of the static part of Microsoft's C runtime: the entry point, the thread-
   local storage directory, the stack probe and _fltused. The C library itself is ucrtbase.dll,
   which comes with Windows 10 and later. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>

int main(int argc, char **argv);

/* main reads the program's arguments from GetCommandLineW. As Microsoft's own startup code does,
   printf is told to round to the nearest digit correctly ("%.1f" of 1.25 is 1.2), not the way
   older C libraries did. exit flushes output and runs the C library's exit handlers. */
void mainCRTStartup(void)
{
    *__local_stdio_printf_options() |= _CRT_INTERNAL_PRINTF_STANDARD_ROUNDING;
    exit(main(0, NULL));
}

/* Marks that the program uses floating point; LLVM refers to it. */
int _fltused = 0x9875;

/* Thread-local storage (__declspec(thread)): Windows copies the template between _tls_start and
   _tls_end, the variables' .tls$ sections, for every thread. The linker orders .tls before .tls$
   before .tls$ZZZ and points the program's TLS directory at _tls_used. */
ULONG _tls_index = 0;
#pragma section(".tls", read, write)
#pragma section(".tls$ZZZ", read, write)
#pragma section(".CRT$XLA", read)
#pragma section(".CRT$XLZ", read)
__declspec(allocate(".tls")) char _tls_start = 0;
__declspec(allocate(".tls$ZZZ")) char _tls_end = 0;
__declspec(allocate(".CRT$XLA")) const PIMAGE_TLS_CALLBACK __xl_a = 0;
__declspec(allocate(".CRT$XLZ")) const PIMAGE_TLS_CALLBACK __xl_z = 0;
const IMAGE_TLS_DIRECTORY _tls_used = {
    (ULONG_PTR)&_tls_start, (ULONG_PTR)&_tls_end, (ULONG_PTR)&_tls_index, (ULONG_PTR)(&__xl_a + 1), 0, { 0 }
};

/* The stack probe LLVM calls before a function with a frame larger than a page: it touches every
   page of the new frame in order, so Windows's guard page grows the stack. It changes no
   registers but the scratch ones and leaves the stack pointer to the caller. */
#if defined(_M_X64)
/* The frame's size is in rax. */
__asm__(
    ".text\n"
    ".globl __chkstk\n"
    "__chkstk:\n"
    "    push %rcx\n"
    "    push %rax\n"
    "    cmp $0x1000, %rax\n"
    "    lea 24(%rsp), %rcx\n"
    "    jb 2f\n"
    "1:\n"
    "    sub $0x1000, %rcx\n"
    "    test %rcx, (%rcx)\n"
    "    sub $0x1000, %rax\n"
    "    cmp $0x1000, %rax\n"
    "    ja 1b\n"
    "2:\n"
    "    sub %rax, %rcx\n"
    "    test %rcx, (%rcx)\n"
    "    pop %rax\n"
    "    pop %rcx\n"
    "    ret\n");
#elif defined(_M_ARM64)
/* The frame's size, in units of 16 bytes, is in x15. */
__asm__(
    ".text\n"
    ".globl __chkstk\n"
    "__chkstk:\n"
    "    lsl x16, x15, #4\n"
    "    mov x17, sp\n"
    "1:\n"
    "    sub x17, x17, #0x1000\n"
    "    subs x16, x16, #0x1000\n"
    "    ldr xzr, [x17]\n"
    "    b.gt 1b\n"
    "    ret\n");
#else
#error "unsupported architecture"
#endif
