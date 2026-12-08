// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Dsp/Resampler.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// Derivato da IP-TRX-CTRL (Audio/TciAudio.cs, StreamResampler), Copyright (C) 2026 Costantino Cerrotta IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;

namespace FT991A.Ctrl.Cw
{
    /// <summary>
    /// Cambio della frequenza di campionamento a flusso continuo: filtro passa basso FIR a 3,5 kHz sul lato
    /// a frequenza più alta e interpolazione lineare. Basta per il CW.
    /// </summary>
    public sealed class StreamResampler
    {
        private readonly int _in, _out;
        private readonly double _step;
        private readonly float[] _taps;
        private readonly float[] _hist;
        private int _hpos;
        private float _last;
        private double _t;

        public int InRate => _in;
        public int OutRate => _out;

        public StreamResampler(int inRate, int outRate)
        {
            _in = Math.Max(1, inRate);
            _out = Math.Max(1, outRate);
            _step = (double)_in / _out;
            int fs = Math.Max(_in, _out);
            int n = Math.Clamp((int)Math.Round(3.3 * fs / 1200.0) | 1, 15, 161);
            _taps = new float[n];
            double fc = Math.Min(3500.0, 0.45 * Math.Min(_in, _out)) / fs;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double k = i - (n - 1) / 2.0;
                double sinc = k == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * k) / (Math.PI * k);
                double w = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (n - 1));
                _taps[i] = (float)(sinc * w);
                sum += _taps[i];
            }
            for (int i = 0; i < n; i++) _taps[i] = (float)(_taps[i] / sum);
            _hist = new float[n];
        }

        private float Filter(float x)
        {
            _hist[_hpos] = x;
            double acc = 0;
            int idx = _hpos;
            for (int i = 0; i < _taps.Length; i++)
            {
                acc += _taps[i] * _hist[idx];
                idx = idx == 0 ? _hist.Length - 1 : idx - 1;
            }
            _hpos = (_hpos + 1) % _hist.Length;
            return (float)acc;
        }

        public float[] Process(float[] x, int count)
        {
            if (_in == _out)
            {
                var same = new float[count];
                Array.Copy(x, same, count);
                return same;
            }
            var res = new List<float>(count * _out / _in + 4);
            bool down = _in > _out;
            var c = new float[count + 1];
            c[0] = _last;
            for (int i = 0; i < count; i++) c[i + 1] = down ? Filter(x[i]) : x[i];
            double t = _t;
            while (t < count)
            {
                int i = (int)t;
                double fr = t - i;
                float v = (float)(c[i] * (1 - fr) + c[i + 1] * fr);
                res.Add(down ? v : Filter(v));
                t += _step;
            }
            _t = t - count;
            _last = c[count];
            return res.ToArray();
        }
    }
}
