#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#define _POSIX_C_SOURCE 200809L
#endif
#include "chi_runtime.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <time.h>
#endif
#ifdef __wasi__
#include <sys/stat.h>
#endif
/* sqlite3.h names its 64-bit integers with MSVC's __int64 on Windows. */
#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wlanguage-extension-token"
#endif
#include "sqlite3.h"
#if defined(__clang__)
#pragma clang diagnostic pop
#endif

/* std.sqlite (21.3): SQLite, compiled into the runtime from runtime/third_party/sqlite, so only
   programs that open a database contain it.

   Tasks may share a connection. std.sqlite holds it (chi_sqlite_enter and chi_sqlite_leave) for
   each operation, from preparing a statement to finishing it, so one task at a time uses its
   SQLite objects. Running a statement lets go of the baton, so other tasks keep going while one
   waits for a query or for a lock another connection holds; a task that finds the connection
   held waits without the baton too. Both are decided with the baton held, so SQLite's own locks
   are never waited for with it.

   Errors set the status: 11 when the database can't be opened, 12 for a broken constraint, 13
   when it stays locked, 9 once it's closed, 4 otherwise, with SQLite's message. */

enum { status_ok = 0, status_other = 4, status_closed = 9, status_cannot_open = 11, status_constraint = 12, status_busy = 13 };

typedef struct
{
    sqlite3 *database;
    int held;
} connection;

static void report(int code, const char *message)
{
    int primary = code & 0xff;
    int64_t status = primary == SQLITE_CANTOPEN ? status_cannot_open : primary == SQLITE_CONSTRAINT ? status_constraint
        : primary == SQLITE_BUSY || primary == SQLITE_LOCKED ? status_busy : status_other;
    chi_set_status(status, message && message[0] ? message : sqlite3_errstr(code));
}

static void report_database(sqlite3 *database, int code)
{
    char message[256];
    snprintf(message, sizeof message, "%s", sqlite3_errmsg(database));
    report(code, message);
}

static void pause_briefly(void)
{
#ifdef _WIN32
    Sleep(1);
#else
    struct timespec moment = { 0, 1000000 };
    nanosleep(&moment, NULL);
#endif
}

/* A connection to the database at `path` (":memory:" for one in memory), created if it isn't
   there. It waits up to five seconds for a lock another connection holds. */
int64_t chi_sqlite_open(chi_string *path)
{
    chi_set_status(status_ok, "");
    if (memchr(path->bytes, 0, (size_t)path->byte_length)) { chi_set_status(status_cannot_open, "the path holds a NUL character"); return 0; }
#ifdef __wasi__
    /* WASI hosts may open a folder as a file, which SQLite would only find out as an I/O error. */
    struct stat info;
    if (stat(path->bytes, &info) == 0 && S_ISDIR(info.st_mode))
    {
        report(SQLITE_CANTOPEN, sqlite3_errstr(SQLITE_CANTOPEN));
        return 0;
    }
#endif
    sqlite3 *database = NULL;
    chi_blocking_begin();
    int code = sqlite3_open_v2(path->bytes, &database, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_FULLMUTEX | SQLITE_OPEN_EXRESCODE, NULL);
    chi_blocking_end();
    if (code != SQLITE_OK)
    {
        char message[256];
        snprintf(message, sizeof message, "%s", database ? sqlite3_errmsg(database) : sqlite3_errstr(code));
        sqlite3_close_v2(database);
        report(code, message);
        return 0;
    }
    sqlite3_busy_timeout(database, 5000);
    connection *opened = calloc(1, sizeof *opened);
    if (!opened) { chi_trap("out of memory", 13); }
    opened->database = database;
    return (int64_t)(intptr_t)opened;
}

/* Takes the connection for one operation, waiting without the baton while another task has it:
   1, or 0 once it's closed. */
int32_t chi_sqlite_enter(int64_t handle)
{
    connection *held = (connection *)(intptr_t)handle;
    while (held->held)
    {
        chi_blocking_begin();
        pause_briefly();
        chi_blocking_end();
    }
    if (!held->database) { chi_set_status(status_closed, "the database is closed"); return 0; }
    held->held = 1;
    return 1;
}

void chi_sqlite_leave(int64_t handle) { ((connection *)(intptr_t)handle)->held = 0; }

/* Closes the connection, once no task is using it. */
void chi_sqlite_close(int64_t handle)
{
    connection *closing = (connection *)(intptr_t)handle;
    if (!chi_sqlite_enter(handle)) { return; }
    sqlite3_close_v2(closing->database);
    closing->database = NULL;
    closing->held = 0;
}

/* When the last reference goes away: nothing is using it then. */
void chi_sqlite_free(int64_t handle)
{
    connection *freed = (connection *)(intptr_t)handle;
    if (!freed) { return; }
    if (freed->database) { sqlite3_close_v2(freed->database); }
    free(freed);
}

static sqlite3 *database_of(int64_t handle) { return ((connection *)(intptr_t)handle)->database; }

/* Runs every statement in `sql`, which takes no parameters: the rows the last one changed, or -1
   when one fails. */
int64_t chi_sqlite_execute_script(int64_t handle, chi_string *sql)
{
    sqlite3 *database = database_of(handle);
    chi_set_status(status_ok, "");
    if (memchr(sql->bytes, 0, (size_t)sql->byte_length)) { chi_set_status(status_other, "the SQL holds a NUL character"); return -1; }
    chi_blocking_begin();
    int code = sqlite3_exec(database, sql->bytes, NULL, NULL, NULL);
    char message[256] = "";
    if (code != SQLITE_OK) { snprintf(message, sizeof message, "%s", sqlite3_errmsg(database)); }
    chi_blocking_end();
    if (code != SQLITE_OK) { report(code, message); return -1; }
    return sqlite3_changes64(database);
}

/* One statement, ready to take parameters and run; 0 when it doesn't compile, or when `sql`
   holds more than one statement, since parameters go with one. */
int64_t chi_sqlite_prepare(int64_t handle, chi_string *sql)
{
    sqlite3 *database = database_of(handle);
    chi_set_status(status_ok, "");
    sqlite3_stmt *statement = NULL, *next = NULL;
    const char *tail = NULL;
    int code = sqlite3_prepare_v3(database, sql->bytes, (int)sql->byte_length, 0, &statement, &tail);
    if (code != SQLITE_OK) { report_database(database, code); return 0; }
    if (!statement) { chi_set_status(status_other, "the SQL holds no statement"); return 0; }
    if (tail && sqlite3_prepare_v3(database, tail, (int)(sql->bytes + sql->byte_length - tail), 0, &next, NULL) == SQLITE_OK && next)
    {
        sqlite3_finalize(next);
        sqlite3_finalize(statement);
        chi_set_status(status_other, "SQL with parameters must be one statement; run the others separately");
        return 0;
    }
    return (int64_t)(intptr_t)statement;
}

int64_t chi_sqlite_parameter_count(int64_t statement) { return sqlite3_bind_parameter_count((sqlite3_stmt *)(intptr_t)statement); }

/* Binding the `index`th parameter (from 1): 1, or 0 with the status set. */
static int32_t bound(sqlite3_stmt *statement, int code)
{
    if (code == SQLITE_OK) { return 1; }
    report_database(sqlite3_db_handle(statement), code);
    return 0;
}
int32_t chi_sqlite_bind_null(int64_t statement, int64_t index)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    return bound(s, sqlite3_bind_null(s, (int)index));
}
int32_t chi_sqlite_bind_int(int64_t statement, int64_t index, int64_t value)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    return bound(s, sqlite3_bind_int64(s, (int)index, value));
}
int32_t chi_sqlite_bind_float(int64_t statement, int64_t index, double value)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    return bound(s, sqlite3_bind_double(s, (int)index, value));
}
int32_t chi_sqlite_bind_text(int64_t statement, int64_t index, chi_string *value)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    return bound(s, sqlite3_bind_text64(s, (int)index, value->bytes, (sqlite3_uint64)value->byte_length, SQLITE_TRANSIENT, SQLITE_UTF8));
}
int32_t chi_sqlite_bind_blob(int64_t statement, int64_t index, chi_list *value)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    int64_t length = chi_list_length(value);
    return bound(s, sqlite3_bind_blob64(s, (int)index, length ? chi_list_data(value) : "", (sqlite3_uint64)length, SQLITE_TRANSIENT));
}

/* Runs the statement to its next row: 1 when there's a row to read, 0 when it's done, -1 when it
   fails. */
int64_t chi_sqlite_step(int64_t statement)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    sqlite3 *database = sqlite3_db_handle(s);
    chi_set_status(status_ok, "");
    chi_blocking_begin();
    int code = sqlite3_step(s);
    char message[256] = "";
    if (code != SQLITE_ROW && code != SQLITE_DONE) { snprintf(message, sizeof message, "%s", sqlite3_errmsg(database)); }
    chi_blocking_end();
    if (code == SQLITE_ROW) { return 1; }
    if (code == SQLITE_DONE) { return 0; }
    report(code, message);
    return -1;
}

int64_t chi_sqlite_column_count(int64_t statement) { return sqlite3_column_count((sqlite3_stmt *)(intptr_t)statement); }

chi_string *chi_sqlite_column_name(int64_t statement, int64_t index)
{
    const char *name = sqlite3_column_name((sqlite3_stmt *)(intptr_t)statement, (int)index);
    return name ? chi_string_new_lossy(name, (int64_t)strlen(name)) : chi_string_new("", 0);
}

/* The type the column was declared with in its table, such as INTEGER or BOOLEAN; empty for an
   expression. */
chi_string *chi_sqlite_column_declared_type(int64_t statement, int64_t index)
{
    const char *type = sqlite3_column_decltype((sqlite3_stmt *)(intptr_t)statement, (int)index);
    return type ? chi_string_new_lossy(type, (int64_t)strlen(type)) : chi_string_new("", 0);
}

/* 1 integer, 2 floating point, 3 text, 4 blob, 5 null, as SQLite numbers them. */
int64_t chi_sqlite_column_type(int64_t statement, int64_t index) { return sqlite3_column_type((sqlite3_stmt *)(intptr_t)statement, (int)index); }
int64_t chi_sqlite_column_int(int64_t statement, int64_t index) { return sqlite3_column_int64((sqlite3_stmt *)(intptr_t)statement, (int)index); }
double chi_sqlite_column_float(int64_t statement, int64_t index) { return sqlite3_column_double((sqlite3_stmt *)(intptr_t)statement, (int)index); }

/* Text, with each byte that isn't UTF-8 replaced by U+FFFD. */
chi_string *chi_sqlite_column_text(int64_t statement, int64_t index)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    const unsigned char *text = sqlite3_column_text(s, (int)index);
    int length = sqlite3_column_bytes(s, (int)index);
    return chi_string_new_lossy(text ? (const char *)text : "", text ? length : 0);
}

chi_list *chi_sqlite_column_blob(int64_t statement, int64_t index)
{
    sqlite3_stmt *s = (sqlite3_stmt *)(intptr_t)statement;
    const void *bytes = sqlite3_column_blob(s, (int)index);
    int length = sqlite3_column_bytes(s, (int)index);
    return chi_bytes_new(bytes ? bytes : "", bytes ? length : 0);
}

void chi_sqlite_finalize(int64_t statement) { sqlite3_finalize((sqlite3_stmt *)(intptr_t)statement); }

int64_t chi_sqlite_changes(int64_t handle) { return sqlite3_changes64(database_of(handle)); }
int64_t chi_sqlite_last_insert_id(int64_t handle) { return sqlite3_last_insert_rowid(database_of(handle)); }
chi_string *chi_sqlite_version(void) { return chi_string_new(sqlite3_libversion(), (int64_t)strlen(sqlite3_libversion())); }
