# FT991A-CTRL — istruzioni e contesto per Claude Code

Rispondi all'utente in **italiano**. L'utente è un radioamatore (IC8TEM) e lavora nel settore ingegneristico: linguaggio tecnico va bene.

## Regola dell'utente
**Non produrre bozzetti/mockup di tua iniziativa: aspetta che sia l'utente a chiederlo.**
Dal 30/12/2026 l'utente vuole che a fine lavoro si compili, si eseguano i test e gli si dia l'installer.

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

## Stato (v0.2 + simulatore)
Compila (GitHub Actions verde, SDK .NET 8 e 10 installati sul PC dell'utente) ma **mai provato con la radio**: l'utente al momento non può fare prove con la radio. Il motore CAT è verificato contro il FT-991A simulato (`dotnet test`).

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
  - se 3 `FA;` di fila restano senza risposta: `NoReply` («radio muta»), un solo `FA;` ogni 2 s finché risponde, poi si rilegge tutto; un `FA;` senza risposta salta il resto del ciclo.
- `src/FT991A.Cat/Ft991.cs` — modi, bande, parsing, calibrazioni S-meter e PO da Hamlib.
- `src/FT991A.Cat/TrafficLog.cs` — memoria circolare del traffico.
- `src/FT991A.Sim/` — `Ft991Simulator` (FT-991A lato CAT, da `simft991.c` di Hamlib: FA/FB, MD, TX, SM0, RM4-6, livelli, NB/NR/RA/PA, BS, EX001–153, ID, IF, AI, PS; impostazioni senza risposta, errori `?;`) e `SimulatedTransport` con `SimFaults` (risposte a pezzi, ritardi, risposte tardive, frame non richiesti, spazzatura, radio muta, perdite, scrittura bloccata, cavo scollegato).
- `tests/FT991A.Cat.Tests/` — xUnit: CatController, RadioPoller, parsing, simulatore. I test usano `PostWriteDelayMs = 0` e timeout brevi.
  Il simulatore non sostituisce la radio: menu 033/RTS reale, codici `BS` reali e DT GAIN restano da verificare sulla radio.
- `src/FT991A.Cat/Ft991Rig.cs` — operazioni di alto livello (frequenza, modo, PTT, split) con errori `RigException` → codici RPRT Hamlib.
- `src/FT991A.Cat/RigctlServer.cs` — server rigctld (TCP, default 127.0.0.1:4532) per WSJT-X/JTDX/MSHV; `\dump_state` protocollo 0 preso da NBMODES-IC8TEM (`widgets/NbmRigServer.cpp`, provato con Hamlib 4.7), comandi come `Rig/TciRigctl.cs` di IP-TRX-CTRL. Non provato con WSJT-X reale.
- `src/FT991A.Cat/CatBridge.cs` — ponte CAT su coppia com0com (`BridgeSerialPort`): letture → `QueryAsync` e risposta inoltrata, impostazioni → `SetAsync`, `AI` neutralizzato, PTT opzionale da RTS/DTR del programma (com0com: arrivano come CTS/DSR). Lettura vs impostazione decisa da `Ft991.IsReadCommand` (nome + selettore fisso; azioni senza risposta in `ActionCommands`).
- SPLIT: `FT3;` = TX su VFO B, `FT2;` = TX su VFO A, lettura `FT;` → `FT0/FT1` (Hamlib newcat per FT-991, simft991.c accetta solo 2/3).
- Comandi dei controlli secondari verificati sul driver Hamlib `newcat.c` (FT-991): GT0, SH0nn, IS0±nnnn, NA0, NL0nnn, RL0nn, BC0, BP00nnn, BP01nnn, CO00/01/02/03 + 4 cifre, ML0nnn, ML1nnn, PR0n, PR1n, PLnnn, VX, VGnnn, VDnnnn, MX, BI, KR, KSnnn, ZI, AC00n, RT, XT, RC, RUnnnn, RDnnnn, VM, QI, QR, PB0n. Non verificati sulla radio. Verifica completa sul manuale CAT (1711-D): formati e campi coincidono. PR: il manuale dice 1=OFF/2=ON, Hamlib (newcat.c) dice che il manuale sbaglia e usa 0/1: si usa 0/1, da verificare sulla radio. Memorie CW: `KY1..5` = memorie keyer, `KY6..9,A` = message keyer; testo con `KMn testo;` (lettura `KMn;`); non ancora gestite.
- `MainWindow`
  - compatta per 1366×768 (≈980×460); strumento a lancetta (`NeedleMeter`, 3 cm = 113 px) al posto delle barre S/PO/SWR/ALC, con i valori in cifre sotto (`NeedlePanel`, idea di IZ7NLJ chiesta dall'utente il 30/12/2026, acceso di default; spento = barre); titolo con PWR impostata, WPM, SPLIT, ora UTC;
  - **cambio di frequenza come NBMODES-IC8TEM** (`MainWindow.Dial.cs`, richiesta dell'utente del 30/12/2026 «tale e quale»): VFO A e B; `src/FT991A.Cat/WheelDial.cs` è la trascrizione di `widgets/NbmWheelDial.hpp` (voce 802) con gli stessi tempi, `DialInput` pesa le cifre e legge la frequenza scritta (`FrequencyDialog`, MHz; kHz se cade in banda); testi e traduzioni presi dai `.ts` di NBMODES. Se cambia di là, riallineare qui;
  - banda e modo attivi in verde (`ShowBandAndMode`; FM-N e AM-N accendono FM e AM); etichetta NOTCH in grassetto con il notch acceso;
  - WIDTH in Hz (`Ft991.FilterWidthHz`, tabella SH del manuale CAT 1711-D pag. 16, per modo e NAR; `pdftotext -table` la estrae bene); barra fino a 21 in SSB e 17 in CW/RTTY/DATA, spenta in AM/FM/C4FM (filtro fisso, manuale d'uso pag. 52). NB e DNR non hanno unità nel manuale: «n/10», «n/15»;
  - controlli generici con `Tag="PREFISSO|LARGHEZZA"` (es. `AG0|3`, `IS0|±4`): slider e toggle si aggiornano da `RadioState` via `Values()`;
  - schede RX, FILTRI, TX, CW · CLAR · MEM; colonna fissa PTT/MOX/TUNER/TUNE;
  - servizi (rigctld, ponti) avviati all'apertura secondo le impostazioni, indipendenti dalla connessione della radio;
  - impostazioni raggruppate con un `DispatcherTimer` da 120 ms;
  - `_userTouched` evita che il poller sovrascriva un controllo appena toccato;
  - chiusura asincrona senza deadlock, `TX0;` in chiusura.
  - **istanza unica** (mutex `LocalFT991A-CTRL.single-instance` in `App.OnStartup`): la seconda copia mostra «È già aperta una sessione di FT991A-CTRL: mi chiudo.» ed esce;
  - **riconnessione automatica** (`AutoReconnect`, default sì): se il collegamento cade senza che l'utente abbia premuto Disconnetti, riprova ogni 3 s aspettando che la COM ricompaia; il pulsante diventa «Stop»; vale anche per «Connetti all'avvio» con la radio spenta;
  - riga **DC**: tensione RM8 (sempre) e corrente RM7 (in TX), tabelle Hamlib `FT991_VD_CAL` (2 punti, «TBC») e `FT991_ID_CAL` (fino a 10 A; oltre estrapolata e segnata «≈»);
  - **Efficienza RF** (`src/FT991A.Cat/EfficiencyMeter.cs`, metodo dell'utente): PO ÷ potenza del solo finale. RM7 è la corrente dei finali HF (Technical Supplement: IDD si tara fra J4006 e J4007 della HF-PA Unit), quindi finale = VDD × ID senza sottrazioni; se in RX RM7 supera 1 A (`MeasuresTotal`) è il totale e si tolgono i circuiti. Valori decisi dall'utente il 30/12/2026: circuiti **2,2 A** (`CircuitAmps`), IDQ **3,0 A** la coppia (`IdqAmps`, 1,5 A ciascuno, ALIGNMENT-15); l'IDQ è consumo del finale e non si sottrae mai. Colori: >55 verde, 45–55 giallo, <45 rosso; popup non modale (`EfficiencyAlert`) solo <20% e da 20 W in su, una volta per trasmissione. Storico `EfficiencyLog` in `%AppData%\FT991A-CTRL\efficienza-finale.csv`, mostrato in Impostazioni › Strumenti ed efficienza. Da verificare sulla radio: RM7 in RX (atteso circa 0) e in TX senza pilotaggio (atteso circa 3 A), RM7 in 144/430 MHz (altro finale), corrente oltre 10 A (estrapolata);
  - **Multimetro** (`MultimeterWindow`, pulsante METER, richiesta dell'utente del 29/12/2026): finestra indipendente senza Owner con `NeedleMeter` ingrandito e i valori in cifre da `EfficiencyMeter.Read`; posizione, dimensioni e scala salvate (`Meter*`). Stesse scale della lancetta della finestra principale;
  - **tempo dell'AGC**: slider sotto AGC, scrive EX001/002/003 (FAST/MID/SLOW, 20–4000 ms) dell'AGC in uso, anche con AUTO; spento con AGC OFF o finché la radio non ha risposto. È l'unico punto che scrive i menu EX;
  - versione nel titolo (`AppVersion`, dal campo `Version` o dal tag della release).
- Log su file: `TrafficFileWriter` (libreria Cat, thread dedicato) in `%AppData%FT991A-CTRLogst-aaaammgg.log`, 14 giorni; livelli spento / eventi ed errori (default) / tutto il traffico; errori imprevisti in `crash-*.txt` (`FileLog.Crash`).
- Log verboso dei soli errori: `ErrorFileWriter` (libreria Cat) → `errori-aaaammgg.log` nella stessa cartella, 30 giorni, indipendente dal livello (impostazione `ErrorLog`, default sì, casella «Errori dettagliati»). Ogni voce: sorgente, messaggio, thread, contesto (`MainWindow.ErrorContext`, non tocca i controlli), eccezione con stack, ultimi 40 frame CAT; intestazione di sessione alla prima voce; stesso errore (cifre neutralizzate) entro 60 s solo contato. Si segnala con `FileLog.Error(sorgente, testo, ex)`: errori CAT del traffico, `ShowStatus(..., error)`, riconnessione, rigctld, ponti, `CwEngine.Error` (apertura, scheda assente, audio fermo, eccezioni del decoder via `AudioInput.ProcessingError`), DeepCW, prova audio, crash.
- `LogWindow` — log, test 1000 × `FA;`, comandi manuali, **istantanee EX001–153 per lo studio DT GAIN**.
- `MenuWindow` (pulsante **MENU**) — legge in **sola lettura** EX001–153 con nome, valore decodificato, grezzo, valore precedente e valori ammessi (tabella `src/FT991A.Cat/Ft991Menu.cs`, dal manuale); evidenzia le voci cambiate, filtro, copia/salva TSV, doppio clic rilegge una voce. Non scrive mai i menu.
- `CwWindow` (pulsante CW) — finestra indipendente, nessun Owner: cascata orizzontale (`CwWaterfall`, 200–1400 Hz in CW e 200–3000 Hz negli altri modi, spettro fino a 3200 Hz, rotella = secondi 3–20, Ctrl = intensità, Maiusc = bianco), testo definitivo + provvisorio grigio di DeepCW, selettore **DeepCW / Classico**, «Aggancio» (segue il segnale entro ±100 Hz senza toccare la radio), WPM · rapporto linea/punto · peso · S/N misurati, Pulisci (Ctrl+Canc), livello audio con avviso (`LevelMonitor`: saturo, muto, sotto −50 dBFS per 5 s; anche nel log degli errori), pulsante Audio… → Impostazioni. Pitch dalla radio con `KP` (00–75 = 300–1050 Hz, letto dal poller ogni 10 cicli); clic sulla cascata = QSY `FA` = VFO + (audio − pitch), al contrario in CW-R (`Ft991.CwQsy`), solo in CW/CW-R. Posizione, dimensioni e vista salvate.
- `src/FT991A.Cw/` (libreria `FT991A.Cw`, namespace `FT991A.Ctrl.Cw`): DSP ripreso da CWKey (`Dsp/CwDecoder.cs`, `DeepCw.cs`, `CwReceiver.cs`, `Spectrum.cs` con `PitchTracker`, `Resampler.cs`, `WavFile.cs`, `Morse/MorseCode.cs`, `MorseSynth.cs`; intestazione con l'origine), modello `models/model_narrow.onnx` incorporato (MIT, `models/LICENSE-DeepCW.txt`), ONNX Runtime 1.20.1; `Audio/AudioInput.cs` con **PortAudioSharp2** 1.0.6 (MME, WASAPI, WDM-KS; tipo di host con `Pa_GetHostApiInfo`; primo canale; coda verso un thread dedicato; `Stopped` se l'audio tace 2 s); `CwEngine` (audio → ricevitore, riconnessione ogni 3 s, scheda cercata per nome).
- Impostazioni › **Audio per il decoder CW**: driver, scheda (proposta la «USB Audio CODEC»; ritrovata anche se Windows cambia il numero «5-»; con più CODEC si sceglie quella sullo stesso hub USB della porta CAT — `RadioAudio`, SetupAPI: ContainerId o hub padre comune —, avviso se la scheda scelta non è quella della radio e pulsante «Scheda della radio»), «Prova 5 s» con livello in dBFS e avviso di saturazione (menu 073 DATA OUT LEVEL).
- `AppSettings` — porta, baud, RTS, intervallo lettura, connessione all'avvio, riconnessione, livello del log su file, rigctld, due ponti, posizione finestra e scheda, in `%AppData%\FT991A-CTRL\settings.json`.
- Icona: `src/FT991A.Ctrl/app.ico` («991» e onda verde su fondo scuro), generata da `tools/make-icon.ps1`; assegnata all'exe (`ApplicationIcon`) e a tutte le finestre.
- `SettingsWindow` — finestra Impostazioni (radio, rigctld, ponti com0com); porta/baud/RTS bloccati con radio collegata.
- **Lingue** (38, richiesta dell'utente): `src/FT991A.Ctrl/lingue/<codice>.txt`, incorporati nell'exe (quindi anche in zip e installer); chiave = testo italiano, `<TAB>`, traduzione, `\n` letterale.
  - `Lang.cs` (senza WPF, compilato anche dai test): `Lang.M("testo {0}", valori)` crea un `Txt` con `.It` (log) e `.Local` (schermo); `Lang.E(ex)` e `Lang.L(testo)` traducono i messaggi di FT991A.Cat e FT991A.Cw, riconosciuti con i modelli di `Lang.LibraryMessages`: le librerie restano in italiano.
  - `Ui.cs`: `Ui.Attach(this)` dopo `InitializeComponent` traduce lo XAML (che resta in italiano); i testi messi dal codice passano da `Ui.Set` / `Ui.Tip` / `Ui.Show`, non da `.Text = "…"`. Il cambio di lingua vale subito.
  - Mai tradurre: log su file, CSV, TSV, comandi CAT, rigctld, nomi e valori dei menu EX (`Ft991Menu.cs`), scritte dei comandi della radio. La cultura del processo non si cambia (da lei dipendono i nomi dei file di log).
  - Testo nuovo: `python3 tools/controlla-lingue.py --chiavi`, poi la traduzione nei 37 file, poi `python3 tools/controlla-lingue.py` (e `--larghezze` per i punti stretti). Senza traduzione si vede l'italiano.

## Decisioni prese
- Una sola coda CAT; nessun componente legge la porta direttamente.
- `AI0;` alla connessione: lo stato viene letto dal poller, non dall'Auto-Information.
- Bande: `BS` per tutte le bande secondo il manuale CAT: 00–10 per 160–6 m, **02 = 60 m, 15 = 2 m, 16 = 430 MHz** (Hamlib segna BS02 come inutilizzato e numera diversamente VHF/UHF: vale il manuale, da verificare sulla radio).
- SWR e ALC mostrati come valori grezzi finché non vengono calibrati; RM6 è poco affidabile su VHF/UHF.
- WPF per ora. IP-TRX-CTRL è in Avalonia: se l'utente vuole una sola base per i due programmi, va deciso prima di far crescere la grafica.
- Licenza: **GPL-3.0-or-later** (scelta dell'utente, file `LICENSE`); terze parti elencate nel README.
- Decoder CW: si riusa **CWKey** (github.com/IZ0JNY/CWKey, GPL-3.0, C# .NET 8/Avalonia, l'utente ne è co-sviluppatore): `HfSunSdr.Core/Dsp` — `DeepCw.cs` (DeepCW e04/deepcw-engine, modello `model_narrow.onnx`, MIT, con ONNX Runtime), `CwDecoder.cs` (classico con **rapporto linea/punto e peso autoadattivi**), `CwReceiver.cs`, `Resampler.cs`, `Spectrum.cs`, `Fft.cs`, `Skimmer.cs`; cascata `HfSunSdr.App/HWaterfall.cs` (adattata a WPF in `CwWaterfall.cs`). **Cascata orizzontale** (richiesta dell'utente, come CWKey/DeepCW): tempo verso destra, frequenza in verticale, lettere sotto allineate ai segni (grigie finché DeepCW non è sicuro, poi bianche). Qui l'audio arriva dalla scheda USB con driver a scelta dell'utente **MME, WASAPI o WDM-KS** (PortAudio per tutti e tre), scheda salvata per nome, il pitch da `KP` (non da EX059, che è solo il modo di visualizzazione), il QSY da `FA` sulla coda CAT. Non ripresi (per ora): skimmer multi-segnale (in CWKey lavora sull'IQ), stima del pitch dal filtro (qui il pitch si legge dalla radio). Ogni file ripreso indica l'origine nell'intestazione.
- Release: un tag `v0.x.y` fa pubblicare alla GitHub Action una Release con l'installer Inno Setup (`installer/FT991A-CTRL.iss`: per utente senza amministratore, AppId fisso, AppMutex dell'istanza unica, impostazioni in `%AppData%\FT991A-CTRL` conservate) e lo zip dell'exe (versione presa dal tag; senza tag dal `Version` del progetto). L'installer si compila nella GitHub Action (choco se manca ISCC) o sul PC dell'utente con `%LocalAppData%\Programs\Inno Setup 6\ISCC.exe`.

## DT GAIN
L'utente vuole controllare DT GAIN, oggi regolabile solo dalla radio.
- Non esiste un comando nel manuale CAT del FT-991A (1711-D) e **DT GAIN non è nella tabella menu EX001–153** del manuale (ci sono solo 049 AM DATA GAIN e 078 FM PKT TX GAIN). `MG` è MIC GAIN 000–100.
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
5. ~~Filtri, AGC, notch, contour, VOX, memorie~~ (fatto, da provare sulla radio); split, rigctld e ponti com0com (fatto, da provare con WSJT-X/JTDX/MSHV reali); memorie CW (`KY`/`KM`) da implementare.
6. ~~Audio USB e decoder CW nella CwWindow~~ (fatto: DeepCW + classico da CWKey, cascata orizzontale, pitch KP, QSY; da provare con la radio). Restano: multi-segnale nella banda audio, registrazione WAV dei casi difficili.
7. ~~Riconnessione automatica, istanza unica, log su file, release~~ (fatto, da provare sulla radio).
8. Richiesti dall'utente: taratura ROS/ALC nelle Impostazioni; studio DT GAIN automatico; memorie CW (`KY`/`KM`, anche scrittura delle memorie della radio con conferma); quick split per modo; decoder CW (fatto, da CWKey: DeepCW e classico con peso autoadattivo). Non servono: elenco memorie, FM/ponti.

## Riferimenti
- `docs/reference/hamlib/` — `ft991.c`, `ft991.h` (driver Hamlib, LGPL-2.1) e `simft991.c` (simulatore Hamlib), forniti dall'utente.
- Manuale Yaesu «FT-991A CAT Operation Reference Manual» (1711-D), fornito dall'utente come PDF: fonte della tabella menu e dei codici BS.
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
