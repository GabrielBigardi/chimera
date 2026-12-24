// Calls between C and Chimera that pass and return structs by value, compiled by the test with the
// same clang that links Chimera programs. No headers, so it builds without a platform SDK.
typedef unsigned char uint8_t;
typedef short int16_t;
typedef int int32_t;
typedef long long int64_t;
typedef _Bool bool;

typedef struct { uint8_t r, g, b, a; } Color;
typedef struct { float x, y; } Vector2;
typedef struct { float x, y, z; } Vector3;
typedef struct { float x, y, width, height; } Rectangle;
typedef struct { int32_t a, b, c, d, e; } Big;
typedef struct { double d; int32_t i; } Mixed;
typedef struct { float f; int32_t i; } FloatInt;
typedef struct { float f; double d; } FloatDouble;
typedef struct { uint8_t a, b, c; } Three;
typedef struct { Vector2 start, end; } Segment;
typedef struct { Color colors[3]; } Palette;
typedef struct { int64_t a, b; } Wide;

Color brighten(Color c, int32_t amount) { Color out = { (uint8_t)(c.r + amount), (uint8_t)(c.g + amount), (uint8_t)(c.b + amount), c.a }; return out; }
Vector2 add2(Vector2 a, Vector2 b) { Vector2 out = { a.x + b.x, a.y + b.y }; return out; }
Vector3 cross(Vector3 a, Vector3 b) { Vector3 out = { a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x }; return out; }
Rectangle grow(Rectangle r, float by) { Rectangle out = { r.x - by, r.y - by, r.width + 2 * by, r.height + 2 * by }; return out; }
Big bigSum(Big a, Big b) { Big out = { a.a + b.a, a.b + b.b, a.c + b.c, a.d + b.d, a.e + b.e }; return out; }
Mixed mixed(Mixed m) { Mixed out = { m.d * 2, m.i + 1 }; return out; }
FloatInt floatInt(FloatInt v) { FloatInt out = { v.f + 0.5f, v.i * 3 }; return out; }
FloatDouble floatDouble(FloatDouble v) { FloatDouble out = { v.f * 2, v.d / 2 }; return out; }
Three rotate(Three t) { Three out = { t.b, t.c, t.a }; return out; }
float segmentLength2(Segment s) { float dx = s.end.x - s.start.x, dy = s.end.y - s.start.y; return dx * dx + dy * dy; }
Color pick(Palette p, int32_t index) { return p.colors[index]; }
Wide swapWide(Wide w) { Wide out = { w.b, w.a }; return out; }
bool isOrigin(Vector2 v) { return v.x == 0 && v.y == 0; }
uint8_t clampByte(int16_t value) { return value < 0 ? 0 : value > 255 ? 255 : (uint8_t)value; }
float sumMany(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 e, Vector2 f, Vector2 g, Vector2 h, Vector2 i)
{ return a.x + b.x + c.x + d.x + e.x + f.x + g.x + h.x + i.x + a.y + b.y + c.y + d.y + e.y + f.y + g.y + h.y + i.y; }
int64_t afterIntegers(int64_t a, int64_t b, int64_t c, int64_t d, int64_t e, Wide w, int64_t f) { return a + b + c + d + e + w.a * 10 + w.b * 100 + f * 1000; }

Vector2 chimeraScale(Vector2 v, float factor);
Big chimeraBig(Big b);
Color chimeraColor(Color c);
Wide chimeraWide(Wide w, Three t);
bool chimeraIsWide(Rectangle r);
Vector2 callScale(Vector2 v) { return chimeraScale(v, 3); }
Big callBig(Big b) { return chimeraBig(b); }
Color callColor(Color c) { return chimeraColor(c); }
Wide callWide(Wide w) { Three t = { 1, 2, 3 }; return chimeraWide(w, t); }
bool callIsWide(Rectangle r) { return chimeraIsWide(r); }

/* Callbacks: C calls Chimera functions through plain function pointers. */
int32_t applyTwice(int32_t (*f)(int32_t), int32_t value) { return f(f(value)); }
Vector2 mapVector(Vector2 (*f)(Vector2, float), Vector2 v) { return f(v, 0.5f); }
Big mapBig(Big (*f)(Big), Big b) { return f(b); }
Rectangle mapRectangle(Rectangle (*f)(Rectangle), Rectangle r) { return f(r); }
void forEachIndex(int32_t count, void (*visit)(int32_t, void *), void *state) { for (int32_t i = 0; i < count; i++) { visit(i, state); } }

/* Variables Chimera exports, and arrays Chimera passes by pointer. */
extern int32_t chimeraLimit;
extern const unsigned short chimeraVersion;
int32_t raiseLimit(int32_t by) { chimeraLimit += by; return chimeraLimit; }
unsigned short readVersion(void) { return chimeraVersion; }
void fillSquares(int32_t *values, int32_t count) { for (int32_t i = 0; i < count; i++) { values[i] = i * i; } }
int32_t sumOf(const int32_t *values, int32_t count) { int32_t total = 0; for (int32_t i = 0; i < count; i++) { total += values[i]; } return total; }

/* Pointers that may be null: one C fills in, a list that ends with one, and an exported variable. */
extern int32_t *chimeraChosen;
bool findAbove(int32_t *values, int32_t count, int32_t limit, int32_t **found)
{
    *found = 0;
    for (int32_t i = 0; i < count && !*found; i++) { if (values[i] > limit) { *found = &values[i]; } }
    return *found != 0;
}
int32_t sumUntilNull(int32_t **values) { int32_t total = 0; while (*values) { total += **values++; } return total; }
int32_t *choose(int32_t *value) { int32_t *before = chimeraChosen; chimeraChosen = value; return before; }
