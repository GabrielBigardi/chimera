var size = 1600;
long inside = 0;
for (var y = 0; y < size; y++)
{
    var ci = 2.0 * y / size - 1.0;
    for (var x = 0; x < size; x++)
    {
        double cr = 2.0 * x / size - 1.5, zr = 0, zi = 0;
        var escaped = false;
        for (var i = 0; i < 50; i++)
        {
            var tr = zr * zr - zi * zi + cr;
            zi = 2.0 * zr * zi + ci;
            zr = tr;
            if (zr * zr + zi * zi > 4.0) { escaped = true; break; }
        }
        if (!escaped) { inside++; }
    }
}
Console.WriteLine(inside);
