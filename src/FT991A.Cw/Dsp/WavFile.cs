// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Dsp/WavFile.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text;

namespace FT991A.Ctrl.Cw
{
    /// <summary>Lettura e scrittura di file WAV PCM 8/16/24/32 bit e float 32 bit; più canali → mono (canale sinistro).</summary>
    public static class WavFile
    {
        public static (float[] samples, int rate) ReadMono(string path)
        {
            using var br = new BinaryReader(File.OpenRead(path));
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") throw new InvalidDataException("Non è un file WAV (RIFF)");
            br.ReadUInt32();
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") throw new InvalidDataException("Non è un file WAV (WAVE)");
            int fmt = 0, ch = 0, rate = 0, bits = 0;
            byte[]? data = null;
            while (br.BaseStream.Position + 8 <= br.BaseStream.Length)
            {
                string id = Encoding.ASCII.GetString(br.ReadBytes(4));
                int size = br.ReadInt32();
                long next = br.BaseStream.Position + size + (size & 1);
                if (id == "fmt ")
                {
                    fmt = br.ReadUInt16(); ch = br.ReadUInt16(); rate = br.ReadInt32();
                    br.ReadInt32(); br.ReadUInt16(); bits = br.ReadUInt16();
                    if (fmt == 0xFFFE && size >= 40) { br.ReadUInt16(); br.ReadUInt16(); br.ReadUInt32(); fmt = br.ReadUInt16(); }
                }
                else if (id == "data") data = br.ReadBytes(Math.Min(size, (int)(br.BaseStream.Length - br.BaseStream.Position)));
                br.BaseStream.Position = Math.Min(next, br.BaseStream.Length);
            }
            if (data == null || ch <= 0 || rate <= 0) throw new InvalidDataException("WAV senza dati o formato");
            int bps = bits / 8;
            int frames = data.Length / (bps * ch);
            var x = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                int o = i * bps * ch;
                x[i] = (fmt, bits) switch
                {
                    (3, 32) => BitConverter.ToSingle(data, o),
                    (1, 8) => (data[o] - 128) / 128f,
                    (1, 16) => BitConverter.ToInt16(data, o) / 32768f,
                    (1, 24) => ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608f,
                    (1, 32) => BitConverter.ToInt32(data, o) / 2147483648f,
                    _ => throw new InvalidDataException($"Formato WAV non supportato ({fmt}, {bits} bit)")
                };
            }
            return (x, rate);
        }

        public static void WriteMono16(string path, float[] x, int rate)
        {
            using var bw = new BinaryWriter(File.Create(path));
            int dataLen = x.Length * 2;
            bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + dataLen); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
            bw.Write(rate); bw.Write(rate * 2); bw.Write((short)2); bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(dataLen);
            foreach (float v in x) bw.Write((short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767));
        }
    }
}
