// FT991A-CTRL — controllo del livello dell'audio in ingresso (troppo basso, muto, saturo)
// Copyright (C) 2026 IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FT991A.Ctrl.Cw;

public enum AudioLevelState { Ok, Low, Silent, Clipping }

/// <summary>
/// Guarda i picchi dei blocchi audio e dice se il livello è utilizzabile: saturo (un picco oltre −1 dBFS negli
/// ultimi 2 s), muto (nessun picco sopra −100 dBFS per 3 s: zeri digitali, di solito la scheda sbagliata o il
/// microfono negato dalla privacy di Windows) o troppo basso (nessun picco sopra −50 dBFS per 5 s: anche il
/// rumore di banda resta sotto, menu 073 DATA OUT LEVEL troppo basso). Non è legato ai thread: lo si chiama
/// sotto il lucchetto dell'audio.
/// </summary>
public sealed class LevelMonitor
{
    public const double ClipDb = -1, SilentDb = -100, LowDb = -50;
    public const double ClipHold = 2, SilentAfter = 3, LowAfter = 5;

    private double _start = double.NaN, _lastClip = double.NegativeInfinity, _lastSound, _lastUseful;

    public AudioLevelState State { get; private set; } = AudioLevelState.Ok;
    /// <summary>Il picco più alto dell'ultimo secondo circa (dBFS).</summary>
    public double RecentPeakDb { get; private set; } = -120;

    /// <summary>Picco di un blocco (dBFS) all'istante <paramref name="seconds"/>; restituisce il nuovo stato.</summary>
    public AudioLevelState Update(double peakDb, double seconds)
    {
        if (double.IsNaN(_start)) { _start = seconds; _lastSound = _lastUseful = seconds; }
        if (peakDb > ClipDb) _lastClip = seconds;
        if (peakDb > SilentDb) _lastSound = seconds;
        if (peakDb > LowDb) _lastUseful = seconds;
        RecentPeakDb = Math.Max(peakDb, RecentPeakDb - 0.5);   // scende piano, così si legge

        State = seconds - _lastClip < ClipHold ? AudioLevelState.Clipping
              : seconds - _lastSound >= SilentAfter ? AudioLevelState.Silent
              : seconds - _lastUseful >= LowAfter ? AudioLevelState.Low
              : AudioLevelState.Ok;
        return State;
    }

    public void Reset()
    {
        _start = double.NaN; _lastClip = double.NegativeInfinity;
        State = AudioLevelState.Ok; RecentPeakDb = -120;
    }

    /// <summary>Spiegazione per l'utente (vuota se il livello va bene).</summary>
    public static string Describe(AudioLevelState s) => s switch
    {
        AudioLevelState.Clipping => "Audio SATURO: abbassa il menu 073 DATA OUT LEVEL",
        AudioLevelState.Silent => "Audio muto (solo zeri): scheda sbagliata o microfono bloccato dalla privacy di Windows",
        AudioLevelState.Low => "Audio molto basso (sotto −50 dBFS): alza il menu 073 DATA OUT LEVEL o controlla la scheda",
        _ => ""
    };
}
