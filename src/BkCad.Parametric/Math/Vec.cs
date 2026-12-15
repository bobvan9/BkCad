// Ported from reference/everything/src/parametric/src/math/vec.ts (AGPL-3.0-only).
// Small, allocation-light vector and matrix helpers. Matrices are column-major
// (WebGL convention). Vectors are plain value types so they serialize directly
// into documents and worker messages.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace BkCad.Parametric;

public readonly record struct Vec2(double X, double Y)
{
    public static readonly Vec2 Zero = new(0, 0);
    public double this[int i] => i == 0 ? X : Y;
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 a) => new(-a.X, -a.Y);
    public static Vec2 operator *(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static Vec2 operator *(double s, Vec2 a) => new(a.X * s, a.Y * s);
    public override string ToString() => $"({X}, {Y})";
}

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static readonly Vec3 Zero = new(0, 0, 0);
    public double this[int i] => i switch { 0 => X, 1 => Y, _ => Z };
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator *(double s, Vec3 a) => new(a.X * s, a.Y * s, a.Z * s);
    public override string ToString() => $"({X}, {Y}, {Z})";
}

/// <summary>Quaternion (x, y, z, w).</summary>
public readonly record struct Quat(double X, double Y, double Z, double W)
{
    public static readonly Quat Identity = new(0, 0, 0, 1);
    public double this[int i] => i switch { 0 => X, 1 => Y, 2 => Z, _ => W };
    public override string ToString() => $"({X}, {Y}, {Z}, {W})";
}

/// <summary>Column-major 4x4 matrix (WebGL convention), 16 doubles.</summary>
public sealed class Mat4
{
    public readonly double[] M = new double[16];
    public Mat4() { }
    public double this[int i] { get => M[i]; set => M[i] = value; }
}

/// <summary>A right-handed frame: origin, x axis, y axis, normal (z).</summary>
public readonly record struct Frame(Vec3 O, Vec3 X, Vec3 Y, Vec3 N)
{
    public static readonly Frame Default = new(Vec3.Zero, new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1));
}

public static class Vec
{
    public const double EPS = 1e-9;

    public static Vec3 V3(double x = 0, double y = 0, double z = 0) => new(x, y, z);
    public static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 Sub(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 Scale(Vec3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vec3 Cross(Vec3 a, Vec3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);
    public static double Len(Vec3 a) => Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
    public static double Dist(Vec3 a, Vec3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => new(
        a.X + (b.X - a.X) * t,
        a.Y + (b.Y - a.Y) * t,
        a.Z + (b.Z - a.Z) * t);
    public static Vec3 Normalize(Vec3 a)
    {
        var l = Len(a);
        return l < EPS ? new Vec3(0, 0, 0) : new Vec3(a.X / l, a.Y / l, a.Z / l);
    }
    public static Vec3 Neg(Vec3 a) => new(-a.X, -a.Y, -a.Z);

    /// <summary>Any unit vector perpendicular to n.</summary>
    public static Vec3 Perpendicular(Vec3 n)
    {
        var a = Math.Abs(n.X) < 0.9 ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
        return Normalize(Cross(n, a));
    }

    // 2D helpers
    public static Vec2 Add2(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 Sub2(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 Scale2(Vec2 a, double s) => new(a.X * s, a.Y * s);
    public static double Dot2(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross2(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
    public static double Len2(Vec2 a) => Math.Sqrt(a.X * a.X + a.Y * a.Y);
    public static double Dist2(Vec2 a, Vec2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    public static Vec2 Norm2(Vec2 a)
    {
        var l = Len2(a);
        return l < EPS ? new Vec2(0, 0) : new Vec2(a.X / l, a.Y / l);
    }
    public static double Angle2(Vec2 a) => Math.Atan2(a.Y, a.X);

    /// <summary>Normalizes an angle to (-PI, PI].</summary>
    public static double WrapAngle(double a)
    {
        a = (a + Math.PI) % (2 * Math.PI);
        if (a <= 0) a += 2 * Math.PI;
        return a - Math.PI;
    }

    /// <summary>Normalizes an angle to [0, 2PI).</summary>
    public static double Wrap2Pi(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }

    // ---- Quaternions (x, y, z, w) ----

    public static Quat QIdentity() => new(0, 0, 0, 1);

    public static Quat QMul(Quat a, Quat b)
    {
        double ax = a.X, ay = a.Y, az = a.Z, aw = a.W;
        double bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        return new Quat(
            aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz);
    }

    public static Quat QAxisAngle(Vec3 axis, double angle)
    {
        var n = Normalize(axis);
        var s = Math.Sin(angle / 2);
        return new Quat(n.X * s, n.Y * s, n.Z * s, Math.Cos(angle / 2));
    }

    public static Quat QNormalize(Quat q)
    {
        // Scaled like Math.hypot so an already-unit quaternion is left as it is (bit for bit).
        var m = Math.Max(Math.Max(Math.Abs(q.X), Math.Abs(q.Y)), Math.Max(Math.Abs(q.Z), Math.Abs(q.W)));
        var l = m == 0 ? 1 : m * Math.Sqrt((q.X / m) * (q.X / m) + (q.Y / m) * (q.Y / m) + (q.Z / m) * (q.Z / m) + (q.W / m) * (q.W / m));
        if (l == 0) l = 1;
        return new Quat(q.X / l, q.Y / l, q.Z / l, q.W / l);
    }

    public static Vec3 QRotate(Quat q, Vec3 v)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var ix = w * v.X + y * v.Z - z * v.Y;
        var iy = w * v.Y + z * v.X - x * v.Z;
        var iz = w * v.Z + x * v.Y - y * v.X;
        var iw = -x * v.X - y * v.Y - z * v.Z;
        return new Vec3(
            ix * w + iw * -x + iy * -z - iz * -y,
            iy * w + iw * -y + iz * -x - ix * -z,
            iz * w + iw * -z + ix * -y - iy * -x);
    }

    public static Quat QSlerp(Quat a, Quat b, double t)
    {
        double bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        var cos = a.X * bx + a.Y * by + a.Z * bz + a.W * bw;
        if (cos < 0)
        {
            cos = -cos;
            bx = -bx; by = -by; bz = -bz; bw = -bw;
        }
        double k0, k1;
        if (1 - cos > 1e-6)
        {
            var omega = Math.Acos(Math.Min(1, cos));
            var so = Math.Sin(omega);
            k0 = Math.Sin((1 - t) * omega) / so;
            k1 = Math.Sin(t * omega) / so;
        }
        else
        {
            k0 = 1 - t;
            k1 = t;
        }
        return QNormalize(new Quat(a.X * k0 + bx * k1, a.Y * k0 + by * k1, a.Z * k0 + bz * k1, a.W * k0 + bw * k1));
    }

    /// <summary>Quaternion rotating the camera basis so its local axes map to (right, up, back).</summary>
    public static Quat QFromBasis(Vec3 right, Vec3 up, Vec3 back)
    {
        var m00 = right.X; var m01 = up.X; var m02 = back.X;
        var m10 = right.Y; var m11 = up.Y; var m12 = back.Y;
        var m20 = right.Z; var m21 = up.Z; var m22 = back.Z;
        var tr = m00 + m11 + m22;
        Quat q;
        if (tr > 0)
        {
            var s = Math.Sqrt(tr + 1) * 2;
            q = new Quat((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25 * s);
        }
        else if (m00 > m11 && m00 > m22)
        {
            var s = Math.Sqrt(1 + m00 - m11 - m22) * 2;
            q = new Quat(0.25 * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
        }
        else if (m11 > m22)
        {
            var s = Math.Sqrt(1 + m11 - m00 - m22) * 2;
            q = new Quat((m01 + m10) / s, 0.25 * s, (m12 + m21) / s, (m02 - m20) / s);
        }
        else
        {
            var s = Math.Sqrt(1 + m22 - m00 - m11) * 2;
            q = new Quat((m02 + m20) / s, (m12 + m21) / s, 0.25 * s, (m10 - m01) / s);
        }
        return QNormalize(q);
    }

    // ---- 4x4 matrices ----

    public static Mat4 Mat4Identity()
    {
        var m = new Mat4();
        m[0] = m[5] = m[10] = m[15] = 1;
        return m;
    }

    public static Mat4 Mul4(Mat4 a, Mat4 b, Mat4? output = null)
    {
        var outM = output ?? new Mat4();
        for (var c = 0; c < 4; c++)
        {
            var b0 = b[c * 4]; var b1 = b[c * 4 + 1]; var b2 = b[c * 4 + 2]; var b3 = b[c * 4 + 3];
            outM[c * 4] = a[0] * b0 + a[4] * b1 + a[8] * b2 + a[12] * b3;
            outM[c * 4 + 1] = a[1] * b0 + a[5] * b1 + a[9] * b2 + a[13] * b3;
            outM[c * 4 + 2] = a[2] * b0 + a[6] * b1 + a[10] * b2 + a[14] * b3;
            outM[c * 4 + 3] = a[3] * b0 + a[7] * b1 + a[11] * b2 + a[15] * b3;
        }
        return outM;
    }

    public static Mat4? Invert4(Mat4 m, Mat4? output = null)
    {
        var a00 = m[0]; var a01 = m[1]; var a02 = m[2]; var a03 = m[3];
        var a10 = m[4]; var a11 = m[5]; var a12 = m[6]; var a13 = m[7];
        var a20 = m[8]; var a21 = m[9]; var a22 = m[10]; var a23 = m[11];
        var a30 = m[12]; var a31 = m[13]; var a32 = m[14]; var a33 = m[15];
        var b00 = a00 * a11 - a01 * a10; var b01 = a00 * a12 - a02 * a10;
        var b02 = a00 * a13 - a03 * a10; var b03 = a01 * a12 - a02 * a11;
        var b04 = a01 * a13 - a03 * a11; var b05 = a02 * a13 - a03 * a12;
        var b06 = a20 * a31 - a21 * a30; var b07 = a20 * a32 - a22 * a30;
        var b08 = a20 * a33 - a23 * a30; var b09 = a21 * a32 - a22 * a31;
        var b10 = a21 * a33 - a23 * a31; var b11 = a22 * a33 - a23 * a32;
        var det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
        if (det == 0 || double.IsNaN(det)) return null;
        det = 1 / det;
        var outM = output ?? new Mat4();
        outM[0] = (a11 * b11 - a12 * b10 + a13 * b09) * det;
        outM[1] = (a02 * b10 - a01 * b11 - a03 * b09) * det;
        outM[2] = (a31 * b05 - a32 * b04 + a33 * b03) * det;
        outM[3] = (a22 * b04 - a21 * b05 - a23 * b03) * det;
        outM[4] = (a12 * b08 - a10 * b11 - a13 * b07) * det;
        outM[5] = (a00 * b11 - a02 * b08 + a03 * b07) * det;
        outM[6] = (a32 * b02 - a30 * b05 - a33 * b01) * det;
        outM[7] = (a20 * b05 - a22 * b02 + a23 * b01) * det;
        outM[8] = (a10 * b10 - a11 * b08 + a13 * b06) * det;
        outM[9] = (a01 * b08 - a00 * b10 - a03 * b06) * det;
        outM[10] = (a30 * b04 - a31 * b02 + a33 * b00) * det;
        outM[11] = (a21 * b02 - a20 * b04 - a23 * b00) * det;
        outM[12] = (a11 * b07 - a10 * b09 - a12 * b06) * det;
        outM[13] = (a00 * b09 - a01 * b07 + a02 * b06) * det;
        outM[14] = (a31 * b01 - a30 * b03 - a32 * b00) * det;
        outM[15] = (a20 * b03 - a21 * b01 + a22 * b00) * det;
        return outM;
    }

    public static Vec3 TransformPoint(Mat4 m, Vec3 p)
    {
        double x = p.X, y = p.Y, z = p.Z;
        var w = m[3] * x + m[7] * y + m[11] * z + m[15];
        if (w == 0 || double.IsNaN(w)) w = 1;
        return new Vec3(
            (m[0] * x + m[4] * y + m[8] * z + m[12]) / w,
            (m[1] * x + m[5] * y + m[9] * z + m[13]) / w,
            (m[2] * x + m[6] * y + m[10] * z + m[14]) / w);
    }

    public static Vec3 TransformDir(Mat4 m, Vec3 d) => new(
        m[0] * d.X + m[4] * d.Y + m[8] * d.Z,
        m[1] * d.X + m[5] * d.Y + m[9] * d.Z,
        m[2] * d.X + m[6] * d.Y + m[10] * d.Z);

    /// <summary>Rigid transform from a rotation (quaternion) and translation.</summary>
    public static Mat4 FromRotationTranslation(Quat q, Vec3 t, Mat4? output = null)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var x2 = x + x; var y2 = y + y; var z2 = z + z;
        var xx = x * x2; var xy = x * y2; var xz = x * z2;
        var yy = y * y2; var yz = y * z2; var zz = z * z2;
        var wx = w * x2; var wy = w * y2; var wz = w * z2;
        var outM = output ?? new Mat4();
        outM[0] = 1 - (yy + zz); outM[1] = xy + wz; outM[2] = xz - wy; outM[3] = 0;
        outM[4] = xy - wz; outM[5] = 1 - (xx + zz); outM[6] = yz + wx; outM[7] = 0;
        outM[8] = xz + wy; outM[9] = yz - wx; outM[10] = 1 - (xx + yy); outM[11] = 0;
        outM[12] = t.X; outM[13] = t.Y; outM[14] = t.Z; outM[15] = 1;
        return outM;
    }

    public static Mat4 Perspective(double fovy, double aspect, double near, double far)
    {
        var f = 1 / Math.Tan(fovy / 2);
        var m = new Mat4();
        m[0] = f / aspect;
        m[5] = f;
        m[10] = (far + near) / (near - far);
        m[11] = -1;
        m[14] = (2 * far * near) / (near - far);
        return m;
    }

    public static Mat4 Ortho(double l, double r, double b, double t, double n, double f)
    {
        var m = new Mat4();
        m[0] = 2 / (r - l);
        m[5] = 2 / (t - b);
        m[10] = -2 / (f - n);
        m[12] = -(r + l) / (r - l);
        m[13] = -(t + b) / (t - b);
        m[14] = -(f + n) / (f - n);
        m[15] = 1;
        return m;
    }

    public static float[] ToF32(Mat4 m, float[]? output = null)
    {
        var o = output ?? new float[16];
        for (var i = 0; i < 16; i++) o[i] = (float)m[i];
        return o;
    }

    // ---- Plane frames ----

    public static Frame FrameFrom(Vec3 o, Vec3 x, Vec3 n)
    {
        var nn = Normalize(n);
        var xx = Sub(x, Scale(nn, Dot(x, nn)));
        xx = Len(xx) < EPS ? Perpendicular(nn) : Normalize(xx);
        return new Frame(o, xx, Cross(nn, xx), nn);
    }

    public static Vec3 ToWorld(Frame f, Vec2 p) => new(
        f.O.X + f.X.X * p.X + f.Y.X * p.Y,
        f.O.Y + f.X.Y * p.X + f.Y.Y * p.Y,
        f.O.Z + f.X.Z * p.X + f.Y.Z * p.Y);

    public static Vec2 ToLocal(Frame f, Vec3 p)
    {
        var d = Sub(p, f.O);
        return new Vec2(Dot(d, f.X), Dot(d, f.Y));
    }

    /// <summary>Intersects a ray with a frame's plane; returns the local 2D point or null.</summary>
    public static Vec2? RayPlane(Frame f, Vec3 origin, Vec3 dir)
    {
        var denom = Dot(dir, f.N);
        if (Math.Abs(denom) < 1e-12) return null;
        var t = Dot(Sub(f.O, origin), f.N) / denom;
        return ToLocal(f, Add(origin, Scale(dir, t)));
    }

    public static void WriteArray(Utf8JsonWriter writer, Vec3 v)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(v.X);
        writer.WriteNumberValue(v.Y);
        writer.WriteNumberValue(v.Z);
        writer.WriteEndArray();
    }

    public static void WriteArray(Utf8JsonWriter writer, Vec2 v)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(v.X);
        writer.WriteNumberValue(v.Y);
        writer.WriteEndArray();
    }

    public static double? RayPlaneT(Frame f, Vec3 origin, Vec3 dir)
    {
        var denom = Dot(dir, f.N);
        if (Math.Abs(denom) < 1e-12) return null;
        return Dot(Sub(f.O, origin), f.N) / denom;
    }
}

/// <summary>JSON converters for the vector value types (arrays, as in the JS documents).</summary>
public sealed class Vec2JsonConverter : JsonConverter<Vec2>
{
    public override Vec2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("vec2: expected array");
        reader.Read(); var x = reader.GetDouble();
        reader.Read(); var y = reader.GetDouble();
        reader.Read();
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("vec2: expected [x, y]");
        return new Vec2(x, y);
    }
    public override void Write(Utf8JsonWriter writer, Vec2 value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteEndArray();
    }
}

public sealed class Vec3JsonConverter : JsonConverter<Vec3>
{
    public override Vec3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("vec3: expected array");
        reader.Read(); var x = reader.GetDouble();
        reader.Read(); var y = reader.GetDouble();
        reader.Read(); var z = reader.GetDouble();
        reader.Read();
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("vec3: expected [x, y, z]");
        return new Vec3(x, y, z);
    }
    public override void Write(Utf8JsonWriter writer, Vec3 value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteEndArray();
    }
}

public sealed class QuatJsonConverter : JsonConverter<Quat>
{
    public override Quat Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("quat: expected array");
        reader.Read(); var x = reader.GetDouble();
        reader.Read(); var y = reader.GetDouble();
        reader.Read(); var z = reader.GetDouble();
        reader.Read(); var w = reader.GetDouble();
        reader.Read();
        if (reader.TokenType != JsonTokenType.EndArray) throw new JsonException("quat: expected [x, y, z, w]");
        return new Quat(x, y, z, w);
    }
    public override void Write(Utf8JsonWriter writer, Quat value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.X);
        writer.WriteNumberValue(value.Y);
        writer.WriteNumberValue(value.Z);
        writer.WriteNumberValue(value.W);
        writer.WriteEndArray();
    }
}
