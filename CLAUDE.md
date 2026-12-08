# FT991A-CTRL — istruzioni e contesto per Claude Code

Rispondi all'utente in **italiano**. L'utente è un radioamatore (IC8TEM) e lavora nel settore ingegneristico: linguaggio tecnico va bene.

## Regola dell'utente
**Non produrre bozzetti/mockup e non compilare di tua iniziativa: aspetta che sia l'utente a chiederlo.**

## Obiettivo
Programma di controllo CAT **compatto e snello** per Yaesu FT-991A su **Windows 10** (C# / .NET 8 / WPF):
- finestra principale piccola con tutti i dati operativi (VFO A/B, modo, banda, S-meter, PO/SWR/ALC, livelli, DSP, PTT);
- funzioni meno usate in pannelli secondari, senza appesantire la finestra principale;
- **finestra CW decoder indipendente** (spostabile su un secondo monitor, ridimensionabile, minimizzabile), con waterfall, decodifica, multi-segnale e QSY.
  Il decoder viene da **IP-TRX-CTRL**, progetto dell'utente (github.com/ic8tem/IP-TRX-CTRL, C# Avalonia, audio 8 kHz): il codice può essere riusato liberamente.
  Il decoder lavora sull'**audio USB** della radio, mai sulla porta CAT; solo il QSY passa dal CatController.

## Configurazione dell'utente
- Windows 10, **Enhanced COM Port** del CP210x (la Standard serve solo per PTT/CW via RTS/DTR), 38400 baud.
- Problema originale: «ricevo dati incompleti o nessuna risposta».
- Causa più probabile: menu **033 CAT RTS** non coerente con l'handshake del programma (Hamlib usa handshake hardware RTS/CTS). Il programma offre entrambe le opzioni.

## Stato (v0.1 + simulatore)
Compila (GitHub Actions verde, SDK .NET 8 e 10 installati sul PC dell'utente) ma **mai provato con la radio**: l'utente al momento non può fare prove con la radio. Il motore CAT è verificato contro il FT-991A simulato (`dotnet test`, 66 test).

Struttura:
- `src/FT991A.Cat/CatController.cs` (libreria `FT991A.Cat`, net8.0, senza grafica; namespace `FT991A.Ctrl.Cat`)
  - la porta è astratta da `ICatTransport` (`SerialPortTransport` in produzione, `SimulatedTransport` nei test); `Connect(ICatTransport)`;
  - unico proprietario della porta;
  - lettore su thread dedicato con `SerialPort.Read` e ReadTimeout 100 ms;
  - framing fino a `;`;
  - **coda unica** (`Channel<Request>`);
  - una risposta è accettata solo se inizia con il comando senza `;`;
  - `?;` diventa `CatException`, il timeout diventa `TimeoutException`;
  - i frame stantii vengono scartati e registrati nel log;
  - 3 ms dopo ogni scrittura;
  - 8N2;
  - `Fault` porta a una disconnessione pulita.
- `src/FT991A.Cat/RadioPoller.cs`
  - ogni ciclo, ogni 150 ms: FA, TX, poi SM0 in ricezione oppure RM5/RM6/RM4 in trasmissione;
  - ogni 3 cicli: FB, MD0;
  - ogni 10 cicli: AG0, RG0, SQ0, PC, MG, NB0, NR0, RA0, PA0.
- `src/FT991A.Cat/Ft991.cs` — modi, bande, parsing, calibrazioni S-meter e PO da Hamlib.
- `src/FT991A.Cat/TrafficLog.cs` — memoria circolare del traffico.
- `src/FT991A.Sim/` — `Ft991Simulator` (FT-991A lato CAT, da `simft991.c` di Hamlib: FA/FB, MD, TX, SM0, RM4-6, livelli, NB/NR/RA/PA, BS, EX001–153, ID, IF, AI, PS; impostazioni senza risposta, errori `?;`) e `SimulatedTransport` con `SimFaults` (risposte a pezzi, ritardi, risposte tardive, frame non richiesti, spazzatura, radio muta, perdite, scrittura bloccata, cavo scollegato).
- `tests/FT991A.Cat.Tests/` — xUnit: CatController, RadioPoller, parsing, simulatore. I test usano `PostWriteDelayMs = 0` e timeout brevi.
  Il simulatore non sostituisce la radio: menu 033/RTS reale, codici `BS` reali e DT GAIN restano da verificare sulla radio.
- `MainWindow`
  - interfaccia compatta;
  - impostazioni raggruppate con un `DispatcherTimer` da 120 ms;
  - `_userTouched` evita che il poller sovrascriva un controllo appena toccato;
  - chiusura asincrona senza deadlock, `TX0;` in chiusura.
- `LogWindow` — log, test 1000 × `FA;`, comandi manuali, **istantanee EX001–153 per lo studio DT GAIN**.
- `CwWindow` — segnaposto.
- `AppSettings` — porta, baud e RTS in `%AppData%\FT991A-CTRL\settings.json`.

## Decisioni prese
- Una sola coda CAT; nessun componente legge la porta direttamente.
- `AI0;` alla connessione: lo stato viene letto dal poller, non dall'Auto-Information.
- Bande: `BS` per 160–6 m; 60 m, 2 m e 70 cm impostando direttamente `FA`, perché Hamlib segna BS02 come inutilizzato e numera diversamente i codici VHF/UHF (da verificare sulla radio).
- SWR e ALC mostrati come valori grezzi finché non vengono calibrati; RM6 è poco affidabile su VHF/UHF.
- WPF per ora. IP-TRX-CTRL è in Avalonia: se l'utente vuole una sola base per i due programmi, va deciso prima di far crescere la grafica.
- Licenza non ancora scelta (IP-TRX-CTRL usa GPL-3.0): chiedi all'utente.

## DT GAIN
L'utente vuole controllare DT GAIN, oggi regolabile solo dalla radio.
- Non esiste un comando nel manuale CAT del FT-991A.
- Il firmware DSP `AH067_V0112.dat` (v01-12) è compresso o cifrato, senza testo leggibile, e il CAT non è gestito dal DSP: non è utile. Non suggerire di modificare il firmware.
- Procedura di studio (solo letture), nella finestra LOG / TEST:
  1. Istantanea A;
  2. cambiare DT GAIN sulla radio;
  3. Istantanea B e confronto.
- Esiti possibili:
  - cambia una voce `EXnnn` → DT GAIN si imposta con `EXnnn…;`;
  - cambia `MG` → in modo DATA il comando del guadagno microfono agisce su DT GAIN;
  - non cambia nulla → non è raggiungibile via CAT.
- Non inviare mai comandi di **scrittura** sconosciuti alla radio senza conferma dell'utente.

## Prossimi passi
1. ~~Compilazione verde su GitHub Actions~~ (fatto) e test sul simulatore (fatto).
2. Test con la radio: test 1000 × `FA;` senza timeout; verificare i codici BS e PA0/RA0/NB0/NR0.
3. Risultato dello studio DT GAIN, poi eventuale controllo nella finestra principale.
4. Calibrazione di SWR e ALC.
5. Filtri (SH0 larghezza, NA0), AGC (GT0), notch, contour, VOX, memorie; pannello secondario.
6. Audio USB e porting del decoder CW di IP-TRX-CTRL nella CwWindow (waterfall 0–2000/3000 Hz, pitch, WPM automatico 5–60, multi-segnale, QSY).
7. Riconnessione automatica.

## Riferimenti
- `docs/reference/hamlib/` — `ft991.c`, `ft991.h` (driver Hamlib, LGPL-2.1) e `simft991.c` (simulatore Hamlib), forniti dall'utente.
- Manuale Yaesu «FT-991A CAT Operation Reference Manual».
- Repository studiati all'inizio del progetto:
  - FT991AudioManager (DK8DE)
  - FT-991a-Companion (cwpowell)
  - kf0uwv/ft991a (Rust: 91 comandi, EX, simulatore)
  - ft991a-boss
  - RigPanel
  - j0ju/ft991a-interoperability-tools
  - kd-boss/CAT
  - ft991a-swr-analyser
  - RALF.FT991A.ExMenu.Utils
  - shvFT991A
  - HamTech Mk2
  - ft991a-panel
  - ft991a-spectrum-gain
  - IP-TRX-CTRL

## Compilazione
```powershell
dotnet build .FT991A-CTRL.sln -c Release
dotnet test  .FT991A-CTRL.sln -c Release
```
Commit: aggiungi in fondo al messaggio la riga `Co-Authored-By` del modello in uso.
