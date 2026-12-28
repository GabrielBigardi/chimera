#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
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

/* Tasks (17.7). Each task runs on its own operating-system thread with a large reserved stack,
   but only the task holding the scheduler's baton executes Chimera code. A task gives the baton
   away only when it waits (await, a lock, sleep or blocking I/O), so programs behave exactly as on
   a single thread, values need no atomic reference counts, and each statement is one step. */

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
static chi_mutex scheduler = SRWLOCK_INIT;
#else
#include <pthread.h>
#include <time.h>
#include <errno.h>
typedef pthread_mutex_t chi_mutex;
typedef pthread_cond_t chi_condition;
static void mutex_lock(chi_mutex *mutex) { (void)pthread_mutex_lock(mutex); }
static void mutex_unlock(chi_mutex *mutex) { (void)pthread_mutex_unlock(mutex); }
static void condition_init(chi_condition *condition) { (void)pthread_cond_init(condition, NULL); }
static void condition_wait(chi_condition *condition, chi_mutex *mutex) { (void)pthread_cond_wait(condition, mutex); }
static void condition_signal(chi_condition *condition) { (void)pthread_cond_signal(condition); }
static void condition_destroy(chi_condition *condition) { (void)pthread_cond_destroy(condition); }
static void sleep_milliseconds(int64_t milliseconds)
{
    struct timespec delay = { (time_t)(milliseconds / 1000), (long)(milliseconds % 1000) * 1000000L };
    while (nanosleep(&delay, &delay) != 0 && errno == EINTR) { }
}
static chi_mutex scheduler = PTHREAD_MUTEX_INITIALIZER;
#endif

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
    int32_t done;
    int32_t observed;
    chi_condition wake;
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

static chi_task main_task;
static int initialized;
static chi_task *running;
static chi_tasks ready;
static int64_t external_waits;
static int64_t blocked_tasks;
static chi_task_lock global_lock;
#if defined(_MSC_VER) && !defined(__clang__)
static __declspec(thread) chi_task *current_task;
#else
static _Thread_local chi_task *current_task;
#endif

static chi_task *self(void)
{
    if (!current_task) { current_task = &main_task; }
    return current_task;
}
static void ensure_initialized(void)
{
    if (initialized) { return; }
    initialized = 1;
    condition_init(&main_task.wake);
    running = self();
}
static void push(chi_tasks *line, chi_task *task)
{
    task->next = NULL;
    if (line->tail) { line->tail->next = task; } else { line->head = task; }
    line->tail = task;
}
static chi_task *pop(chi_tasks *line)
{
    chi_task *task = line->head;
    if (task) { line->head = task->next; if (!line->head) { line->tail = NULL; } task->next = NULL; }
    return task;
}
/* The caller stops running: hand the baton to the next ready task (scheduler locked). */
static void give_baton(void)
{
    chi_task *next = pop(&ready);
    running = next;
    if (next) { condition_signal(&next->wake); return; }
    if (external_waits == 0 && blocked_tasks > 0)
    {
        mutex_unlock(&scheduler);
        chi_trap("deadlock: every task is waiting for another one", 47);
    }
}
static void wait_baton(chi_task *task)
{
    while (running != task) { condition_wait(&task->wake, &scheduler); }
}
static void take_baton(chi_task *task)
{
    if (!running) { running = task; return; }
    push(&ready, task);
    wait_baton(task);
}
/* The caller, which something now holds that wakes it, stops until then (scheduler locked). */
static void block(chi_task *me)
{
    if (!ready.head)
    {
        /* The whole program may wait now, so output that's in a buffer goes out first. The caller still has the baton, so
           no task runs meanwhile. */
        mutex_unlock(&scheduler);
        chi_flush_output();
        mutex_lock(&scheduler);
    }
    blocked_tasks++;
    give_baton();
    wait_baton(me);
}
static void unblock(chi_task *task)
{
    blocked_tasks--;
    push(&ready, task);
}

static void destroy_task(void *object)
{
    chi_task *task = object;
    if (task->result && !task->error && task->release_result) { task->release_result(task->result); }
    chi_release(task->error);
    chi_release(task->arguments);
    if (chi_leak_tracing_active) { return; }
    free(task->result);
    free(task->waiters);
    free(task->children);
    condition_destroy(&task->wake);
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

static void finish(chi_task *task)
{
    mutex_lock(&scheduler);
    task->done = 1;
    for (int64_t i = 0; i < task->waiter_count; i++) { unblock(task->waiters[i]); }
    task->waiter_count = 0;
    give_baton();
    mutex_unlock(&scheduler);
}

#ifdef _WIN32
static DWORD WINAPI thread_main(LPVOID parameter)
#else
static void *thread_main(void *parameter)
#endif
{
    chi_task *task = parameter;
    current_task = task;
    mutex_lock(&scheduler);
    wait_baton(task);
    mutex_unlock(&scheduler);
    task->entry(task);
    forget_arguments(task);
    finish(task);
#ifdef _WIN32
    return 0;
#else
    return NULL;
#endif
}

void *chi_task_spawn(void (*entry)(void *), void *arguments, int64_t result_size, chi_value_fn release_result)
{
    ensure_initialized();
    chi_task *task = chi_alloc((int64_t)(sizeof(chi_task) - sizeof(chi_header)), destroy_task);
    task->entry = (void (*)(chi_task *))entry;
    task->arguments = arguments;
    task->release_result = release_result;
    if (result_size > 0)
    {
        task->result = calloc(1, (size_t)result_size);
        if (!task->result) { chi_trap("out of memory", 13); }
    }
    condition_init(&task->wake);
    chi_task *parent = self();
    add_child(parent, task);
    mutex_lock(&scheduler);
    push(&ready, task);
#ifdef _WIN32
    HANDLE thread = CreateThread(NULL, 8u << 20, thread_main, task, STACK_SIZE_PARAM_IS_A_RESERVATION, NULL);
    if (!thread) { mutex_unlock(&scheduler); chi_trap("could not start a task", 22); }
    CloseHandle(thread);
#else
    pthread_attr_t attributes;
    pthread_t thread;
    (void)pthread_attr_init(&attributes);
    (void)pthread_attr_setstacksize(&attributes, (size_t)8 << 20);
    (void)pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
    int failed = pthread_create(&thread, &attributes, thread_main, task);
    (void)pthread_attr_destroy(&attributes);
    if (failed) { mutex_unlock(&scheduler); chi_trap("could not start a task", 22); }
#endif
    mutex_unlock(&scheduler);
    return task;
}

void *chi_task_arguments(void *task) { return ((chi_task *)task)->arguments; }
void *chi_task_result(void *task) { return ((chi_task *)task)->result; }
void chi_task_fail(void *task, void *error) { ((chi_task *)task)->error = error; }

void chi_task_await(void *object)
{
    chi_task *task = object;
    chi_task *me = self();
    ensure_initialized();
    mutex_lock(&scheduler);
    if (!task->done)
    {
        if (task->waiter_count == task->waiter_capacity)
        {
            int64_t capacity = task->waiter_capacity < 4 ? 4 : task->waiter_capacity * 2;
            chi_task **waiters = realloc(task->waiters, (size_t)capacity * sizeof(chi_task *));
            if (!waiters) { mutex_unlock(&scheduler); chi_trap("out of memory", 13); }
            task->waiters = waiters;
            task->waiter_capacity = capacity;
        }
        task->waiters[task->waiter_count++] = me;
        block(me);
    }
    mutex_unlock(&scheduler);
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

/* Both with the scheduler locked. */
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
    ensure_initialized();
    mutex_lock(&scheduler);
    if (lock->owner == me) { lock->depth++; } else { lock_take(lock, me, 1); }
    mutex_unlock(&scheduler);
}
static void lock_release(chi_task_lock *lock)
{
    mutex_lock(&scheduler);
    if (--lock->depth == 0) { lock_drop(lock); }
    mutex_unlock(&scheduler);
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
    mutex_lock(&scheduler);
    int64_t depth = lock->owner == me ? lock->depth : 0;
    push(&lock->sleeping, me);
    if (depth > 0) { lock_drop(lock); }
    block(me);
    if (depth > 0) { lock_take(lock, me, depth); }
    mutex_unlock(&scheduler);
}
/* Wakes the task that has waited longest for the object, or all of them. */
void chi_object_wake(void *object, int32_t all)
{
    chi_task_lock *lock = lock_of(object);
    mutex_lock(&scheduler);
    chi_task *task = pop(&lock->sleeping);
    while (task)
    {
        unblock(task);
        task = all ? pop(&lock->sleeping) : NULL;
    }
    mutex_unlock(&scheduler);
}

/* Waiting outside the scheduler lets other tasks run (17.7). */
void chi_blocking_begin(void)
{
    /* Output waiting in a buffer goes out before the program waits. */
    chi_flush_output();
    ensure_initialized();
    mutex_lock(&scheduler);
    external_waits++;
    give_baton();
    mutex_unlock(&scheduler);
}
void chi_blocking_end(void)
{
    chi_task *me = self();
    mutex_lock(&scheduler);
    external_waits--;
    take_baton(me);
    mutex_unlock(&scheduler);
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
