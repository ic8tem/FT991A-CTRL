// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Dsp/DeepCw.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// Porting in C# del riferimento Python di DeepCW (github.com/e04/deepcw-engine, MIT, Copyright (c) 2026 e04)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace FT991A.Ctrl.Cw
{
    /// <summary>
    /// Modello DeepCW (rete neurale addestrata su CW e testo, uscita CTC). Ingresso: spettrogramma a 3200 Hz,
    /// FFT di 256 punti (righe da 12,5 Hz) ogni 48 campioni (15 ms), normalizzato sul rumore; uscita: una
    /// colonna di probabilità ogni 30 ms su 41 caratteri più il «vuoto».
    /// Il modello «narrow» guarda solo 3 righe (37,5 Hz) attorno al segnale: veloce e molto selettivo.
    /// </summary>
    public sealed class DeepCwModel : IDisposable
    {
        public const int SampleRate = 3200, FftLength = 256, HopLength = 48, OutputStride = 2;
        public const double BinHz = (double)SampleRate / FftLength;   // 12,5 Hz
        public static readonly string Chars = ",./0123456789?ABCDEFGHIJKLMNOPQRSTUVWXYZ ";
        public const int BlankIndex = 41, Classes = 42;

        private readonly InferenceSession _session;
        /// <summary>Righe di frequenza in ingresso (3 per «narrow», 65 per il modello largo).</summary>
        public int Bins { get; }
        public bool Narrow => Bins == 3;
        public string Path { get; }

        public DeepCwModel(string onnxPath, int bins) : this(File.ReadAllBytes(onnxPath), bins, onnxPath) { }

        public DeepCwModel(byte[] onnx, int bins, string name)
        {
            Path = name;
            Bins = bins;
            var so = new SessionOptions
            {
                IntraOpNumThreads = 1, InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };
            _session = new InferenceSession(onnx, so);
        }

        /// <summary>Cerca model_narrow.onnx (o model.onnx) nella cartella «models» accanto al programma; altrimenti usa il modello narrow interno.</summary>
        public static DeepCwModel? TryLoad(bool narrow = true, string? dir = null)
        {
            foreach (var d in new[] { dir, System.IO.Path.Combine(AppContext.BaseDirectory, "models"), AppContext.BaseDirectory, "models" })
            {
                if (string.IsNullOrEmpty(d)) continue;
                string p = System.IO.Path.Combine(d, narrow ? "model_narrow.onnx" : "model.onnx");
                if (File.Exists(p)) return new DeepCwModel(p, narrow ? 3 : 65);
            }
            if (!narrow) return null;
            using var rs = typeof(DeepCwModel).Assembly.GetManifestResourceStream("DeepCw.model_narrow.onnx");
            if (rs == null) return null;
            using var ms = new MemoryStream();
            rs.CopyTo(ms);
            return new DeepCwModel(ms.ToArray(), 3, "model_narrow.onnx (interno)");
        }

        /// <summary>Spettrogramma [frames × Bins] → logit [uscite × 42]. Thread-safe.</summary>
        public float[] Run(float[] spec, int frames, out int outFrames)
        {
            var input = new DenseTensor<float>(spec.AsMemory(0, frames * Bins), new[] { 1, 1, frames, Bins });
            using var res = _session.Run(new[] { NamedOnnxValue.CreateFromTensor("spectrogram", input) });
            var t = (DenseTensor<float>)res[0].AsTensor<float>();
            outFrames = t.Dimensions[1];
            return t.Buffer.ToArray();
        }

        public void Dispose() => _session.Dispose();
    }

    /// <summary>Un carattere decodificato e il suo istante (secondi dall'inizio del flusso).</summary>
    public readonly record struct DeepCwChar(string Text, double Seconds);

    /// <summary>
    /// Decodifica continua di un segnale con DeepCW: tiene gli ultimi 12 s di audio a 3200 Hz, ogni passo
    /// (0,5 s) fa girare il modello sulla finestra e cuce le probabilità con le finestre precedenti; il testo
    /// esce quando è ormai stabile (circa 2 s di ritardo).
    /// </summary>
    public sealed class DeepCwStream
    {
        private const double MaxSegmentSeconds = 12, MinPendingSeconds = 2;
        private readonly DeepCwModel _model;
        private readonly Stitcher _st = new();
        private float[] _buf = new float[DeepCwModel.SampleRate * 20];
        private long _total;            // campioni ricevuti
        private long _nextEnd;
        private double _target;
        private readonly int _stepSamples;
        private readonly StringBuilder _transcript = new();

        /// <summary>Frequenza audio del segnale da decodificare (Hz, a 3200 Hz di campionamento).</summary>
        public double TargetHz
        {
            get => _target;
            set { if (Math.Abs(value - _target) > 0.01) { _target = value; _tablesFor = double.NaN; } }
        }
        /// <summary>Metà banda usata dal modello largo (Hz); il «narrow» usa sempre 3 righe.</summary>
        public double HalfWidthHz { get; set; } = 25;
        public event Action<string>? Text;
        public event Action<IReadOnlyList<DeepCwChar>>? CharsDecoded;
        public double StepSeconds { get; }
        /// <summary>Tempo di calcolo dell'ultimo passo (ms).</summary>
        public double LastRunMs { get; private set; }
        public long SamplesIn => _total;

        public DeepCwStream(DeepCwModel model, double targetHz = 800, double stepSeconds = 0.5)
        {
            _model = model;
            TargetHz = targetHz;
            StepSeconds = stepSeconds;
            _stepSamples = (int)(stepSeconds * DeepCwModel.SampleRate);
            _nextEnd = (long)(MinPendingSeconds * DeepCwModel.SampleRate);
        }

        public void Reset()
        {
            _st.Reset();
            _total = 0;
            _nextEnd = (long)(MinPendingSeconds * DeepCwModel.SampleRate);
            _transcript.Clear();
        }

        /// <summary>Audio a 3200 Hz.</summary>
        public void Process(ReadOnlySpan<float> x)
        {
            foreach (float v in x)
            {
                _buf[_total % _buf.Length] = v;
                _total++;
                if (_total >= _nextEnd)
                {
                    RunWindow(_st.WindowStartFrame(_total), _total, false);
                    _nextEnd += _stepSamples;
                }
            }
        }

        /// <summary>Decodifica quel che resta (fine di un file).</summary>
        public void Flush()
        {
            while (true)
            {
                int start = _st.ContextStartFrame;
                long end = Math.Min(_total, (long)start * Stitcher.Hop + Stitcher.MaxSegmentSamples);
                bool final = end >= _total;
                RunWindow(start, end, final);
                if (final) return;
            }
        }

        private (string text, List<DeepCwChar> chars) _pendingNow = ("", new());
        /// <summary>
        /// Testo provvisorio degli ultimi 2 s (sostituisce il precedente): si mostra subito in grigio e diventa
        /// definitivo con <see cref="Text"/>. Lettere con il loro istante per la cascata.
        /// </summary>
        public event Action<string, IReadOnlyList<DeepCwChar>>? PendingChanged;

        private bool _pendingFire;

        private void RunWindow(int startFrame, long endSample, bool final)
        {
            RunWindowCore(startFrame, endSample, final);
            if (_pendingFire)
            {
                _pendingFire = false;
                try { PendingChanged?.Invoke(_pendingNow.text, _pendingNow.chars); } catch { }
            }
        }

        private void RunWindowCore(int startFrame, long endSample, bool final)
        {
            long startSample = (long)startFrame * Stitcher.Hop;
            startSample = Math.Max(startSample, _total - _buf.Length + 1);
            int len = (int)(endSample - startSample);
            if (len <= DeepCwModel.FftLength) return;
            var seg = new float[len];
            for (int i = 0; i < len; i++) seg[i] = _buf[(startSample + i) % _buf.Length];
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var spec = Spectrogram(seg, out int frames);
            var logits = _model.Run(spec, frames, out int outFrames);
            LastRunMs = sw.Elapsed.TotalMilliseconds;
            _st.AddWindow((int)(startSample / Stitcher.Hop), logits, outFrames, final);
            var (text, spans, prepend) = _st.Take(final);
            if (PendingChanged != null)
            {
                string pend = _st.PendingText;
                var pl = new List<DeepCwChar>();
                foreach (var sp in _st.Pending) if (sp.Char != ' ') pl.Add(new DeepCwChar(sp.Char.ToString(), (double)sp.Start * Stitcher.Hop / DeepCwModel.SampleRate));
                _pendingNow = (pend, pl);
                _pendingFire = true;   // parte dopo Text: l'interfaccia aggiunge il definitivo, poi sostituisce il provvisorio
            }
            if (string.IsNullOrEmpty(text)) return;
            string s = (prepend && _transcript.Length > 0 ? " " : "") + text;
            _transcript.Append(s);
            try { Text?.Invoke(s); } catch { }
            if (CharsDecoded != null)
            {
                var list = new List<DeepCwChar>(spans.Count);
                foreach (var sp in spans)
                    if (sp.Char != ' ') list.Add(new DeepCwChar(sp.Char.ToString(), (double)sp.Start * Stitcher.Hop / DeepCwModel.SampleRate));
                try { CharsDecoded.Invoke(list); } catch { }
            }
        }

        // tabelle della DFT sulle righe del modello (finestra di Hann periodica già moltiplicata)
        private double _tablesFor = double.NaN;
        private float[] _cos = Array.Empty<float>(), _sin = Array.Empty<float>();
        private int[] _rowIndex = Array.Empty<int>();

        private void Tables()
        {
            if (_tablesFor == _target) return;
            int bins = _model.Bins, center = bins / 2;
            int half = _model.Narrow ? center : Math.Min(center, (int)Math.Ceiling(HalfWidthHz / DeepCwModel.BinHz));
            int rows = 2 * half + 1;
            const int N = DeepCwModel.FftLength;
            _cos = new float[rows * N]; _sin = new float[rows * N]; _rowIndex = new int[rows];
            for (int r = 0; r < rows; r++)
            {
                int d = r - half;
                _rowIndex[r] = center + d;
                double f = _target + d * DeepCwModel.BinHz;
                double w = 2 * Math.PI * f / DeepCwModel.SampleRate;
                for (int n = 0; n < N; n++)
                {
                    double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / N);
                    _cos[r * N + n] = (float)(win * Math.Cos(w * n));
                    _sin[r * N + n] = (float)(win * Math.Sin(w * n));
                }
            }
            _tablesFor = _target;
        }

        internal float[] RawCenter(float[] audio)
        {
            Tables();
            const int N = DeepCwModel.FftLength, H = DeepCwModel.HopLength;
            int frames = (audio.Length - N) / H, r = _rowIndex.Length / 2;
            var m = new float[frames];
            for (int t = 0; t < frames; t++)
            {
                float re = 0, im = 0;
                for (int n = 0; n < N; n++) { float v = audio[t * H + n]; re += v * _cos[r * N + n]; im += v * _sin[r * N + n]; }
                m[t] = MathF.Sqrt(re * re + im * im);
            }
            return m;
        }

        /// <summary>Spettrogramma centrato (bordo riflesso) e normalizzato come «noise_q90_log1p».</summary>
        internal float[] Spectrogram(float[] audio, out int frames)
        {
            Tables();
            const int N = DeepCwModel.FftLength, H = DeepCwModel.HopLength, pad = N / 2;
            int len = audio.Length;
            var p = new float[len + 2 * pad];
            for (int i = 0; i < pad; i++)
            {
                p[i] = audio[Math.Min(len - 1, pad - i)];
                p[pad + len + i] = audio[Math.Max(0, len - 2 - i)];
            }
            Array.Copy(audio, 0, p, pad, len);
            frames = 1 + (p.Length - N) / H;
            int bins = _model.Bins, rows = _rowIndex.Length;
            var spec = new float[frames * bins];
            var populated = new float[frames * rows];
            for (int t = 0; t < frames; t++)
            {
                int o = t * H;
                for (int r = 0; r < rows; r++)
                {
                    float re = 0, im = 0;
                    int b = r * N;
                    for (int n = 0; n < N; n++) { float v = p[o + n]; re += v * _cos[b + n]; im += v * _sin[b + n]; }
                    float m = MathF.Sqrt(re * re + im * im);
                    spec[t * bins + _rowIndex[r]] = m;
                    populated[t * rows + r] = m;
                }
            }
            Array.Sort(populated);
            const double q = 0.9;
            double rayleigh = Math.Sqrt(-2 * Math.Log(1 - q));
            double noise = Math.Max(Math.Max(populated[(int)Math.Floor(q * (populated.Length - 1))] / rayleigh,
                                             populated[^1] * 1e-3), 1e-5);
            float inv = (float)(1 / noise);
            for (int i = 0; i < spec.Length; i++) spec[i] = MathF.Log(1 + spec[i] * inv);
            return spec;
        }

        // ---------------------------------------------------------------------------------------------
        /// <summary>Cucitura delle probabilità delle finestre sovrapposte e decodifica CTC (come PosteriorStitcher).</summary>
        internal sealed class Stitcher
        {
            public const int Hop = DeepCwModel.HopLength * DeepCwModel.OutputStride;   // 96 campioni = 30 ms
            public const double Fps = (double)DeepCwModel.SampleRate / Hop;
            public static readonly int MaxSegmentSamples = (int)(MaxSegmentSeconds * DeepCwModel.SampleRate);
            private static readonly int LeftContext = (int)Math.Round(4.0 * Fps), FreezeGuard = (int)Math.Round(2.0 * Fps);
            private static readonly int WordBoundary = (int)Math.Ceiling(134.0 / DeepCwModel.OutputStride);
            private const int C = DeepCwModel.Classes, Blank = DeepCwModel.BlankIndex, Space = 40;

            private int _rowBase;
            private readonly List<float[]> _sums = new();
            private readonly List<float> _weights = new();
            private int _covered, _frozen, _committed;
            private int _prevSym;   // 0 nessuno, 1 carattere, 2 spazio
            private int _blankFrames;
            private bool _hasText;

            public void Reset()
            {
                _rowBase = 0; _sums.Clear(); _weights.Clear();
                _covered = _frozen = _committed = 0; _prevSym = 0; _blankFrames = 0; _hasText = false;
            }

            public int ContextStartFrame => Math.Max(0, _frozen - LeftContext);
            public int WindowStartFrame(long endSample) =>
                Math.Max(ContextStartFrame, (int)Math.Ceiling((endSample - MaxSegmentSamples) / (double)Hop));

            private static double Smooth(double v) { double t = Math.Clamp(v, 0, 1); return t * t * (3 - 2 * t); }

            private static void LogSoftmax(float[] a, int o)
            {
                float mx = float.NegativeInfinity;
                for (int c = 0; c < C; c++) mx = Math.Max(mx, a[o + c]);
                double s = 0;
                for (int c = 0; c < C; c++) s += Math.Exp(a[o + c] - mx);
                float l = mx + (float)Math.Log(s);
                for (int c = 0; c < C; c++) a[o + c] -= l;
            }

            public void AddWindow(int start, float[] logits, int T, bool final)
            {
                if (T <= 0) { if (final) _frozen = _covered; return; }
                int end = start + T;
                while (_rowBase + _weights.Count < end) { _sums.Add(new float[C]); _weights.Add(0); }
                var lp = (float[])logits.Clone();
                for (int t = 0; t < T; t++) LogSoftmax(lp, t * C);
                // dilatazione di un passo: ogni carattere vale anche nelle colonne vicine (il vuoto no)
                var dl = new float[T * C];
                for (int t = 0; t < T; t++)
                    for (int c = 0; c < C; c++)
                    {
                        float v = lp[t * C + c];
                        if (c != Blank)
                        {
                            if (t > 0) v = Math.Max(v, lp[(t - 1) * C + c]);
                            if (t + 1 < T) v = Math.Max(v, lp[(t + 1) * C + c]);
                        }
                        dl[t * C + c] = v;
                    }
                for (int t = 0; t < T; t++) LogSoftmax(dl, t * C);
                for (int f = Math.Max(0, _frozen - start); f < T; f++)
                {
                    double left = start == 0 ? double.PositiveInfinity : f / Fps;
                    double right = final ? double.PositiveInfinity : (T - 1 - f) / Fps;
                    float w = (float)Math.Max(1e-3, Smooth(left / 2.0) * Smooth(right / 1.0));
                    int row = start + f - _rowBase;
                    if (row < 0) continue;
                    var s = _sums[row];
                    for (int c = 0; c < C; c++) s[c] += w * dl[f * C + c];
                    _weights[row] += w;
                }
                _covered = Math.Max(_covered, end);
                _frozen = final ? _covered : Math.Max(_frozen, end - FreezeGuard);
            }

            public readonly record struct Span(char Char, int Start, int End);
            public readonly List<Span> Pending = new();
            public string PendingText = "";

            public (string text, List<Span> spans, bool prepend) Take(bool final)
            {
                int start = _committed;
                int n = _covered - start;
                if (n <= 0) return ("", new List<Span>(), false);
                bool startsWord = !_hasText || _prevSym == 2;
                // punteggi e massimo per colonna
                var argmax = new int[n];
                for (int i = 0; i < n; i++)
                {
                    int row = start + i - _rowBase;
                    float w = row >= 0 && row < _weights.Count ? _weights[row] : 0;
                    if (w <= 0) { argmax[i] = Blank; continue; }
                    var s = _sums[row];
                    int best = 0; float bv = float.NegativeInfinity;
                    for (int c = 0; c < C; c++) { float v = s[c] / w; if (v > bv) { bv = v; best = c; } }
                    argmax[i] = best;
                }
                var idx = (int[])argmax.Clone();
                // lunghe pause senza caratteri = spazio tra parole
                int previous = _prevSym == 1 ? -2 : _prevSym == 2 ? Space : -1;
                for (int f = 0; f < n;)
                {
                    if (idx[f] != Blank) { previous = idx[f]; f++; continue; }
                    int rs = f;
                    while (f < n && idx[f] == Blank) f++;
                    int following = f < n ? idx[f] : -1;
                    int runLen = f - rs + (rs == 0 ? _blankFrames : 0);
                    if (runLen >= WordBoundary && previous != -1 && previous != Space && following >= 0 && following != Space)
                        for (int k = rs; k < f; k++) idx[k] = Space;
                }
                var spans = new List<Span>();
                int prevIndex = -1, active = -1;
                for (int f = 0; f < n; f++)
                {
                    int c = idx[f];
                    if (c == Blank) { prevIndex = -1; active = -1; continue; }
                    if (c == prevIndex) { if (active >= 0) spans[active] = spans[active] with { End = start + f }; continue; }
                    prevIndex = c;
                    if (c >= DeepCwModel.Chars.Length) { active = -1; continue; }
                    spans.Add(new Span(DeepCwModel.Chars[c], start + f, start + f));
                    active = spans.Count - 1;
                }
                long limit = final ? long.MaxValue : _frozen;
                int cc = 0;
                for (int i = 0; i < spans.Count; i++)
                {
                    if (spans[i].End + 1 >= limit) break;
                    if (spans[i].Char != ' ') cc = i + 1;
                }
                string text = ""; bool prepend = false;
                var committed = spans.GetRange(0, cc);
                if (cc > 0)
                {
                    (text, prepend) = LaneText(committed, startsWord);
                    _hasText = true;
                    _committed = spans[cc - 1].End + 1;
                    _prevSym = 1; _blankFrames = 0;
                }
                long nextStart = long.MaxValue;
                for (int i = cc; i < spans.Count; i++) if (spans[i].Char != ' ') { nextStart = spans[i].Start; break; }
                long release = Math.Min(final ? _covered : _frozen, nextStart) - 1;
                int ps = _prevSym, bf = _blankFrames;
                for (long f = _committed; f < release; f++)
                {
                    if (argmax[f - start] == Space) { ps = 2; bf = 0; } else bf++;
                }
                if (release > _committed) { _prevSym = ps; _blankFrames = bf; _committed = (int)release; }
                int drop = Math.Min(_committed - _rowBase, _weights.Count);
                if (drop > 0) { _sums.RemoveRange(0, drop); _weights.RemoveRange(0, drop); _rowBase += drop; }
                // testo ancora provvisorio (gli ultimi 2 s): si mostra subito, può ancora cambiare
                Pending.Clear();
                foreach (var sp in spans.GetRange(cc, spans.Count - cc)) if (sp.End >= _committed) Pending.Add(sp);
                var (pt, lead) = LaneText(Pending, _prevSym == 2);
                PendingText = lead && _hasText && pt.Length > 0 ? " " + pt : pt;
                return (text, committed, prepend);
            }

            private static (string, bool) LaneText(List<Span> spans, bool prepend)
            {
                var sb = new StringBuilder();
                bool lead = prepend, pending = false;
                foreach (var s in spans)
                {
                    if (s.Char == ' ') { if (sb.Length == 0) lead = true; else pending = true; continue; }
                    if (pending) { sb.Append(' '); pending = false; }
                    sb.Append(s.Char);
                }
                return (sb.ToString(), lead);
            }
        }
    }
}
