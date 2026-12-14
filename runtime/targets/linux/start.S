/* The entry point of programs that chi links with a Linux target kit (chi build --target).
   Like the crt1.o of a native toolchain, it gives main, the arguments and the top of the stack
   to glibc's __libc_start_main, which runs initializers, calls main and exits. Initializers and
   finalizers come from the program's dynamic section, so none are passed. */
#if defined(__x86_64__)
    .text
    .globl _start
    .type _start, %function
_start:
    xor %ebp, %ebp                       /* the outermost frame */
    mov %rdx, %r9                        /* the dynamic linker's finalizer */
    pop %rsi                             /* argc */
    mov %rsp, %rdx                       /* argv */
    and $-16, %rsp
    push %rax
    push %rsp                            /* the top of the stack */
    xor %r8d, %r8d
    xor %ecx, %ecx
    mov main@GOTPCREL(%rip), %rdi
    call *__libc_start_main@GOTPCREL(%rip)
    hlt
    .size _start, . - _start
#elif defined(__aarch64__)
    .text
    .globl _start
    .type _start, %function
_start:
    mov x29, #0                          /* the outermost frame */
    mov x30, #0
    mov x5, x0                           /* the dynamic linker's finalizer */
    ldr x1, [sp]                         /* argc */
    add x2, sp, #8                       /* argv */
    mov x6, sp                           /* the top of the stack */
    mov x3, #0
    mov x4, #0
    adrp x0, :got:main
    ldr x0, [x0, :got_lo12:main]
    bl __libc_start_main
    brk #1
    .size _start, . - _start
#else
#error "unsupported architecture"
#endif
    .section .note.GNU-stack, "", %progbits
