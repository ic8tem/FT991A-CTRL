// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Morse/MorseSynth.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

namespace FT991A.Ctrl.Cw
{
    /// <summary>
    /// Generatore di CW di prova: tono al pitch scelto con fronti a coseno rialzato, rumore bianco gaussiano
    /// e, se richiesto, irregolarità della manipolazione a mano (durate variate a caso).
    /// </summary>
    public sealed class MorseSynth
    {
        public int SampleRate { get; set; } = 8000;
        public double PitchHz { get; set; } = 600;
        public double Wpm { get; set; } = 20;
        /// <summary>Velocità dei caratteri con la spaziatura Farnsworth (0 = uguale a Wpm).</summary>
        public double CharWpm { get; set; }
        public double Amplitude { get; set; } = 0.5;
        /// <summary>Rapporto segnale/rumore in dB misurato in 500 Hz di banda; +∞ = senza rumore.</summary>
        public double SnrDb { get; set; } = double.PositiveInfinity;
        /// <summary>Irregolarità della manipolazione: deviazione standard relativa delle durate (0 = keyer elettronico, 0,15 = mano).</summary>
        public double Jitter { get; set; }
        /// <summary>Tempo di salita e discesa del tono in ms.</summary>
        public double RiseMs { get; set; } = 5;
        public double LeadInMs { get; set; } = 500;
        public double TailMs { get; set; } = 800;
        public int Seed { get; set; } = 1;
        /// <summary>Rapporto linea/punto (3 nel codice standard; a mano o con un bug va da 2 a 4).</summary>
        public double DashRatio { get; set; } = 3;
        /// <summary>Peso del keyer in frazioni di punto: si aggiunge ai segni e si toglie alle pause (0 = standard).</summary>
        public double Weight { get; set; }

        public float[] Generate(string text)
        {
            var rnd = new Random(Seed);
            double dot = 1200.0 / Wpm;
            double cdot = CharWpm > 0 ? 1200.0 / CharWpm : dot;
            // segmenti (acceso?, durata ms)
            var seg = new List<(bool on, double ms)> { (false, LeadInMs) };
            double J(double ms) => Jitter <= 0 ? ms : Math.Max(ms * 0.3, ms * (1 + Jitter * Gauss(rnd)));
            string sym = MorseCode.ToSymbols(text);
            // spaziatura: Farnsworth allunga solo le pause tra caratteri e parole
            double charGap = CharWpm > 0 ? 3 * dot : 3 * cdot, wordGap = CharWpm > 0 ? 7 * dot : 7 * cdot;
            double elem = CharWpm > 0 ? cdot : dot;
            double wt = Weight * elem;
            for (int i = 0; i < sym.Length; i++)
            {
                char c = sym[i];
                if (c == '.' || c == '-')
                {
                    if (i > 0 && (sym[i - 1] == '.' || sym[i - 1] == '-')) seg.Add((false, J(elem - wt)));
                    seg.Add((true, J((c == '.' ? elem : DashRatio * elem) + wt)));
                }
                else if (c == ' ')
                {
                    if (i + 1 < sym.Length && sym[i + 1] == '/') { seg.Add((false, J(wordGap - wt))); i += 2; }
                    else seg.Add((false, J(charGap - wt)));
                }
            }
            seg.Add((false, TailMs));

            double total = 0;
            foreach (var s in seg) total += s.ms;
            int n = (int)(total * SampleRate / 1000) + 1;
            var env = new double[n];
            double t0 = 0;
            int rise = Math.Max(1, (int)(RiseMs * SampleRate / 1000));
            foreach (var s in seg)
            {
                int a = (int)(t0 * SampleRate / 1000), b = Math.Min(n, (int)((t0 + s.ms) * SampleRate / 1000));
                if (s.on)
                    for (int k = a; k < b; k++)
                    {
                        double up = Math.Min(1, (k - a) / (double)rise), down = Math.Min(1, (b - k) / (double)rise);
                        double g = Math.Min(up, down);
                        env[k] = 0.5 - 0.5 * Math.Cos(Math.PI * g);
                    }
                t0 += s.ms;
            }
            // rumore: potenza in 500 Hz = potenza del tono / SNR
            double sigPow = Amplitude * Amplitude / 2;
            double noiseStd = double.IsPositiveInfinity(SnrDb) ? 0
                : Math.Sqrt(sigPow / Math.Pow(10, SnrDb / 10) * (SampleRate / 2.0) / 500.0);
            var x = new float[n];
            double w = 2 * Math.PI * PitchHz / SampleRate;
            for (int k = 0; k < n; k++)
                x[k] = (float)(Amplitude * env[k] * Math.Sin(w * k) + (noiseStd > 0 ? noiseStd * Gauss(rnd) : 0));
            LastEnvelope = env;
            return x;
        }

        /// <summary>Inviluppo (0..1) dell'ultimo segnale generato, alla frequenza di campionamento.</summary>
        public double[] LastEnvelope { get; private set; } = Array.Empty<double>();

        /// <summary>
        /// Aggiunge a un segnale IQ (I e Q alternati) il CW di <paramref name="text"/> a <paramref name="offsetHz"/>
        /// dal centro, a partire da <paramref name="startMs"/>. Il rumore non si aggiunge qui (vedi <see cref="AddNoise"/>).
        /// </summary>
        public void AddToIq(float[] iq, string text, double offsetHz, double startMs = 0)
        {
            double snr = SnrDb; SnrDb = double.PositiveInfinity;
            Generate(text);
            SnrDb = snr;
            var env = LastEnvelope;
            int pairs = iq.Length / 2, start = (int)(startMs * SampleRate / 1000);
            double w = 2 * Math.PI * offsetHz / SampleRate, ph = new Random(Seed).NextDouble() * 6.28;
            for (int k = 0; k < env.Length && start + k < pairs; k++)
            {
                if (env[k] == 0) continue;
                double a = Amplitude * env[k], p = ph + w * (start + k);
                iq[2 * (start + k)] += (float)(a * Math.Cos(p));
                iq[2 * (start + k) + 1] += (float)(a * Math.Sin(p));
            }
        }

        /// <summary>Rumore gaussiano complesso: densità tale che un tono di ampiezza <paramref name="refAmplitude"/> abbia <paramref name="snrDb"/> in 500 Hz.</summary>
        public static void AddNoise(float[] iq, int sampleRate, double refAmplitude, double snrDb, int seed = 99)
        {
            var rnd = new Random(seed);
            double sigPow = refAmplitude * refAmplitude;            // tono complesso
            double noisePow = sigPow / Math.Pow(10, snrDb / 10) * sampleRate / 500.0;
            double std = Math.Sqrt(noisePow / 2);
            for (int i = 0; i < iq.Length; i++) iq[i] += (float)(std * Gauss(rnd));
        }

        private static double Gauss(Random r)
        {
            double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
    }
}
