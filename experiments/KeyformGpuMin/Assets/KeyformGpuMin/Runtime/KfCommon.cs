using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace KeyformGpuMin
{
    /// <summary>Double-precision 3-vector for the independent CPU reference.</summary>
    public struct D3
    {
        public double X, Y, Z;
        public D3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static D3 From(Vector3 v) => new D3(v.x, v.y, v.z);
        public static D3 operator +(D3 a, D3 b) => new D3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static D3 operator -(D3 a, D3 b) => new D3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static D3 operator *(double s, D3 a) => new D3(s * a.X, s * a.Y, s * a.Z);
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public double Dot(D3 o) => X * o.X + Y * o.Y + Z * o.Z;
        public D3 Cross(D3 o) => new D3(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
        public Vector3 ToVector3() => new Vector3((float)X, (float)Y, (float)Z);
    }

    /// <summary>Row-major double 4x4 (column-vector convention, same as Unity's Matrix4x4).</summary>
    public struct DMat
    {
        public double[] M; // 16, row-major

        public static DMat From(Matrix4x4 m)
        {
            var r = new DMat { M = new double[16] };
            for (int i = 0; i < 4; ++i) for (int j = 0; j < 4; ++j) r.M[i * 4 + j] = m[i, j];
            return r;
        }

        public static DMat Zero() => new DMat { M = new double[16] };

        public static DMat operator *(DMat a, DMat b)
        {
            var r = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                {
                    double s = 0;
                    for (int k = 0; k < 4; ++k) s += a.M[i * 4 + k] * b.M[k * 4 + j];
                    r.M[i * 4 + j] = s;
                }
            return r;
        }

        public void AddScaled(DMat b, double w) { for (int i = 0; i < 16; ++i) M[i] += w * b.M[i]; }

        public D3 Point(D3 p) => new D3(M[0] * p.X + M[1] * p.Y + M[2] * p.Z + M[3], M[4] * p.X + M[5] * p.Y + M[6] * p.Z + M[7],
            M[8] * p.X + M[9] * p.Y + M[10] * p.Z + M[11]);

        public D3 Vector(D3 p) => new D3(M[0] * p.X + M[1] * p.Y + M[2] * p.Z, M[4] * p.X + M[5] * p.Y + M[6] * p.Z,
            M[8] * p.X + M[9] * p.Y + M[10] * p.Z);

        public D3 Column(int c) => new D3(M[c], M[4 + c], M[8 + c]);

        /// <summary>Inverse of an affine matrix (last row 0 0 0 1).</summary>
        public DMat AffineInverse()
        {
            double a = M[0], b = M[1], c = M[2], d = M[4], e = M[5], f = M[6], g = M[8], h = M[9], i = M[10];
            double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
            double det = a * A + b * B + c * C;
            if (Math.Abs(det) < 1e-300) throw new InvalidOperationException("singular affine matrix");
            var r = Zero();
            r.M[0] = A / det; r.M[1] = -(b * i - c * h) / det; r.M[2] = (b * f - c * e) / det;
            r.M[4] = B / det; r.M[5] = (a * i - c * g) / det; r.M[6] = -(a * f - c * d) / det;
            r.M[8] = C / det; r.M[9] = -(a * h - b * g) / det; r.M[10] = (a * e - b * d) / det;
            D3 t = new D3(M[3], M[7], M[11]);
            D3 it = r.Vector(t);
            r.M[3] = -it.X; r.M[7] = -it.Y; r.M[11] = -it.Z; r.M[15] = 1;
            return r;
        }

        public double Det3() => M[0] * (M[5] * M[10] - M[6] * M[9]) - M[1] * (M[4] * M[10] - M[6] * M[8]) + M[2] * (M[4] * M[9] - M[5] * M[8]);

        public static DMat Trs(Vector3 t, Quaternion r) => From(Matrix4x4.TRS(t, r, Vector3.one));

        public double MaxAbsDiff(DMat o)
        {
            double m = 0;
            for (int i = 0; i < 16; ++i) m = Math.Max(m, Math.Abs(M[i] - o.M[i]));
            return m;
        }
    }

    /// <summary>Small CSV writer with invariant formatting.</summary>
    public sealed class Csv
    {
        private readonly StringBuilder sb = new StringBuilder();
        private readonly string path;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public Csv(string path, string header) { this.path = path; sb.Append(header).Append('\n'); }

        public void Row(params object[] cells)
        {
            for (int i = 0; i < cells.Length; ++i)
            {
                if (i > 0) sb.Append(',');
                object c = cells[i];
                if (c is double d) sb.Append(double.IsNaN(d) ? "nan" : d.ToString("G9", Inv));
                else if (c is float f) sb.Append(float.IsNaN(f) ? "nan" : f.ToString("G9", Inv));
                else sb.Append(Convert.ToString(c, Inv));
            }
            sb.Append('\n');
        }

        public void Flush() { File.WriteAllText(path, sb.ToString()); }
    }

    public static class KfEnv
    {
        public static string Describe()
        {
            return "Unity " + Application.unityVersion + "; " + SystemInfo.operatingSystem + "; " + SystemInfo.graphicsDeviceName + " / " +
                   SystemInfo.graphicsDeviceType + " / " + SystemInfo.graphicsDeviceVersion + "; driver " + SystemInfo.graphicsDeviceVendor +
                   "; compute " + SystemInfo.supportsComputeShaders + "; max texture " + SystemInfo.maxTextureSize +
                   "; gpu recorder " + SystemInfo.supportsGpuRecorder + "; editor " + Application.isEditor;
        }

        public static string Arg(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i) if (args[i] == name) return args[i + 1];
            return fallback;
        }
    }
}
