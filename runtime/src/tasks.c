#if defined(__linux__)
#define _GNU_SOURCE /* syscall, sched_getaffinity */
#elif defined(__APPLE__)
#define _DARWIN_C_SOURCE /* _SC_NPROCESSORS_ONLN */
#elif !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#include "chi_runtime.h"

/* std.time's clock, in nanoseconds (stdlib.c). A sleep checks it, since some hosts end one early: Node's
   timers, which WebAssembly programs sleep with, by up to a millisecond. */
int64_t chi_time_monotonic(void);
static int64_t wake_time(int64_t milliseconds)
{
    int64_t now = chi_time_monotonic();
    return milliseconds > (INT64_MAX - now) / 1000000 ? INT64_MAX : now + milliseconds * 1000000;
}
/* How many milliseconds are left until then, rounded up. */
static int64_t time_left(int64_t wake)
{
    int64_t left = wake - chi_time_monotonic();
    return left <= 0 ? 0 : left / 1000000 + (left % 1000000 != 0);
}

#include <stdlib.h>
#include <string.h>

#ifdef __wasi__
#include <errno.h>
#include <time.h>

/* Tasks (17.7) in WebAssembly, where WASI 0.1 gives a program one thread. A spawned task waits in a
   queue until a task has to wait for something (`await`, a channel, the end of its scope); then
   queued tasks run, in the order they were spawned, on the waiting task's stack, until what it
   waits for is done. Programs whose tasks wait for tasks spawned before them, or for values other
   tasks put in channels, run as they do elsewhere. A wait that no queued task can end, such as one
   for a task suspended further down the stack, is a deadlock, which traps. */
typedef struct chi_task chi_task;
struct chi_task
{
    chi_header header;
    chi_task *next;
    void (*entry)(chi_task *);
    void *arguments;
    void *error;
    unsigned char *result;
    chi_value_fn release_result;
    int32_t started;
    int32_t done;
    int32_t observed;
    chi_task **children;
    int64_t child_count, child_capacity, scope;
};

typedef struct chi_task_lock
{
    chi_task *owner;
    int64_t depth;
} chi_task_lock;

static chi_task main_task;
static chi_task *current = &main_task;
static chi_task *queue_head, *queue_tail;
static chi_task_lock global_lock;

static void destroy_task(void *object)
{
    chi_task *task = object;
    if (task->result && !task->error && task->release_result) { task->release_result(task->result); }
    chi_release(task->error);
    chi_release(task->arguments);
    if (chi_leak_tracing_active) { return; }
    free(task->result);
    free(task->children);
}

/* A task that has finished lets go of what it was given, such as a connection, though the task itself may be kept. */
static void forget_arguments(chi_task *task)
{
    void *arguments = task->arguments;
    task->arguments = NULL;
    chi_release(arguments);
}

/* A function keeps the tasks it spawned until it returns, but one that goes on spawning them, as a server does, doesn't
   need those that are done, unless they failed and nobody knows yet. */
static void forget_finished(chi_task *parent)
{
    int64_t kept = parent->scope;
    for (int64_t i = parent->scope; i < parent->child_count; i++)
    {
        chi_task *child = parent->children[i];
        if (child->done && (!child->error || child->observed)) { continue; }
        parent->children[i] = parent->children[kept];
        parent->children[kept++] = child;
    }
    /* Releasing a task's result can run a destructor, which can spawn tasks of its own after these. */
    while (parent->child_count > kept) { chi_release(parent->children[--parent->child_count]); }
}

static void add_child(chi_task *parent, chi_task *child)
{
    if (parent->child_count == parent->child_capacity)
    {
        forget_finished(parent);
        if (parent->child_count >= parent->child_capacity / 2)
        {
            int64_t capacity = parent->child_capacity < 8 ? 8 : parent->child_capacity * 2;
            chi_task **children = realloc(parent->children, (size_t)capacity * sizeof(chi_task *));
            if (!children) { chi_trap("out of memory", 13); }
            parent->children = children;
            parent->child_capacity = capacity;
        }
    }
    chi_retain(child);
    parent->children[parent->child_count++] = child;
}

/* The functions of a task that spawn share its list of children. A function's own start where the list ended when it was
   entered; what it gets for that also says where those of the function around it start. */
static int64_t enter_scope(chi_task *me)
{
    int64_t marker = me->scope << 32 | me->child_count;
    me->scope = me->child_count;
    return marker;
}

static void deadlock(void)
{
    static const char message[] = "deadlock: every task is waiting for another one (in WebAssembly, tasks wait on one stack)";
    chi_trap(message, (int64_t)sizeof message - 1);
}

/* Runs the next queued task to its end on this stack; 0 when none is queued. */
static int run_next(void)
{
    chi_task *task = queue_head;
    if (!task) { return 0; }
    queue_head = task->next;
    if (!queue_head) { queue_tail = NULL; }
    task->next = NULL;
    task->started = 1;
    chi_task *outer = current;
    current = task;
    task->entry(task);
    forget_arguments(task);
    current = outer;
    task->done = 1;
    return 1;
}

void *chi_task_spawn(void (*entry)(void *), void *arguments, int64_t result_size, chi_value_fn release_result)
{
    chi_task *task = chi_alloc((int64_t)(sizeof(chi_task) - sizeof(chi_header)), destroy_task);
    task->entry = (void (*)(chi_task *))entry;
    task->arguments = arguments;
    task->release_result = release_result;
    if (result_size > 0)
    {
        task->result = calloc(1, (size_t)result_size);
        if (!task->result) { chi_trap("out of memory", 13); }
    }
    chi_task *parent = current;
    add_child(parent, task);
    if (queue_tail) { queue_tail->next = task; } else { queue_head = task; }
    queue_tail = task;
    return task;
}

void *chi_task_arguments(void *task) { return ((chi_task *)task)->arguments; }
void *chi_task_result(void *task) { return ((chi_task *)task)->result; }
void chi_task_fail(void *task, void *error) { ((chi_task *)task)->error = error; }

void chi_task_await(void *object)
{
    chi_task *task = object;
    while (!task->done)
    {
        /* A started task that isn't done is further down this stack, waiting for this one. */
        if (task->started || !run_next()) { deadlock(); }
    }
}

void *chi_task_error(void *object)
{
    chi_task *task = object;
    task->observed = 1;
    if (task->error) { chi_retain(task->error); }
    return task->error;
}

int64_t chi_scope_enter(void) { return enter_scope(current); }

void *chi_scope_exit(int64_t marker)
{
    chi_task *me = current;
    void *failure = NULL;
    int64_t first = me->scope;
    for (int64_t i = first; i < me->child_count; i++)
    {
        chi_task *child = me->children[i];
        chi_task_await(child);
        if (child->error && !child->observed && !failure) { failure = child->error; chi_retain(failure); }
    }
    for (int64_t i = first; i < me->child_count; i++) { chi_release(me->children[i]); }
    me->child_count = first;
    me->scope = marker >> 32;
    return failure;
}

/* A lock another task holds stays held: that task is further down this stack. */
static void lock_acquire(chi_task_lock *lock)
{
    if (lock->owner == current) { lock->depth++; return; }
    if (lock->owner) { deadlock(); }
    lock->owner = current;
    lock->depth = 1;
}
static void lock_release(chi_task_lock *lock)
{
    if (--lock->depth == 0) { lock->owner = NULL; }
}

void chi_global_lock(void) { lock_acquire(&global_lock); }
void chi_global_unlock(void) { lock_release(&global_lock); }

static chi_task_lock *lock_of(void *object)
{
    chi_object_extra *extra = chi_object_extra_of(object);
    if (!extra->lock)
    {
        extra->lock = calloc(1, sizeof(chi_task_lock));
        if (!extra->lock) { chi_trap("out of memory", 13); }
    }
    return extra->lock;
}
void chi_object_lock(void *object) { lock_acquire(lock_of(object)); }
void chi_object_unlock(void *object) { lock_release(lock_of(object)); }

/* Another queued task runs, which may change the object, or may not: the caller looks again and waits again. When none
   is queued, nothing could end the wait. */
void chi_object_wait(void *object)
{
    chi_task_lock *lock = lock_of(object);
    chi_task_lock held = *lock;
    lock->owner = NULL;
    lock->depth = 0;
    if (!run_next()) { deadlock(); }
    *lock = held;
}
void chi_object_wake(void *object, int32_t all) { (void)object; (void)all; }

/* No other thread can run meanwhile, so waiting only flushes output first. */
void chi_blocking_begin(void) { chi_flush_output(); }
void chi_blocking_end(void) { }

void chi_time_sleep(int64_t milliseconds)
{
    chi_flush_output();
    int64_t wake = wake_time(milliseconds);
    while (milliseconds > 0)
    {
        struct timespec delay = { (time_t)(milliseconds / 1000), (long)(milliseconds % 1000) * 1000000L };
        while (nanosleep(&delay, &delay) != 0 && errno == EINTR) { }
        milliseconds = time_left(wake);
    }
}
#else

/* Tasks (17.7). Each task runs on an operating-system thread with a large reserved stack, but only
   the task holding the scheduler's baton executes Chimera code. A task gives the baton away only
   when it waits (await, a lock, sleep or blocking I/O), so programs behave exactly as on a single
   thread, values need no atomic reference counts, and each statement is one step.

   A task gets a thread when its turn comes, not when it's spawned. One that runs to its end without
   waiting leaves the thread to the next, so a few threads run any number of them. One that waits
   keeps its thread, with all that's on its stack. A task that awaits one that hasn't started runs it
   itself, on top of its own stack: it can't go on before the other is done anyway.

   What tasks and locks hold is therefore safe in the hands of the task that has the baton. Only the
   scheduler's own few variables are also used by tasks that come back from outside and want it. */

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
typedef SRWLOCK chi_mutex;
typedef CONDITION_VARIABLE chi_condition;
static void mutex_lock(chi_mutex *mutex) { AcquireSRWLockExclusive(mutex); }
static void mutex_unlock(chi_mutex *mutex) { ReleaseSRWLockExclusive(mutex); }
static void condition_init(chi_condition *condition) { InitializeConditionVariable(condition); }
static void condition_wait(chi_condition *condition, chi_mutex *mutex) { (void)SleepConditionVariableSRW(condition, mutex, INFINITE, 0); }
static void condition_signal(chi_condition *condition) { WakeConditionVariable(condition); }
static void condition_destroy(chi_condition *condition) { (void)condition; }
static void sleep_milliseconds(int64_t milliseconds) { Sleep(milliseconds > 0xFFFFFFF0LL ? 0xFFFFFFF0UL : (DWORD)milliseconds); }
static int has_processors(void) { SYSTEM_INFO system; GetSystemInfo(&system); return system.dwNumberOfProcessors > 1; }
static chi_mutex scheduler = SRWLOCK_INIT;
#else
#include <pthread.h>
#include <time.h>
#include <errno.h>
#include <sys/resource.h>
#include <unistd.h>
typedef pthread_mutex_t chi_mutex;
static void mutex_lock(chi_mutex *mutex) { (void)pthread_mutex_lock(mutex); }
static void mutex_unlock(chi_mutex *mutex) { (void)pthread_mutex_unlock(mutex); }
#ifdef __linux__
#include <sched.h>
#include <sys/syscall.h>
static int has_processors(void) { cpu_set_t allowed; return sched_getaffinity(0, sizeof allowed, &allowed) != 0 || CPU_COUNT(&allowed) > 1; }
#else
typedef pthread_cond_t chi_condition;
static void condition_init(chi_condition *condition) { (void)pthread_cond_init(condition, NULL); }
static void condition_wait(chi_condition *condition, chi_mutex *mutex) { (void)pthread_cond_wait(condition, mutex); }
static void condition_signal(chi_condition *condition) { (void)pthread_cond_signal(condition); }
static void condition_destroy(chi_condition *condition) { (void)pthread_cond_destroy(condition); }
static int has_processors(void) { return sysconf(_SC_NPROCESSORS_ONLN) > 1; }
#endif
static void sleep_milliseconds(int64_t milliseconds)
{
    struct timespec delay = { (time_t)(milliseconds / 1000), (long)(milliseconds % 1000) * 1000000L };
    while (nanosleep(&delay, &delay) != 0 && errno == EINTR) { }
}
static chi_mutex scheduler = PTHREAD_MUTEX_INITIALIZER;
#endif

/* A number that one task sets and another one looks at. */
#if defined(_MSC_VER) && !defined(__clang__)
typedef volatile LONG chi_word;
static int32_t word_read(chi_word *word) { return ReadAcquire(word); }
static int32_t word_swap(chi_word *word, int32_t value) { return InterlockedExchange(word, value); }
static void relax(void) { YieldProcessor(); }
#else
typedef int32_t chi_word;
static int32_t word_read(chi_word *word) { return __atomic_load_n(word, __ATOMIC_ACQUIRE); }
static int32_t word_swap(chi_word *word, int32_t value) { return __atomic_exchange_n(word, value, __ATOMIC_ACQ_REL); }
static void relax(void)
{
#if defined(__x86_64__)
    __builtin_ia32_pause();
#elif defined(__aarch64__)
    __asm__ volatile("isb");
#endif
}
#endif

/* What a task or an idle thread waits with. */
typedef struct chi_sleeper
{
    /* Whether it was given the baton: nobody else sets it while the task has it. */
    chi_word turn;
    /* After looking for its turn in vain, it sleeps at once this many times, and then this many. */
    int32_t rests, rest_length;
#ifndef __linux__
    chi_condition wake;
#endif
} chi_sleeper;

typedef struct chi_task chi_task;
struct chi_task
{
    chi_header header;
    chi_task *next, *previous;
    void (*entry)(chi_task *);
    void *arguments;
    void *error;
    unsigned char *result;
    chi_value_fn release_result;
    int32_t started;
    int32_t done;
    int32_t observed;
    chi_sleeper sleeper;
    /* Small results are kept here. */
    int64_t room[2];
    chi_task **waiters;
    int64_t waiter_count, waiter_capacity;
    chi_task **children;
    int64_t child_count, child_capacity, scope;
};

/* Tasks in the order they came. One is in at most one such line, since each waits for one thing. */
typedef struct chi_tasks
{
    chi_task *head, *tail;
} chi_tasks;

typedef struct chi_task_lock
{
    chi_task *owner;
    int64_t depth;
    /* The tasks that want the lock, and those that wait until the object changes (chi_object_wait). */
    chi_tasks wanting, sleeping;
} chi_task_lock;

/* A thread that runs tasks. It's in the line of idle ones while it has none. */
typedef struct chi_worker chi_worker;
struct chi_worker
{
    chi_worker *next;
    chi_task *task;
    chi_sleeper sleeper;
};

/* The scheduler's lock guards these: whether someone has the baton, who wants it, and how many are outside, such as in
   a read. */
static int is_running;
static chi_tasks ready;
static int64_t external_waits;

enum
{
    stack_size = 8 << 20,
    /* With this much of its stack in use, a thread no longer runs one task on top of another. */
    stack_share = 1 << 20,
    /* This many idle threads are kept. */
    idle_limit = 64,
    /* With this many tasks waiting on threads of their own, awaited ones run at once, ahead of older ones, but no more
       than so many in a row. */
    busy_limit = 4,
    ahead_limit = 1000
};

static chi_task main_task;
static int initialized, can_look;
static int64_t blocked_tasks;
static chi_worker *idle;
static int64_t idle_workers, busy_workers;
static int ran_ahead;
static chi_task_lock global_lock;
static chi_thread_local chi_task *current_task;
/* Below this address, too much of the thread's stack is in use for another task on top. 0 until it's known. */
static chi_thread_local uintptr_t stack_mark;

/* A thread that isn't a worker's: the main one, or one that C code made, whose stack could be any size. */
static uintptr_t find_stack_mark(void)
{
    if (!chi_main_stack) { return UINTPTR_MAX; }
    /* The main thread's stack may be smaller than a task may expect. */
#ifdef _WIN32
    ULONG_PTR low, high;
    GetCurrentThreadStackLimits(&low, &high);
    int is_enough = high - low >= stack_size;
#else
    struct rlimit limit;
    int is_enough = getrlimit(RLIMIT_STACK, &limit) == 0 && limit.rlim_cur >= stack_size;
#endif
    return is_enough ? (uintptr_t)chi_main_stack - stack_share : UINTPTR_MAX;
}

static void sleeper_init(chi_sleeper *sleeper)
{
#ifdef __linux__
    (void)sleeper;
#else
    condition_init(&sleeper->wake);
#endif
}
static chi_task *self(void)
{
    if (!current_task) { current_task = &main_task; }
    return current_task;
}
static void ensure_initialized(void)
{
    if (initialized) { return; }
    initialized = 1;
    can_look = has_processors();
    sleeper_init(&main_task.sleeper);
    main_task.started = 1;
    is_running = 1;
}
static void push(chi_tasks *line, chi_task *task)
{
    task->next = NULL;
    task->previous = line->tail;
    if (line->tail) { line->tail->next = task; } else { line->head = task; }
    line->tail = task;
}
static void take_out(chi_tasks *line, chi_task *task)
{
    if (task->previous) { task->previous->next = task->next; } else { line->head = task->next; }
    if (task->next) { task->next->previous = task->previous; } else { line->tail = task->previous; }
    task->next = task->previous = NULL;
}
static chi_task *pop(chi_tasks *line)
{
    chi_task *task = line->head;
    if (task) { take_out(line, task); }
    return task;
}
static void make_ready(chi_task *task)
{
    mutex_lock(&scheduler);
    push(&ready, task);
    mutex_unlock(&scheduler);
}

enum { turn_none, turn_given, turn_asleep };

/* Sleeps until the turn is given, or not at all if it is by now. */
#ifdef __linux__
/* Waits while the word has this value (FUTEX_WAIT_PRIVATE), or wakes that many who do (FUTEX_WAKE_PRIVATE). A task may
   come here from a read or a write that failed, whose error stays as it was. */
static void futex(chi_word *word, int operation, int32_t value)
{
    int error = errno;
    (void)syscall(SYS_futex, word, operation, value, NULL, NULL, 0);
    errno = error;
}
static void sleep_until_turn(chi_sleeper *me)
{
    if (word_swap(&me->turn, turn_asleep) == turn_given) { return; }
    while (word_read(&me->turn) != turn_given) { futex(&me->turn, 128, turn_asleep); }
}
#else
static void sleep_until_turn(chi_sleeper *me)
{
    mutex_lock(&scheduler);
    if (word_swap(&me->turn, turn_asleep) != turn_given)
    {
        while (word_read(&me->turn) != turn_given) { condition_wait(&me->wake, &scheduler); }
    }
    mutex_unlock(&scheduler);
}
#endif

/* Gives a sleeping or looking task or thread the baton. The caller has locked the scheduler, and this unlocks it. Whoever
   gets the baton can go on, end and be freed at once. */
static void give_turn(chi_sleeper *next)
{
#ifdef __linux__
    /* Only the address is needed to wake it. If it's something else by now, that looks at its turn and sleeps on. */
    chi_word *turn = &next->turn;
    mutex_unlock(&scheduler);
    if (word_swap(turn, turn_given) == turn_asleep) { futex(turn, 129, 1); }
#else
    /* A sleeping one needs the scheduler's lock to go on, so it's still there. */
    if (word_swap(&next->turn, turn_given) == turn_asleep) { condition_signal(&next->wake); }
    mutex_unlock(&scheduler);
#endif
}

#ifdef _WIN32
static DWORD WINAPI worker_main(LPVOID parameter);
#else
static void *worker_main(void *parameter);
#endif

/* The caller, which has locked the scheduler, stops running: the next ready task gets the baton, and a thread if it
   doesn't have one yet. This unlocks the scheduler. */
static void hand_over(void)
{
    chi_task *next = pop(&ready);
    if (!next)
    {
        is_running = 0;
        int is_deadlock = external_waits == 0 && blocked_tasks > 0;
        mutex_unlock(&scheduler);
        if (is_deadlock) { chi_trap("deadlock: every task is waiting for another one", 47); }
        return;
    }
    if (next->started) { give_turn(&next->sleeper); return; }
    next->started = 1;
    busy_workers++;
    chi_worker *worker = idle;
    if (worker)
    {
        idle = worker->next;
        idle_workers--;
        worker->task = next;
        give_turn(&worker->sleeper);
        return;
    }
    mutex_unlock(&scheduler);
    worker = calloc(1, sizeof *worker);
    if (!worker) { chi_trap("out of memory", 13); }
    worker->task = next;
    sleeper_init(&worker->sleeper);
#ifdef _WIN32
    HANDLE thread = CreateThread(NULL, stack_size, worker_main, worker, STACK_SIZE_PARAM_IS_A_RESERVATION, NULL);
    if (!thread) { chi_trap("could not start a task", 22); }
    CloseHandle(thread);
#else
    pthread_attr_t attributes;
    pthread_t thread;
    (void)pthread_attr_init(&attributes);
    (void)pthread_attr_setstacksize(&attributes, stack_size);
    (void)pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
    int failed = pthread_create(&thread, &attributes, worker_main, worker);
    (void)pthread_attr_destroy(&attributes);
    if (failed) { chi_trap("could not start a task", 22); }
#endif
}

/* Putting a thread to sleep and waking it on another processor takes several microseconds, and dozens in a virtual
   machine, while the answer to a short question is often there sooner. So a task looks for its turn for a moment first.
   One that did so in vain doesn't the next time, then the next three times, and so on, so that long waits stay free. */
static int look_for_turn(chi_sleeper *me)
{
    if (!can_look) { return 0; }
    if (me->rests > 0) { me->rests--; return 0; }
    int64_t end = chi_time_monotonic() + 20000;
    do
    {
        for (int i = 0; i < 16; i++)
        {
            if (word_read(&me->turn) == turn_given) { me->rest_length = 0; return 1; }
            relax();
        }
    } while (chi_time_monotonic() < end);
    me->rest_length = me->rest_length >= 63 ? 63 : me->rest_length * 2 + 1;
    me->rests = me->rest_length;
    return 0;
}
static void wait_for_turn(chi_sleeper *me, int is_soon)
{
    if (!is_soon || !look_for_turn(me)) { sleep_until_turn(me); }
    (void)word_swap(&me->turn, turn_none);
}

/* The caller, which something now holds that wakes it, stops until then. */
static void block(chi_task *me)
{
    blocked_tasks++;
    mutex_lock(&scheduler);
    if (!ready.head)
    {
        /* The whole program may wait now, so output that's in a buffer goes out first. The caller still has the baton, so
           no task runs meanwhile. */
        mutex_unlock(&scheduler);
        chi_flush_output();
        mutex_lock(&scheduler);
    }
    int is_soon = ready.head != NULL;
    hand_over();
    wait_for_turn(&me->sleeper, is_soon);
}
static void unblock(chi_task *task)
{
    blocked_tasks--;
    make_ready(task);
}

static void destroy_task(void *object)
{
    chi_task *task = object;
    if (task->result && !task->error && task->release_result) { task->release_result(task->result); }
    chi_release(task->error);
    chi_release(task->arguments);
    if (chi_leak_tracing_active) { return; }
    if (task->result != (unsigned char *)task->room) { free(task->result); }
    free(task->waiters);
    free(task->children);
#ifndef __linux__
    condition_destroy(&task->sleeper.wake);
#endif
}

/* A task that has finished lets go of what it was given, such as a connection, though the task itself may be kept. */
static void forget_arguments(chi_task *task)
{
    void *arguments = task->arguments;
    task->arguments = NULL;
    chi_release(arguments);
}

/* A function keeps the tasks it spawned until it returns, but one that goes on spawning them, as a server does, doesn't
   need those that are done, unless they failed and nobody knows yet. */
static void forget_finished(chi_task *parent)
{
    int64_t kept = parent->scope;
    for (int64_t i = parent->scope; i < parent->child_count; i++)
    {
        chi_task *child = parent->children[i];
        if (child->done && (!child->error || child->observed)) { continue; }
        parent->children[i] = parent->children[kept];
        parent->children[kept++] = child;
    }
    /* Releasing a task's result can run a destructor, which can spawn tasks of its own after these. */
    while (parent->child_count > kept) { chi_release(parent->children[--parent->child_count]); }
}

static void add_child(chi_task *parent, chi_task *child)
{
    if (parent->child_count == parent->child_capacity)
    {
        forget_finished(parent);
        if (parent->child_count >= parent->child_capacity / 2)
        {
            int64_t capacity = parent->child_capacity < 8 ? 8 : parent->child_capacity * 2;
            chi_task **children = realloc(parent->children, (size_t)capacity * sizeof(chi_task *));
            if (!children) { chi_trap("out of memory", 13); }
            parent->children = children;
            parent->child_capacity = capacity;
        }
    }
    chi_retain(child);
    parent->children[parent->child_count++] = child;
}

/* The functions of a task that spawn share its list of children. A function's own start where the list ended when it was
   entered; what it gets for that also says where those of the function around it start. */
static int64_t enter_scope(chi_task *me)
{
    int64_t marker = me->scope << 32 | me->child_count;
    me->scope = me->child_count;
    return marker;
}

/* Runs a task to its end on this thread, which has the baton then too. */
static void run(chi_task *task)
{
    chi_task *outer = current_task;
    current_task = task;
    task->entry(task);
    forget_arguments(task);
    current_task = outer;
    task->done = 1;
    for (int64_t i = 0; i < task->waiter_count; i++) { unblock(task->waiters[i]); }
    task->waiter_count = 0;
}

/* A worker runs its task, and then the next ones as long as they haven't started. When one that has is next, which
   goes on on a thread of its own, the worker is idle until hand_over gives it a task. */
#ifdef _WIN32
static DWORD WINAPI worker_main(LPVOID parameter)
#else
static void *worker_main(void *parameter)
#endif
{
    chi_worker *me = parameter;
    char here;
    stack_mark = (uintptr_t)&here - stack_share;
    for (;;)
    {
        run(me->task);
        mutex_lock(&scheduler);
        chi_task *next = ready.head;
        if (next && !next->started)
        {
            me->task = pop(&ready);
            me->task->started = 1;
            mutex_unlock(&scheduler);
            continue;
        }
        busy_workers--;
        int is_kept = idle_workers < idle_limit;
        if (is_kept)
        {
            me->next = idle;
            idle = me;
            idle_workers++;
        }
        hand_over();
        if (!is_kept) { break; }
        wait_for_turn(&me->sleeper, next != NULL);
    }
#ifndef __linux__
    condition_destroy(&me->sleeper.wake);
#endif
    free(me);
    return 0;
}

void *chi_task_spawn(void (*entry)(void *), void *arguments, int64_t result_size, chi_value_fn release_result)
{
    ensure_initialized();
    chi_task *task = chi_alloc((int64_t)(sizeof(chi_task) - sizeof(chi_header)), destroy_task);
    task->entry = (void (*)(chi_task *))entry;
    task->arguments = arguments;
    task->release_result = release_result;
    if (result_size > (int64_t)sizeof task->room)
    {
        task->result = calloc(1, (size_t)result_size);
        if (!task->result) { chi_trap("out of memory", 13); }
    }
    else if (result_size > 0) { task->result = (unsigned char *)task->room; }
    sleeper_init(&task->sleeper);
    add_child(self(), task);
    make_ready(task);
    return task;
}

void *chi_task_arguments(void *task) { return ((chi_task *)task)->arguments; }
void *chi_task_result(void *task) { return ((chi_task *)task)->result; }
void chi_task_fail(void *task, void *error) { ((chi_task *)task)->error = error; }

/* Runs an awaited task that hasn't started on this thread, if its turn is next, or if so many tasks wait on threads of
   their own that a tree of tasks that await each other would need too many. */
static int run_awaited(chi_task *me, chi_task *task)
{
    char here;
    if (!stack_mark) { stack_mark = find_stack_mark(); }
    if (task->started || (uintptr_t)&here < stack_mark) { return 0; }
    mutex_lock(&scheduler);
    int is_next = ready.head == task;
    if (!is_next && (busy_workers < busy_limit || ran_ahead >= ahead_limit))
    {
        mutex_unlock(&scheduler);
        ran_ahead = 0;
        return 0;
    }
    take_out(&ready, task);
    mutex_unlock(&scheduler);
    ran_ahead = is_next ? 0 : ran_ahead + 1;
    task->started = 1;
    run(task);
    if (!is_next) { return 1; }
    /* The others that are ready come before this one, as when the task had a thread of its own. */
    mutex_lock(&scheduler);
    if (!ready.head) { mutex_unlock(&scheduler); return 1; }
    push(&ready, me);
    hand_over();
    wait_for_turn(&me->sleeper, 1);
    return 1;
}

void chi_task_await(void *object)
{
    chi_task *task = object;
    if (task->done) { return; }
    chi_task *me = self();
    if (run_awaited(me, task)) { return; }
    if (task->waiter_count == task->waiter_capacity)
    {
        int64_t capacity = task->waiter_capacity < 4 ? 4 : task->waiter_capacity * 2;
        chi_task **waiters = realloc(task->waiters, (size_t)capacity * sizeof(chi_task *));
        if (!waiters) { chi_trap("out of memory", 13); }
        task->waiters = waiters;
        task->waiter_capacity = capacity;
    }
    task->waiters[task->waiter_count++] = me;
    block(me);
}

/* Awaiting a failed task throws its error in the waiting task (17.5). */
void *chi_task_error(void *object)
{
    chi_task *task = object;
    task->observed = 1;
    if (task->error) { chi_retain(task->error); }
    return task->error;
}

int64_t chi_scope_enter(void) { return enter_scope(self()); }

/* A function waits for every task it spawned; an unobserved failure is thrown from it (17.3, 17.5). */
void *chi_scope_exit(int64_t marker)
{
    chi_task *me = self();
    void *failure = NULL;
    int64_t first = me->scope;
    for (int64_t i = first; i < me->child_count; i++)
    {
        chi_task *child = me->children[i];
        chi_task_await(child);
        if (child->error && !child->observed && !failure) { failure = child->error; chi_retain(failure); }
    }
    for (int64_t i = first; i < me->child_count; i++) { chi_release(me->children[i]); }
    me->child_count = first;
    me->scope = marker >> 32;
    return failure;
}

static void lock_take(chi_task_lock *lock, chi_task *me, int64_t depth)
{
    while (lock->owner)
    {
        push(&lock->wanting, me);
        block(me);
    }
    lock->owner = me;
    lock->depth = depth;
}
static void lock_drop(chi_task_lock *lock)
{
    lock->owner = NULL;
    lock->depth = 0;
    for (chi_task *task = pop(&lock->wanting); task; task = pop(&lock->wanting)) { unblock(task); }
}

static void lock_acquire(chi_task_lock *lock)
{
    chi_task *me = self();
    if (lock->owner == me) { lock->depth++; } else { lock_take(lock, me, 1); }
}
static void lock_release(chi_task_lock *lock)
{
    if (--lock->depth == 0) { lock_drop(lock); }
}

/* One re-entrant, task-aware lock guards every protected top-level variable (17.6). */
void chi_global_lock(void) { lock_acquire(&global_lock); }
void chi_global_unlock(void) { lock_release(&global_lock); }

/* A shared class object's lock lives beside its weak cell (14.6). */
static chi_task_lock *lock_of(void *object)
{
    chi_object_extra *extra = chi_object_extra_of(object);
    if (!extra->lock)
    {
        extra->lock = calloc(1, sizeof(chi_task_lock));
        if (!extra->lock) { chi_trap("out of memory", 13); }
    }
    return extra->lock;
}
void chi_object_lock(void *object) { lock_acquire(lock_of(object)); }
void chi_object_unlock(void *object) { lock_release(lock_of(object)); }

/* A method of a shared class waits here for another task to change the object. The object's lock is free meanwhile, and
   the task is in line before it lets go of the lock, so it can't miss the change. Someone else may be faster to use what
   it was woken for, so the caller looks again and may have to wait again. A program without `spawn` takes no locks. */
void chi_object_wait(void *object)
{
    chi_task_lock *lock = lock_of(object);
    chi_task *me = self();
    ensure_initialized();
    int64_t depth = lock->owner == me ? lock->depth : 0;
    push(&lock->sleeping, me);
    if (depth > 0) { lock_drop(lock); }
    block(me);
    if (depth > 0) { lock_take(lock, me, depth); }
}
/* Wakes the task that has waited longest for the object, or all of them. */
void chi_object_wake(void *object, int32_t all)
{
    chi_task_lock *lock = lock_of(object);
    chi_task *task = pop(&lock->sleeping);
    while (task)
    {
        unblock(task);
        task = all ? pop(&lock->sleeping) : NULL;
    }
}

/* Waiting outside the scheduler lets other tasks run (17.7). */
void chi_blocking_begin(void)
{
    /* Output waiting in a buffer goes out before the program waits. */
    chi_flush_output();
    ensure_initialized();
    mutex_lock(&scheduler);
    external_waits++;
    hand_over();
}
void chi_blocking_end(void)
{
    chi_task *me = self();
    mutex_lock(&scheduler);
    external_waits--;
    int is_free = !is_running;
    if (is_free) { is_running = 1; } else { push(&ready, me); }
    mutex_unlock(&scheduler);
    if (!is_free) { wait_for_turn(&me->sleeper, 1); }
}
void chi_time_sleep(int64_t milliseconds)
{
    int64_t wake = wake_time(milliseconds);
    chi_blocking_begin();
    sleep_milliseconds(milliseconds < 0 ? 0 : milliseconds);
    while ((milliseconds = time_left(wake)) > 0) { sleep_milliseconds(milliseconds); }
    chi_blocking_end();
}
#endif
