// FT991A-CTRL — ripreso da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.Core/Morse/MorseCode.cs), adattato per FT991A-CTRL
// Copyright (C) 2026 IZ0JNY
// Tabella derivata da IP-TRX-CTRL (Audio/Cw.cs), Copyright (C) 2026 Costantino Cerrotta IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Text;

namespace FT991A.Ctrl.Cw
{
    /// <summary>Codice Morse internazionale (ITU-R M.1677) con le abbreviazioni unite più usate.</summary>
    public static class MorseCode
    {
        /// <summary>Simbolo («.-») → testo. Le abbreviazioni unite si scrivono tra parentesi angolari: &lt;SK&gt;.</summary>
        public static readonly IReadOnlyDictionary<string, string> Decode;
        /// <summary>Carattere → simbolo, per il generatore di prova.</summary>
        public static readonly IReadOnlyDictionary<char, string> Encode;

        static MorseCode()
        {
            var enc = new Dictionary<char, string>
            {
                ['A'] = ".-", ['B'] = "-...", ['C'] = "-.-.", ['D'] = "-..", ['E'] = ".", ['F'] = "..-.", ['G'] = "--.", ['H'] = "....",
                ['I'] = "..", ['J'] = ".---", ['K'] = "-.-", ['L'] = ".-..", ['M'] = "--", ['N'] = "-.", ['O'] = "---", ['P'] = ".--.",
                ['Q'] = "--.-", ['R'] = ".-.", ['S'] = "...", ['T'] = "-", ['U'] = "..-", ['V'] = "...-", ['W'] = ".--", ['X'] = "-..-",
                ['Y'] = "-.--", ['Z'] = "--..",
                ['0'] = "-----", ['1'] = ".----", ['2'] = "..---", ['3'] = "...--", ['4'] = "....-",
                ['5'] = ".....", ['6'] = "-....", ['7'] = "--...", ['8'] = "---..", ['9'] = "----.",
                ['?'] = "..--..", ['/'] = "-..-.", ['.'] = ".-.-.-", [','] = "--..--", ['='] = "-...-", ['+'] = ".-.-.",
                ['-'] = "-....-", ['@'] = ".--.-.", [':'] = "---...", ['\''] = ".----.", ['('] = "-.--.", [')'] = "-.--.-",
                ['"'] = ".-..-.", ['!'] = "-.-.--",
            };
            Encode = enc;

            var dec = new Dictionary<string, string>();
            foreach (var kv in enc) dec[kv.Value] = kv.Key.ToString();
            // abbreviazioni unite che non coincidono con un carattere
            dec["...-.-"] = "<SK>";
            dec["-.--."] = "<KN>";        // anche «(»: in radio è quasi sempre KN
            dec["...-."] = "<SN>";
            dec["-.-.-"] = "<KA>";
            dec[".-..."] = "<AS>";
            dec["........"] = "<HH>";     // errore
            Decode = dec;
        }

        public static readonly IReadOnlyDictionary<string, string> Prosigns = new Dictionary<string, string>
        {
            ["SK"] = "...-.-", ["KN"] = "-.--.", ["AR"] = ".-.-.", ["BT"] = "-...-", ["AS"] = ".-...",
            ["SN"] = "...-.", ["KA"] = "-.-.-", ["HH"] = "........", ["BK"] = "-...-.-",
        };

        /// <summary>Testo → elementi Morse: «.» «-», « » tra i caratteri, « / » tra le parole. Accetta |SK| e &lt;SK&gt;.</summary>
        public static string ToSymbols(string text)
        {
            var sb = new StringBuilder();
            string t = (text ?? "").ToUpperInvariant();
            bool lastWasChar = false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c == ' ')
                {
                    if (lastWasChar) sb.Append(" / ");
                    lastWasChar = false;
                    continue;
                }
                if (c is '|' or '<' && t.IndexOf(c == '|' ? '|' : '>', i + 1) is int end && end > i)
                {
                    string ps = t.Substring(i + 1, end - i - 1);
                    if (Prosigns.TryGetValue(ps, out var code))
                    {
                        if (lastWasChar) sb.Append(' ');
                        sb.Append(code);
                        lastWasChar = true;
                        i = end;
                        continue;
                    }
                }
                if (Encode.TryGetValue(c, out var sym))
                {
                    if (lastWasChar) sb.Append(' ');
                    sb.Append(sym);
                    lastWasChar = true;
                }
            }
            return sb.ToString().Replace("  ", " ").Trim();
        }
    }
}
