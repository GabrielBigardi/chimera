using System.Globalization;

const double SolarMass = 4 * Math.PI * Math.PI;
const double DaysPerYear = 365.24;
var bodies = new Body[]
{
    new(0, 0, 0, 0, 0, 0, SolarMass),
    new(4.84143144246472090e+00, -1.16032004402742839e+00, -1.03622044471123109e-01, 1.66007664274403694e-03 * DaysPerYear,
        7.69901118419740425e-03 * DaysPerYear, -6.90460016972063023e-05 * DaysPerYear, 9.54791938424326609e-04 * SolarMass),
    new(8.34336671824457987e+00, 4.12479856412430479e+00, -4.03523417114321381e-01, -2.76742510726862411e-03 * DaysPerYear,
        4.99852801234917238e-03 * DaysPerYear, 2.30417297573763929e-05 * DaysPerYear, 2.85885980666130812e-04 * SolarMass),
    new(1.28943695621391310e+01, -1.51111514016986312e+01, -2.23307578892655734e-01, 2.96460137564761618e-03 * DaysPerYear,
        2.37847173959480950e-03 * DaysPerYear, -2.96589568540237556e-05 * DaysPerYear, 4.36624404335156298e-05 * SolarMass),
    new(1.53796971148509165e+01, -2.59193146099879641e+01, 1.79258772950371181e-01, 2.68067772490389322e-03 * DaysPerYear,
        1.62824170038242295e-03 * DaysPerYear, -9.51592254519715870e-05 * DaysPerYear, 5.15138902046611451e-05 * SolarMass),
};
double px = 0, py = 0, pz = 0;
foreach (var b in bodies) { px += b.VX * b.Mass; py += b.VY * b.Mass; pz += b.VZ * b.Mass; }
bodies[0].VX = -px / SolarMass; bodies[0].VY = -py / SolarMass; bodies[0].VZ = -pz / SolarMass;
Console.WriteLine(Energy(bodies).ToString("F9", CultureInfo.InvariantCulture));
for (var step = 0; step < 5_000_000; step++) { Advance(bodies, 0.01); }
Console.WriteLine(Energy(bodies).ToString("F9", CultureInfo.InvariantCulture));

static void Advance(Body[] bodies, double dt)
{
    for (var i = 0; i < bodies.Length; i++)
    {
        for (var j = i + 1; j < bodies.Length; j++)
        {
            double dx = bodies[i].X - bodies[j].X, dy = bodies[i].Y - bodies[j].Y, dz = bodies[i].Z - bodies[j].Z;
            var distanceSquared = dx * dx + dy * dy + dz * dz;
            var magnitude = dt / (distanceSquared * Math.Sqrt(distanceSquared));
            double massI = bodies[i].Mass, massJ = bodies[j].Mass;
            bodies[i].VX -= dx * massJ * magnitude; bodies[i].VY -= dy * massJ * magnitude; bodies[i].VZ -= dz * massJ * magnitude;
            bodies[j].VX += dx * massI * magnitude; bodies[j].VY += dy * massI * magnitude; bodies[j].VZ += dz * massI * magnitude;
        }
    }
    for (var i = 0; i < bodies.Length; i++) { bodies[i].X += dt * bodies[i].VX; bodies[i].Y += dt * bodies[i].VY; bodies[i].Z += dt * bodies[i].VZ; }
}

static double Energy(Body[] bodies)
{
    double total = 0;
    for (var i = 0; i < bodies.Length; i++)
    {
        var b = bodies[i];
        total += 0.5 * b.Mass * (b.VX * b.VX + b.VY * b.VY + b.VZ * b.VZ);
        for (var j = i + 1; j < bodies.Length; j++)
        {
            var o = bodies[j];
            double dx = b.X - o.X, dy = b.Y - o.Y, dz = b.Z - o.Z;
            total -= b.Mass * o.Mass / Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
    return total;
}

struct Body(double x, double y, double z, double vx, double vy, double vz, double mass)
{
    public double X = x, Y = y, Z = z, VX = vx, VY = vy, VZ = vz, Mass = mass;
}
