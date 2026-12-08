// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Dsp/CwReceiver.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace FT991A.Ctrl.Cw
{
    /// <summary>
    /// Catena di ricezione: audio a qualunque frequenza di campionamento → 8 kHz → decodificatore classico
    /// (immediato, misura la velocità) e DeepCW (rete neurale, più preciso, circa 2 s di ritardo),
    /// spettro per la cascata, pitch letto dalla radio (FT-991A: comando KP) e aggancio al segnale più vicino.
    /// </summary>
    public sealed class CwReceiver
    {
        public const int Rate = 8000;
        private StreamResampler? _rs;
        private readonly StreamResampler _rs3 = new(Rate, DeepCwModel.SampleRate);
        private readonly PitchTracker _tracker = new();
        private double _pitch;
        private double _width;

        public CwDecoder Decoder { get; }
        /// <summary>Decodificatore DeepCW (null se il modello non c'è).</summary>
        public DeepCwStream? Deep { get; }
        public Spectrum Spectrum { get; } = new();
        /// <summary>Riga dello spettro, già calcolata (thread dell'audio), con il suo istante in secondi.</summary>
        public event Action<float[], double>? SpectrumRow;
        /// <summary>Il decodificatore si è spostato su un'altra frequenza audio (aggancio automatico).</summary>
        public event Action<double>? PitchMoved;

        /// <summary>Aggancio automatico: il decodificatore segue il segnale più vicino entro ±SearchHz dal pitch.</summary>
        public bool AutoTrack { get; set; } = true;
        /// <summary>Banda del filtro adattata alla velocità (media mobile lunga mezzo punto, da 30 a 200 Hz).</summary>
        public bool AutoWidth { get; set; } = true;
        /// <summary>DeepCW acceso (se il modello è caricato).</summary>
        public bool UseDeep { get; set; } = true;
        /// <summary>Banda = WidthFactor × WPM / 1,2 (media mobile di circa 0,4 punti); tarata con «sunkey-cli bench».</summary>
        public static double WidthFactor = 2.5;
        /// <summary>Banda minima finché la velocità non è agganciata.</summary>
        public static double UnlockedWidth = 70;
        public double SearchHz { get => _tracker.SearchHz; set => _tracker.SearchHz = value; }
        /// <summary>Pitch impostato (Hz audio).</summary>
        public double PitchHz => _pitch;
        /// <summary>Frequenza audio su cui lavora il decodificatore (diversa dal pitch con l'aggancio automatico).</summary>
        public double DecodeHz { get; private set; }
        /// <summary>Secondi di audio ricevuti.</summary>
        public double Seconds => _samples / (double)Rate;
        private long _samples;

        private readonly float[] _rec = new float[Rate * 90];
        private int _recPos;

        /// <summary>Gli ultimi <paramref name="seconds"/> secondi di audio a 8 kHz (per registrare i casi difficili).</summary>
        public float[] LastAudio(double seconds)
        {
            lock (_rec)
            {
                int n = (int)Math.Min(_rec.Length, Math.Min(_samples, seconds * Rate));
                var a = new float[n];
                for (int i = 0; i < n; i++) a[i] = _rec[(_recPos - n + i + _rec.Length) % _rec.Length];
                return a;
            }
        }

        public CwReceiver(double pitchHz = 600, double widthHz = 100, DeepCwModel? deep = null)
        {
            _pitch = Math.Clamp(pitchHz, 200, 1500); _width = widthHz; DecodeHz = _pitch;
            Decoder = new CwDecoder(pitchHz, widthHz, Rate);
            if (deep != null) Deep = new DeepCwStream(deep, _pitch, 0.25);   // un passo ogni 250 ms: il testo provvisorio arriva prima
            Spectrum.Row += OnRow;
        }

        private double _pendingPitch = double.NaN;

        /// <summary>Nuovo pitch; si può chiamare da qualunque thread (vale dal prossimo blocco di audio).</summary>
        public void SetPitch(double hz)
        {
            _pitch = Math.Clamp(hz, 200, 1500);
            System.Threading.Volatile.Write(ref _pendingPitch, _pitch);
        }

        private void Retune(double f)
        {
            DecodeHz = f;
            Decoder.Configure(f, AutoWidth ? Decoder.WidthHz : _width);
            if (Deep != null) Deep.TargetHz = f;
        }

        public void SetWidth(double hz)
        {
            _width = Math.Clamp(hz, 25, 400);
            if (!AutoWidth) Decoder.Configure(Decoder.FrequencyHz, _width);
        }

        public void Process(float[] x, int count, int rate)
        {
            float[] y;
            if (rate == Rate) y = count == x.Length ? x : x[..count];
            else
            {
                if (_rs == null || _rs.InRate != rate) _rs = new StreamResampler(rate, Rate);
                y = _rs.Process(x, count);
            }
            double pp = System.Threading.Interlocked.Exchange(ref _pendingPitch, double.NaN);
            if (!double.IsNaN(pp)) Retune(pp);
            _samples += y.Length;
            lock (_rec) foreach (float v in y) { _rec[_recPos] = v; _recPos = (_recPos + 1) % _rec.Length; }
            Decoder.Process(y, y.Length);
            Spectrum.Process(y, y.Length);
            if (Deep != null && UseDeep)
            {
                var z = _rs3.Process(y, y.Length);
                Deep.Process(z);
            }
        }

        private void OnRow(float[] row)
        {
            if (AutoWidth)
            {
                // finché la velocità non è agganciata il filtro resta largo, così anche i 50 WPM si separano
                double target = Math.Clamp(WidthFactor * Decoder.Wpm * 1000 / 1200, 30, 200);
                if (!Decoder.SpeedLocked) target = Math.Max(target, UnlockedWidth);
                if (Math.Abs(target - Decoder.WidthHz) / Decoder.WidthHz > 0.15) Decoder.Configure(Decoder.FrequencyHz, target);
            }
            double f = _tracker.Update(row, _pitch);
            if (AutoTrack && !double.IsNaN(f))
            {
                // DeepCW vuole il segnale entro ±10 Hz: si segue da 4 Hz in su (il classico da 10)
                if (Math.Abs(f - DecodeHz) > 4)
                {
                    DecodeHz = f;
                    if (Deep != null) Deep.TargetHz = f;
                    if (Math.Abs(f - Decoder.FrequencyHz) > 10) Decoder.Configure(f, AutoWidth ? Decoder.WidthHz : _width);
                    try { PitchMoved?.Invoke(f); } catch { }
                }
            }
            try { SpectrumRow?.Invoke(row, Spectrum.LastRowSeconds); } catch { }
        }
    }
}

namespace FT991A.Ctrl.Cw
{
    /// <summary>Quale decoder scrive il testo nella finestra CW.</summary>
    public enum CwDecoderMode { Classic, DeepCw }
}
