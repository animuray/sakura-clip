using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SakuraClip;

// Узнаёт убийства и смерти в Valorant по записываемой картинке. В игру не вмешивается: смотрит только на готовый кадр.
// Модель (valorant.bin) обучена на клипах пользователя; учебные скрипты лежат в tools\valorant

// Маленькая свёрточная сеть: свёртки 3x3 с ReLU, в конце один слой с softmax
sealed class Net
{
    sealed record Conv(int In, int Out, int Stride, float[] W, float[] B);
    readonly int h, w, fin, fout; readonly Conv[] conv; readonly float[] lw, lb;
    public int Bytes => h * w * 3;
    Net(BinaryReader r)
    {
        h = r.ReadInt32(); w = r.ReadInt32(); conv = new Conv[r.ReadInt32()];
        float[] F(int n) => MemoryMarshal.Cast<byte, float>(r.ReadBytes(n * 4)).ToArray();
        for (int i = 0; i < conv.Length; i++) { int a = r.ReadInt32(), b = r.ReadInt32(), s = r.ReadInt32(); conv[i] = new(a, b, s, F(a * b * 9), F(b)); }
        fin = r.ReadInt32(); fout = r.ReadInt32(); lw = F(fin * fout); lb = F(fout);
    }
    public static Net[] Load(Stream s) { using var r = new BinaryReader(s); if (r.ReadUInt32() != 0x31564B53) throw new InvalidDataException("valorant.bin"); return [new(r), new(r), new(r)]; }   // SKV1

    public float[] Run(ReadOnlySpan<byte> bgr)
    {
        int ch = 3, ih = h, iw = w; var x = new float[ch * ih * iw]; for (int i = 0, p = 0; p < ih * iw; p++) for (int c = 0; c < 3; c++) x[c * ih * iw + p] = bgr[i++] / 255f - .5f;
        foreach (var k in conv)
        {
            int pw = iw + 2, ph = ih + 2; var pad = new float[ch * pw * ph]; for (int c = 0; c < ch; c++) for (int y = 0; y < ih; y++) Array.Copy(x, (c * ih + y) * iw, pad, (c * ph + y + 1) * pw + 1, iw);
            int oh = (ih + k.Stride - 1) / k.Stride, ow = (iw + k.Stride - 1) / k.Stride; var o = new float[k.Out * oh * ow];
            for (int q = 0; q < k.Out; q++)
            {
                var d = o.AsSpan(q * oh * ow, oh * ow); d.Fill(k.B[q]);
                for (int c = 0; c < ch; c++)
                {
                    var g = k.W.AsSpan((q * ch + c) * 9, 9); float a0 = g[0], a1 = g[1], a2 = g[2], b0 = g[3], b1 = g[4], b2 = g[5], c0 = g[6], c1 = g[7], c2 = g[8];
                    for (int y = 0; y < oh; y++)
                    {
                        int s = (c * ph + y * k.Stride) * pw; var r0 = pad.AsSpan(s, pw); var r1 = pad.AsSpan(s + pw, pw); var r2 = pad.AsSpan(s + 2 * pw, pw); var row = d.Slice(y * ow, ow); int i = 0;
                        if (k.Stride == 1) for (int n = Vector<float>.Count; i + n <= ow; i += n)
                            (new Vector<float>(row[i..]) + new Vector<float>(r0[i..]) * a0 + new Vector<float>(r0[(i + 1)..]) * a1 + new Vector<float>(r0[(i + 2)..]) * a2 + new Vector<float>(r1[i..]) * b0 + new Vector<float>(r1[(i + 1)..]) * b1 + new Vector<float>(r1[(i + 2)..]) * b2 + new Vector<float>(r2[i..]) * c0 + new Vector<float>(r2[(i + 1)..]) * c1 + new Vector<float>(r2[(i + 2)..]) * c2).CopyTo(row[i..]);
                        for (; i < ow; i++) { int j = i * k.Stride; row[i] += r0[j] * a0 + r0[j + 1] * a1 + r0[j + 2] * a2 + r1[j] * b0 + r1[j + 1] * b1 + r1[j + 2] * b2 + r2[j] * c0 + r2[j + 1] * c1 + r2[j + 2] * c2; }
                    }
                }
                for (int i = 0; i < d.Length; i++) if (d[i] < 0) d[i] = 0;
            }
            x = o; ch = k.Out; ih = oh; iw = ow;
        }
        var z = new float[fout]; float m = float.MinValue, sum = 0; for (int q = 0; q < fout; q++) { float v = lb[q]; for (int i = 0; i < fin; i++) v += x[i] * lw[q * fin + i]; z[q] = v; m = Math.Max(m, v); }
        for (int q = 0; q < fout; q++) sum += z[q] = MathF.Exp(z[q] - m); for (int q = 0; q < fout; q++) z[q] /= sum; return z;
    }
}

// Складывает отдельные кадры в события. Время t в секундах
sealed class ValorantReader(Net[] nets)
{
    public const int Badge = 64 * 64 * 3, Panel = 60 * 40 * 3, Card = 96 * 32 * 3, Bytes = Badge + Panel + Card;
    sealed class Run { public double T, Seen; public int N; public float Sum; public readonly double[] A = new double[5]; public bool Own, Intro, Told, Done; }
    Run? run; bool dead; double deadAt = -99, deadFrom = -99, clearFrom = -99, menuAt = -99, panelAt = -99, prevAt = -99, holdFrom = -99; int prev;
    public Action<double>? Started;        // убийство видно, номер ещё неизвестен
    public Action<double, int>? Killed;    // номер убийства в раунде: 1..5
    public Action<double>? Died;

    public void Frame(double t, ReadOnlySpan<byte> px)
    {
        var p = nets[0].Run(px[..Badge]); var r = nets[1].Run(px.Slice(Badge, Panel)); var l = nets[2].Run(px.Slice(Badge + Panel, Card));   // значок; отчёт о бое справа; карточка товарища слева
        bool panel = r[1] > .5f, off = panel || l[1] > .5f, menu = r[2] > .5f || l[2] > .5f;
        if (menu) menuAt = t;
        if (off) { if (deadFrom < 0) deadFrom = t; clearFrom = -99; } else { deadFrom = -99; if (!menu && clearFrom < 0) clearFrom = t; }
        if (off && !dead && t - deadFrom >= .35)
        {
            dead = true; deadAt = deadFrom;
            // отчёт возвращается и после магазина, и по клавише: это не новая смерть
            if (panel && deadAt - menuAt > 1.6 && deadAt - panelAt > 6 && deadAt > 1) { Died?.Invoke(deadAt); prev = 0; }
        }
        else if (dead && clearFrom >= 0 && t - clearFrom >= 1) dead = false;
        if (panel && dead) panelAt = t;

        float s = 1 - p[0];
        if (s > .5f)
        {
            double five = 0; for (int i = 1; i < 6; i++) five += p[i]; bool intro = p[6] > .5f, jump = false; double age = run == null ? 0 : t - run.T;
            bool again = run != null && age > .55 && intro && !run.Intro;   // анимация началась заново: ещё одно убийство
            if (run != null && !intro && age > 1 && run.A.Sum() > 1.6)
            {
                int m = Best(run.A); bool up = m < 4 && p[m + 2] / five > .7; if (!up) holdFrom = -99; else if (holdFrom < 0) holdFrom = t;
                jump = up && t - holdFrom >= .55;
            }
            if (run == null || again || jump || t - run.Seen > 1) { double at = jump ? holdFrom : t; Close(); holdFrom = -99; run = new Run { T = at, Own = !dead || t - deadAt < 1.2 }; }
            run.N++; run.Sum += s; run.Seen = t; run.Intro = intro;
            if (!intro && t - run.T >= .3) for (int i = 0; i < 5; i++) run.A[i] += p[i + 1] / five * (1 - p[6]);
            if (Real(run) && run.Own) { if (!run.Told) { run.Told = true; Started?.Invoke(run.T); } if (t - run.T >= 1.7) Finish(run); }
        }
        else if (run != null && t - run.Seen > 1) Close();
    }
    static bool Real(Run r) => r.N >= 4 && r.Sum / r.N > .6f;   // значок держится, а не мелькнул в одном кадре
    static int Best(double[] a) { int b = 0; for (int i = 1; i < a.Length; i++) if (a[i] > a[b]) b = i; return b; }
    void Finish(Run r)
    {
        if (r.Done) return; r.Done = true; int was = r.T - prevAt < 100 ? prev : 0; var q = new double[5];
        // обычно номер на один больше прошлого или снова первый; остальное только если картинка говорит это твёрдо или слежка началась посреди раунда
        for (int i = 0; i < 5; i++) q[i] = (r.A.Sum() > 0 ? Math.Log(r.A[i] + 1e-3) : 0) + (i == 0 || i == Math.Min(was, 4) || (was == 0 && r.T < 40) ? 0 : -2.5);
        prev = Best(q) + 1; prevAt = r.T; Killed?.Invoke(r.T, prev);
    }
    void Close() { if (run != null && run.Own && Real(run)) { if (!run.Told) Started?.Invoke(run.T); Finish(run); } run = null; }
    public void End() => Close();
}

// Пять раз в секунду берёт у движка маленькие кусочки записываемого кадра
sealed class ValorantEyes : IDisposable
{
    static Net[]? nets; volatile bool quit; readonly Recorder rec; readonly AutoClips clips; readonly Thread thread;
    public volatile bool On;
    internal static Net[] Nets() { if (nets != null) return nets; using var s = typeof(Net).Assembly.GetManifestResourceStream("valorant.bin")!; return nets = Net.Load(s); }
    public ValorantEyes(Recorder r, AutoClips c) { rec = r; clips = c; thread = new Thread(Loop) { IsBackground = true, Name = "Valorant", Priority = ThreadPriority.BelowNormal }; }
    public void Start() => thread.Start();
    public void Dispose() { quit = true; thread.Join(1000); }
    void Loop()
    {
        ValorantReader? v = null; var px = new byte[ValorantReader.Bytes]; DateTime t0 = default; int fails = 0; long frames = 0; double work = 0; var sw = new System.Diagnostics.Stopwatch();
        while (!quit)
        {
            var st = rec.State; bool want = On && st.Recording && st.IsGame && st.Source.Equals("VALORANT", StringComparison.OrdinalIgnoreCase);
            if (!want) { if (v != null) { v.End(); Log.Write($"Valorant: больше не слежу. Кадров {frames}, в среднем {(frames > 0 ? work / frames : 0):0.0} мс"); v = null; } Thread.Sleep(500); continue; }
            var began = DateTime.UtcNow;
            try
            {
                if (v == null) { t0 = began; frames = 0; work = 0; v = new ValorantReader(Nets()); clips.Watch(v, t0); Log.Write("Valorant: слежу за убийствами по картинке"); }
                var a = rec.GameArea; if (Engine.EngineLook(px, px.Length, a[0], a[1], a[2], a[3]) == 0) { sw.Restart(); v.Frame((began - t0).TotalSeconds, px); work += sw.Elapsed.TotalMilliseconds; frames++; }   // 1 = кадра ещё нет или видеокарта занята
            }
            catch (Exception e) { if (fails++ < 3) Log.Write("Valorant: кадр не разобран: " + e); Thread.Sleep(2000); }
            int rest = 200 - (int)(DateTime.UtcNow - began).TotalMilliseconds; if (rest > 0) Thread.Sleep(rest);
        }
    }
}

// Проверка готового кода на записанных кадрах: SAKURACLIP_VALTEST=папка. Обычная работа программы это не использует
static class ValorantTest
{
    public static void Run(string dir)
    {
        var o = new List<string>(); var n = ValorantEyes.Nets(); var f = File.ReadAllBytes(Path.Combine(dir, "ref.bin")); int one = ValorantReader.Bytes + 13 * 4; float worst = 0;
        for (int k = 0; k + one <= f.Length; k += one)
        {
            int a = k, z = 0; var want = MemoryMarshal.Cast<byte, float>(f.AsSpan(k + ValorantReader.Bytes, 52));
            foreach (var net in n) { foreach (var v in net.Run(f.AsSpan(a, net.Bytes))) worst = Math.Max(worst, Math.Abs(v - want[z++])); a += net.Bytes; }
        }
        o.Add($"# разница с обучением {worst:0.000000}"); var sw = System.Diagnostics.Stopwatch.StartNew(); long frames = 0; var folds = File.ReadAllLines(Path.Combine(dir, "folds.txt"));
        foreach (var p in Directory.GetFiles(Path.Combine(dir, "five"), "*.bin").Order())
        {
            int i = int.Parse(Path.GetFileNameWithoutExtension(p)); using var s = File.OpenRead(Path.Combine(dir, $"f{folds[i]}.bin")); var v = new ValorantReader(Net.Load(s)); var c = System.Globalization.CultureInfo.InvariantCulture;
            v.Killed = (t, k) => o.Add(string.Create(c, $"{i} {t:0.00} {k}")); v.Died = t => o.Add(string.Create(c, $"{i} {t:0.00} 0")); var b = File.ReadAllBytes(p);
            for (int k = 0; k + 8 + ValorantReader.Bytes <= b.Length; k += 8 + ValorantReader.Bytes) { v.Frame(BitConverter.ToDouble(b, k), b.AsSpan(k + 8, ValorantReader.Bytes)); frames++; }
            v.End();
        }
        o.Insert(1, $"# кадров {frames}, на кадр {sw.Elapsed.TotalMilliseconds / Math.Max(1, frames):0.00} мс"); File.WriteAllLines(Path.Combine(dir, "events.txt"), o);
    }
}
