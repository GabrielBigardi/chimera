/* The battle's simulation in C, line for line as src/battle.chi writes it: the same constants,
   random numbers, deployment, passes and order of arithmetic, so both compute the same battle and
   end with the same survivors. Build it with the clang chi uses, at -O2, as chi build --release
   optimizes, and compare it with `battle --headless 300`:

       clang -O2 compare/battle.c -o build/battle-c.exe
       build/battle-c.exe 300

   `build/battle-c.exe 300 unsorted` turns the sort by cell off, like `--unsorted`. Built with
   -DSAFE, it makes the checks Chimera keeps in a release build, to see what they cost. */
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <time.h>
#endif

static const float width = 1600.0f, height = 900.0f, inverseCell = 0.25f;
enum { columns = 400, rows = 225, cells = 90000 };
static const int32_t unreached = 1000000000;
static const float acceleration = 140.0f, pressure = 0.8f, jitter = 60.0f, damping = 0.96f, damage = 55.0f, maximumSpeed = 60.0f;
static const int32_t comfortable = 12;

static double seconds(void)
{
#ifdef _WIN32
    LARGE_INTEGER counter, frequency;
    QueryPerformanceCounter(&counter);
    QueryPerformanceFrequency(&frequency);
    return (double)counter.QuadPart / (double)frequency.QuadPart;
#else
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (double)now.tv_sec + (double)now.tv_nsec / 1e9;
#endif
}

static double next_random(uint32_t *state)
{
    *state = *state * 1664525u + 1013904223u;
    return (double)(*state >> 8) / 16777216.0;
}

static void *filled(size_t count, size_t size) { void *memory = calloc(count, size); if (!memory) { abort(); } return memory; }

static void deploy(int perSide, int seed, float *x, float *y, float *vx, float *vy, float *health, uint8_t *team)
{
    uint32_t state = (uint32_t)(int64_t)(seed * 7919);
    enum { blobs = 6 };
    double centerX[blobs * 2], centerY[blobs * 2], radius[blobs * 2];
    for (int b = 0; b < blobs * 2; b++)
    {
        double left = b < blobs ? 80.0 : 980.0;
        centerX[b] = left + next_random(&state) * 540.0;
        centerY[b] = 130.0 + next_random(&state) * 640.0;
        radius[b] = 70.0 + next_random(&state) * 120.0;
    }
    for (int i = 0; i < perSide * 2; i++)
    {
        int side = i < perSide ? 0 : 1;
        double total = 0.0;
        for (int b = 0; b < blobs; b++) { total += radius[side * blobs + b] * radius[side * blobs + b]; }
        double pick = next_random(&state) * total;
        int blob = side * blobs;
        while (blob < side * blobs + blobs - 1 && pick > radius[blob] * radius[blob])
        {
            pick -= radius[blob] * radius[blob];
            blob += 1;
        }
        double reach = radius[blob] * sqrt(next_random(&state));
        double angle = next_random(&state) * 6.283185307;
        double px = centerX[blob] + reach * cos(angle), py = centerY[blob] + reach * sin(angle);
        px = px > 1.0 ? px : 1.0; px = px < 1598.0 ? px : 1598.0;
        py = py > 1.0 ? py : 1.0; py = py < 898.0 ? py : 898.0;
        x[i] = (float)px;
        y[i] = (float)py;
        vx[i] = 0.0f;
        vy[i] = 0.0f;
        health[i] = (float)(80.0 + next_random(&state) * 40.0);
        team[i] = (uint8_t)side;
    }
}

/* With -DSAFE, float-to-integer conversions check their range as Chimera's `as int` does: the
   value must be above the float just below -2^63 - 1, and below 2^63. */
#ifdef SAFE
static int64_t to_int(float value)
{
    if (!(value > -9.22337313e18f && value < 9.22337204e18f)) { abort(); }
    return (int64_t)value;
}
#else
#define to_int(value) ((int64_t)(value))
#endif

/* With -DSAFE, the checks Chimera keeps in release builds: indexes that don't come from the loop's
   counter, integer arithmetic that could overflow, and conversions that could lose a value. */
static int64_t soldiers;
#ifdef SAFE
static inline int64_t at(int64_t index, int64_t length) { if (__builtin_expect((uint64_t)index >= (uint64_t)length, 0)) { abort(); } return index; }
static inline int64_t add(int64_t a, int64_t b) { int64_t r; if (__builtin_expect(__builtin_add_overflow(a, b, &r), 0)) { abort(); } return r; }
static inline int64_t mul(int64_t a, int64_t b) { int64_t r; if (__builtin_expect(__builtin_mul_overflow(a, b, &r), 0)) { abort(); } return r; }
static inline int32_t add32(int32_t a, int32_t b) { int32_t r; if (__builtin_expect(__builtin_add_overflow(a, b, &r), 0)) { abort(); } return r; }
static inline int32_t sub32(int32_t a, int32_t b) { int32_t r; if (__builtin_expect(__builtin_sub_overflow(a, b, &r), 0)) { abort(); } return r; }
static inline int32_t narrow(int64_t value) { if (__builtin_expect(value < INT32_MIN || value > INT32_MAX, 0)) { abort(); } return (int32_t)value; }
#else
#define at(index, length) (index)
#define add(a, b) ((a) + (b))
#define mul(a, b) ((a) * (b))
#define add32(a, b) ((a) + (b))
#define sub32(a, b) ((a) - (b))
#define narrow(value) ((int32_t)(value))
#endif

static void bin(int alive, const float *x, const float *y, const uint8_t *team, int32_t *cell, int32_t *counts)
{
    for (int c = 0; c < cells * 2; c++) { counts[c] = 0; }
    for (int i = 0; i < alive; i++)
    {
        int64_t c = add(mul(to_int(y[i] * inverseCell), columns), to_int(x[i] * inverseCell));
        cell[i] = narrow(c);
        int64_t slot = at(add(team[i] * cells, c), cells * 2);
        counts[slot] = add32(counts[slot], 1);
    }
}

static void flow(const int32_t *counts, int32_t *distance, int32_t *queue, float *directionX, float *directionY, float *pressureX, float *pressureY)
{
    for (int side = 0; side < 2; side++)
    {
        int enemy = 1 - side, base = side * cells, head = 0, tail = 0;
        for (int c = 0; c < cells; c++)
        {
            if (counts[enemy * cells + c] > 0) { distance[at(base + c, cells * 2)] = 0; queue[at(tail, cells)] = c; tail = (int)add(tail, 1); }
            else { distance[at(base + c, cells * 2)] = unreached; }
        }
        while (head < tail)
        {
            int c = queue[at(head, cells)];
            head += 1;
            int32_t next = add32(distance[at(base + c, cells * 2)], 1);
            int column = c % columns;
            if (column > 0 && distance[at(base + c - 1, cells * 2)] > next) { distance[at(base + c - 1, cells * 2)] = next; queue[at(tail, cells)] = narrow((int64_t)c - 1); tail = (int)add(tail, 1); }
            if (column < columns - 1 && distance[at(base + c + 1, cells * 2)] > next) { distance[at(base + c + 1, cells * 2)] = next; queue[at(tail, cells)] = narrow((int64_t)c + 1); tail = (int)add(tail, 1); }
            if (c >= columns && distance[at(base + c - columns, cells * 2)] > next) { distance[at(base + c - columns, cells * 2)] = next; queue[at(tail, cells)] = narrow((int64_t)c - columns); tail = (int)add(tail, 1); }
            if (c < cells - columns && distance[at(base + c + columns, cells * 2)] > next) { distance[at(base + c + columns, cells * 2)] = next; queue[at(tail, cells)] = narrow((int64_t)c + columns); tail = (int)add(tail, 1); }
        }
        for (int c = 0; c < cells; c++)
        {
            int column = c % columns;
            int32_t here = distance[base + c];
            int32_t left = column > 0 ? distance[at(base + c - 1, cells * 2)] : here;
            int32_t right = column < columns - 1 ? distance[at(base + c + 1, cells * 2)] : here;
            int32_t up = c >= columns ? distance[at(base + c - columns, cells * 2)] : here;
            int32_t down = c < cells - columns ? distance[at(base + c + columns, cells * 2)] : here;
            float slopeX = (float)sub32(left, right), slopeY = (float)sub32(up, down);
            float length = (float)sqrt((double)(slopeX * slopeX + slopeY * slopeY));
            directionX[base + c] = here == unreached || length == 0.0f ? 0.0f : slopeX / length;
            directionY[base + c] = here == unreached || length == 0.0f ? 0.0f : slopeY / length;
        }
    }
    for (int c = 0; c < cells; c++)
    {
        int column = c % columns;
        int32_t here = add32(counts[c], counts[cells + c]);
        int32_t l = sub32(column > 0 ? add32(counts[at(c - 1, cells * 2)], counts[at(cells + c - 1, cells * 2)]) : here, comfortable);
        int32_t r = sub32(column < columns - 1 ? add32(counts[at(c + 1, cells * 2)], counts[at(cells + c + 1, cells * 2)]) : here, comfortable);
        int32_t u = sub32(c >= columns ? add32(counts[at(c - columns, cells * 2)], counts[at(cells + c - columns, cells * 2)]) : here, comfortable);
        int32_t d = sub32(c < cells - columns ? add32(counts[at(c + columns, cells * 2)], counts[at(cells + c + columns, cells * 2)]) : here, comfortable);
        float left = (float)(l > 0 ? l : 0), right = (float)(r > 0 ? r : 0), up = (float)(u > 0 ? u : 0), down = (float)(d > 0 ? d : 0);
        pressureX[c] = (left * left - right * right) * pressure;
        pressureY[c] = (up * up - down * down) * pressure;
    }
}

static void step(int alive, float dt, int frame, float *x, float *y, float *vx, float *vy, float *health, const uint8_t *team,
    const int32_t *cell, const int32_t *counts, const float *directionX, const float *directionY, const float *pressureX, const float *pressureY)
{
    uint32_t tick = (uint32_t)(frame & 0xFFFF) * 0x9E3779B9u;
    for (int i = 0; i < alive; i++)
    {
        int c = cell[i], side = team[i];
        int32_t own = counts[at(side * cells + c, cells * 2)], enemies = counts[at((1 - side) * cells + c, cells * 2)];
        int field = side * cells + c;
        uint32_t hash = (uint32_t)i ^ tick;
        hash = (hash ^ (hash >> 16)) * 0x7FEB352Du;
        hash = (hash ^ (hash >> 15)) * 0x846CA68Bu;
        hash = hash ^ (hash >> 16);
        float noiseX = (float)((hash >> 8) & 0xFF) / 255.0f - 0.5f;
        float noiseY = (float)((hash >> 16) & 0xFF) / 255.0f - 0.5f;
        float vigour = health[i] * 0.01f;
        float ax = directionX[at(field, cells * 2)] * acceleration * vigour + pressureX[at(c, cells)] + noiseX * jitter;
        float ay = directionY[at(field, cells * 2)] * acceleration * vigour + pressureY[at(c, cells)] + noiseY * jitter;
        float nvx = (vx[i] + ax * dt) * damping, nvy = (vy[i] + ay * dt) * damping;
        if (enemies > 0)
        {
            nvx = nvx * 0.5f;
            nvy = nvy * 0.5f;
            health[i] = health[i] - damage * dt * (float)enemies / (float)own;
        }
        nvx = nvx > -maximumSpeed ? nvx : -maximumSpeed; nvx = nvx < maximumSpeed ? nvx : maximumSpeed;
        nvy = nvy > -maximumSpeed ? nvy : -maximumSpeed; nvy = nvy < maximumSpeed ? nvy : maximumSpeed;
        float nx = x[i] + nvx * dt, ny = y[i] + nvy * dt;
        if (nx < 0.0f) { nx = 0.0f; nvx = 0.0f; }
        if (nx > width - 0.01f) { nx = width - 0.01f; nvx = 0.0f; }
        if (ny < 0.0f) { ny = 0.0f; nvy = 0.0f; }
        if (ny > height - 0.01f) { ny = height - 0.01f; nvy = 0.0f; }
        x[i] = nx; y[i] = ny; vx[i] = nvx; vy[i] = nvy;
    }
}

static int bury(int alive, float *x, float *y, float *vx, float *vy, float *health, uint8_t *team, int32_t *cell)
{
    int kept = 0;
    for (int i = 0; i < alive; i++)
    {
        if (health[i] > 0.0f && kept == i) { kept += 1; }
        else if (health[i] > 0.0f)
        {
            x[at(kept, soldiers)] = x[i]; y[at(kept, soldiers)] = y[i]; vx[at(kept, soldiers)] = vx[i]; vy[at(kept, soldiers)] = vy[i];
            health[at(kept, soldiers)] = health[i]; team[at(kept, soldiers)] = team[i]; cell[at(kept, soldiers)] = cell[i];
            kept += 1;
        }
    }
    return kept;
}

static void sortByCell(int alive, const float *x, const float *y, const float *vx, const float *vy, const float *health, const uint8_t *team,
    const int32_t *cell, int32_t *start, float *sx, float *sy, float *svx, float *svy, float *shealth, uint8_t *steam, int32_t *scell)
{
    for (int c = 0; c < cells; c++) { start[c] = 0; }
    for (int i = 0; i < alive; i++) { int64_t c = at(cell[i], cells); start[c] = add32(start[c], 1); }
    int32_t total = 0;
    for (int c = 0; c < cells; c++) { int32_t here = start[c]; start[c] = total; total = add32(total, here); }
    for (int i = 0; i < alive; i++)
    {
        int64_t c = at(cell[i], cells);
        int64_t place = at(start[c], soldiers);
        start[c] = add32(start[c], 1);
        sx[place] = x[i]; sy[place] = y[i]; svx[place] = vx[i]; svy[place] = vy[i];
        shealth[place] = health[i]; steam[place] = team[i]; scell[place] = cell[i];
    }
}

#define SWAP(type, a, b) do { type *swap = a; a = b; b = swap; } while (0)

int main(int argc, char **argv)
{
    int frames = argc > 1 ? atoi(argv[1]) : 300;
    int sorting = !(argc > 2 && strcmp(argv[2], "unsorted") == 0);
    int perSide = 500000, capacity = perSide * 2;
    soldiers = capacity;
    float *x = filled(capacity, 4), *y = filled(capacity, 4), *vx = filled(capacity, 4), *vy = filled(capacity, 4), *health = filled(capacity, 4);
    uint8_t *team = filled(capacity, 1);
    int32_t *cell = filled(capacity, 4);
    float *sx = filled(capacity, 4), *sy = filled(capacity, 4), *svx = filled(capacity, 4), *svy = filled(capacity, 4), *shealth = filled(capacity, 4);
    uint8_t *steam = filled(capacity, 1);
    int32_t *scell = filled(capacity, 4);
    int32_t *counts = filled(cells * 2, 4), *distance = filled(cells * 2, 4), *queue = filled(cells, 4), *start = filled(cells, 4);
    float *directionX = filled(cells * 2, 4), *directionY = filled(cells * 2, 4), *pressureX = filled(cells, 4), *pressureY = filled(cells, 4);
    deploy(perSide, 7, x, y, vx, vy, health, team);
    int alive = capacity, frame = 0, red = perSide, blue = perSide;
    float dt = 1.0f / 60.0f;
    double spent[5] = { 0 };
    for (int f = 0; f < frames; f++)
    {
        double began = seconds();
        bin(alive, x, y, team, cell, counts);
        double binned = seconds();
        flow(counts, distance, queue, directionX, directionY, pressureX, pressureY);
        double flowed = seconds();
        step(alive, dt, frame, x, y, vx, vy, health, team, cell, counts, directionX, directionY, pressureX, pressureY);
        double stepped = seconds();
        red = 0; blue = 0;
        for (int c = 0; c < cells; c++) { red += counts[c]; blue += counts[cells + c]; }
        alive = bury(alive, x, y, vx, vy, health, team, cell);
        double buried = seconds();
        if (sorting && frame % 4 == 0)
        {
            sortByCell(alive, x, y, vx, vy, health, team, cell, start, sx, sy, svx, svy, shealth, steam, scell);
            SWAP(float, x, sx); SWAP(float, y, sy); SWAP(float, vx, svx); SWAP(float, vy, svy);
            SWAP(float, health, shealth); SWAP(uint8_t, team, steam); SWAP(int32_t, cell, scell);
        }
        double sorted = seconds();
        spent[0] += binned - began; spent[1] += flowed - binned; spent[2] += stepped - flowed;
        spent[3] += buried - stepped; spent[4] += sorted - buried;
        frame += 1;
    }
    double scale = 1000.0 / frames;
    printf("C, %d frames, sort %s: red %d, blue %d, alive %d\n", frames, sorting ? "on" : "off", red, blue, alive);
    printf("bin %.2f, flow %.2f, step %.2f, bury %.2f, sort %.2f, total %.2f ms a frame\n", spent[0] * scale, spent[1] * scale,
        spent[2] * scale, spent[3] * scale, spent[4] * scale, (spent[0] + spent[1] + spent[2] + spent[3] + spent[4]) * scale);
    return 0;
}
