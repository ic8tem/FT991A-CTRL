# FT991A-CTRL

Controllo CAT compatto per **Yaesu FT-991A** — Windows 10/11, C# / .NET 8 / WPF.
Finestra principale snella con tutti i dati operativi, finestra **CW decoder** indipendente, finestra **Log / Test** per la diagnosi della porta seriale.

> Stato: versione 0.1, **non ancora provata con la radio**. Il codice è stato scritto senza compilatore locale: la prima verifica di compilazione è la GitHub Action `build`.

## Impostazioni della radio

| Menu | Voce | Valore |
|---|---|---|
| 031 | CAT RATE | 38400 (deve coincidere con il baud scelto nel programma) |
| 032 | CAT TOT | 10 ms o 100 ms |
| 033 | CAT RTS | **deve corrispondere all'opzione RTS del programma** |

- **033 = ENABLE** → nel programma scegli `RTS/CTS (033 = ENABLE)`: handshake hardware, come fa Hamlib per il FT-991.
- **033 = DISABLE** → scegli `RTS off (033 = DISABLE)`.

Se le due impostazioni non coincidono, la radio può non rispondere affatto: è la causa più probabile del problema «nessuna risposta / dati incompleti».
Usare sempre la **Enhanced COM Port** (la Standard serve per PTT/CW tramite RTS/DTR).
Parametri seriali: 8 bit, nessuna parità, 2 stop bit (come Hamlib `ft991.c`).

## Architettura

```
MainWindow ──┐                      ┌── RadioPoller (FA, TX, SM0/RM4-6, FB, MD0, livelli)
LogWindow  ──┼── CatController ─────┤
CwWindow   ──┘   (unico proprietario └── thread lettore: frame fino a ';'
                  della porta)
```

`src/FT991A.Cat/CatController.cs` (libreria `FT991A.Cat`, senza grafica; la porta è astratta da `ICatTransport`)
- un solo thread legge la porta e ricompone i frame fino al `;` (le letture parziali di Windows non contano più);
- **una sola coda** serializza tutti i comandi: poller, interfaccia, test;
- una risposta viene accettata **solo se ha il prefisso del comando** (`FA;` accetta solo `FA…;`, `RM5;` solo `RM5…;`);
- `?;` diventa un errore esplicito; frame non richiesti o in ritardo vengono scartati e mostrati nel log;
- 3 ms di pausa dopo ogni scrittura (Hamlib: 2 ms);
- byte non ASCII ricevuti → segnalati in esadecimale (tipico di baud rate sbagliato);
- USB scollegata → disconnessione pulita, senza blocchi; alla chiusura il PTT viene rilasciato (`TX0;`).

`src/FT991A.Cat/Ft991.cs` — tabelle modo, bande, calibrazione S-meter e potenza (da Hamlib `ft991.h`).

## Funzioni della finestra principale

Finestra compatta (circa 940×400, pensata per schermi 1366×768), solo barre, niente strumenti ad ago.
Nella barra del titolo: versione, potenza impostata, velocità CW, SPLIT e ora UTC (es. `FT-991A CTRL 0.2.0 · PWR 100 W · 20 WPM · 16:00 UTC`).

- **cambio di frequenza come in NBMODES** su VFO A e VFO B: rotella sopra una cifra = quella cifra, altrove ±1 kHz; clic sulla metà alta di una cifra = +1, sulla metà bassa = −1, clic destro = +1; clic accanto alle cifre = si scrive la frequenza in MHz. Niente in trasmissione
- casella kHz: Invio = VFO A, Shift+Invio = VFO B
- WIDTH in Hz reali secondo modo e NAR (tabella SH del manuale CAT); SHIFT, NOTCH e CONTOUR in Hz; NB su 10 e DNR su 15, livelli senza unità nel manuale
- banda e modo attivi accesi in verde; con il NOTCH acceso la scritta accanto alla barra è in grassetto
- **SPLIT**: ascolto su A, trasmissione su B (`FT3;` / `FT2;`, lettura `FT;`); UP 1 / UP 5 = B = A + 1/5 kHz e split; A→B, B→A, A⇄B
- S-meter in unità S (calibrazione Hamlib, provvisoria), PO in watt, ROS come rapporto (tabella Hamlib), ALC grezzo 0-255, avviso SWR ALTO
- riga DC: tensione di alimentazione e, in trasmissione, corrente assorbita (tabelle Hamlib, da verificare)
- **Efficienza RF** del finale: potenza RF ÷ (VDD × ID). Secondo i manuali ID (RM7) è la corrente dei soli finali, quindi i circuiti della radio non vanno tolti; se in ricezione ID supera 1 A il programma lo considera il totale e toglie i circuiti (2,2 A, regolabili). Verde oltre il 55%, giallo 45–55%, rosso sotto il 45%; avviso solo sotto il 20% (da 20 W in su, regolabile). Storico di ogni trasmissione in Impostazioni › Strumenti ed efficienza, nel file `%AppData%\FT991A-CTRL\efficienza-finale.csv`. Oltre 10 A la corrente è stimata: da verificare con un amperometro
- **38 lingue** (italiano di partenza): si sceglie in alto nella finestra Impostazioni e cambia subito in tutte le finestre; al primo avvio vale la lingua di Windows, se prevista. Restano in italiano i log su file, lo storico CSV e le tabelle TSV esportate; i nomi dei menu della radio sono quelli del manuale
- **multimetro ad ago** in una finestra separata (pulsante METER), ridimensionabile e spostabile su un altro monitor: S in ricezione; PO, ROS, ALC, ID, VDD o efficienza in trasmissione (ID e VDD anche in ricezione). In cifre: tensione, corrente e potenza del finale, potenza RF, totale stimato della radio (circuiti 2,2 A) e assorbimento in TX a zero RF (2,2 A + 3,0 A di riposo della coppia di finali, solo HF/50 MHz). «≈» = valore stimato, da verificare sulla radio
- **strumento a lancetta** nella finestra principale, al posto delle barre (idea di IZ7NLJ): S in ricezione; PO, ID, VDD, efficienza, ROS o ALC con un clic; S, PO, SWR e ALC restano in cifre sotto. Dalle Impostazioni › Strumenti ed efficienza si torna alle barre
- pulsanti **GitHub** e **Ko-fi**
- una sola copia aperta alla volta: la seconda avvisa «È già aperta una sessione di FT991A-CTRL: mi chiudo.»
- riconnessione automatica ogni 3 s se il cavo si stacca o la radio si spegne (pulsante Stop per annullare)
- log su file in `%AppData%\FT991A-CTRL\logs` (eventi ed errori, oppure tutto il traffico per le prove con la radio): mandalo per la diagnosi
- log **verboso dei soli errori** `errori-aaaammgg.log` nella stessa cartella (Impostazioni › «Errori dettagliati», attivo di default, 30 giorni): per ogni errore CAT, di connessione, rigctld, ponti, audio CW, DeepCW o imprevisto scrive contesto (porta, collegamento, VFO, modo, statistiche del poller), eccezione con lo stack e gli ultimi 40 frame CAT; lo stesso errore ripetuto entro 60 s viene solo contato
- Colonna fissa: PTT, MOX, TUNER on/off, TUNE (`AC002;`)
- Scheda **RX**: bande 160 m–70 cm (tutte via `BS`, codici del manuale CAT), modi, AF, RF, SQL, AGC con slider del **tempo di intervento** (FAST, MID, SLOW: 20–4000 ms, menu 001–003), NB, DNR, ATT, NAR, preamplificatore
- Scheda **FILTRI**: larghezza (`SH0`), shift (`IS0`), livello NB (`NL0`) e DNR (`RL0`), notch manuale (`BP00/BP01`), DNF (`BC0`), contour (`CO00/CO01`), APF (`CO02`)
- Scheda **TX**: potenza, MIC, processore e livello (`PR0`, `PL`), M-EQ (`PR1`), monitor (`ML0/ML1`), VOX, guadagno e ritardo (`VX/VG/VD`), messaggi vocali 1–5 (`PB01–05`)
- Scheda **CW · CLAR · MEM**: velocità keyer (`KS`), keyer (`KR`), break-in (`BI`), zero-in (`ZI`), clarifier RX/TX con ±10 Hz e CLR (`RT/XT/RU/RD/RC`), V/M, QMB salva/richiama (`QI/QR`)

I formati dei comandi seguono il driver `newcat` di Hamlib per il FT-991; non sono ancora stati provati sulla radio.

## Finestra CW

Pulsante **CW** nella finestra principale: finestra indipendente, si può spostare su un altro monitor, ridimensionare e ridurre a icona.

- **Audio**: dalla scheda USB della radio (Impostazioni › Audio per il decoder CW): driver **MME, WASAPI o WDM-KS**, scheda proposta in automatico («USB Audio CODEC»), pulsante **Prova 5 s** con il livello. Il livello si regola sulla radio con il menu 073 DATA OUT LEVEL. Con più «USB Audio CODEC» (più radio collegate) il programma riconosce quella sullo stesso cavo USB della porta CAT, senza trasmettere, e avvisa se se ne è scelta un'altra; la ritrova anche se Windows ne cambia il numero («5-», «6-»). Se la scheda sparisce (radio spenta, cavo staccato) il programma la ricerca ogni 3 s. La finestra CW avvisa se l'audio è saturo, muto o troppo basso; la cascata mostra 200–1400 Hz in CW e 200–3000 Hz negli altri modi.
- **Cascata orizzontale**: il tempo scorre verso destra, la frequenza è in verticale (200–1400 Hz); sotto, le lettere allineate ai segni che le hanno prodotte. Rotella: secondi visibili (3–20); Ctrl + rotella: intensità; Maiusc + rotella: bianco dei segnali forti.
- **Decoder**: **DeepCW** (rete neurale di e04, più precisa nel rumore, circa 2 s di ritardo; il testo provvisorio compare in grigio) o **Classico** (immediato). Il classico misura sempre velocità, **rapporto linea/punto e peso** e si adatta da solo (da 2:1 a 4:1, peso ±30 %): per esempio «24 WPM 2,8:1 peso +10%».
- **Pitch**: letto dalla radio (`KP`); con **Aggancio** il decoder segue il segnale più vicino entro ±100 Hz senza toccare la radio.
- **QSY**: un clic su una traccia porta la radio su quel segnale (`FA`), in CW e CW-R.
- **Pulisci** (Ctrl + Canc) svuota testo e decoder.

## Collegamento con altri programmi

**Server rigctld** (⚙ Impostazioni, attivo di default su `127.0.0.1:4532`). In WSJT-X, JTDX o MSHV: Radio = *Hamlib NET rigctl*,
server `127.0.0.1:4532`, PTT = CAT, Split = *Rig* (o *Fake It*). Gestisce frequenza, modo, PTT, split (`s/S/i/I`), A→B e scambio,
livelli (STRENGTH, RFPOWER, RFPOWER_METER(_WATTS), SWR, ALC, AF, RF, SQL, MICGAIN, KEYSPD), NB e NR. Più programmi insieme.

**Ribaltamento CAT su COM virtuali** (fino a due ponti). Con com0com si creano coppie di porte (es. COM11↔COM12, COM13↔COM14):
FT991A-CTRL apre un capo (COM11, COM13), l'altro programma apre l'altro capo come se fosse il FT-991A. Ogni comando passa dalla
coda unica e la risposta della radio torna al programma; `AI1;` viene ignorato. PTT opzionale dalle linee RTS o DTR del programma.

In entrambi i casi la porta vera della radio resta solo di FT991A-CTRL, quindi non ci sono conflitti.

## Finestra Log / Test

- traffico TX/RX con orario al millisecondo, copia negli appunti;
- **Test 1000 × FA;** — obiettivo: 1000 risposte corrette, 0 timeout;
- invio manuale di comandi (le impostazioni chiedono conferma);
- **Istantanea A / B** — lettura di EX001–EX153 e dei livelli principali, poi confronto.

## Studio DT GAIN

DT GAIN non compare tra i comandi del manuale CAT del FT-991A né nella sua tabella menu EX001–153 (ci sono solo 049 AM DATA GAIN e 078 FM PKT TX GAIN). Il firmware DSP fornito (`AH067_V0112.dat`) è un'immagine compressa/cifrata senza testo leggibile e non contiene la gestione CAT, quindi non è utile.

Procedura (solo letture, nessuna scrittura nella radio):

1. collega la radio, apri **MENU** e premi **Leggi tutti** (oppure **LOG / TEST** → **Istantanea A**, che include anche MG e i livelli);
2. sulla radio cambia DT GAIN (per esempio da 50 a 20);
3. premi di nuovo **Leggi tutti** (le voci cambiate diventano gialle; spunta «Solo cambiate») oppure **Istantanea B e confronta**.

Possibili esiti:
- compare una voce `EXnnn` → DT GAIN è un menu leggibile e si potrà impostare con `EXnnn…;`;
- cambia `MG` → in modo DATA il comando del guadagno microfono agisce su DT GAIN (prova a farlo in DATA-U);
- nessuna differenza → DT GAIN non è raggiungibile via CAT; resta la regolazione del livello audio dal lato PC.

## Compilazione

```powershell
dotnet build .\FT991A-CTRL.sln -c Release
dotnet test  .\FT991A-CTRL.sln -c Release
dotnet publish .\src\FT991A.Ctrl\FT991A.Ctrl.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
```

L'eseguibile è un unico file compresso (`EnableCompressionInSingleFile` nel progetto): circa 74 MB invece di 167; si decomprime in memoria all'avvio.

Ogni push su `main` avvia la GitHub Action `build`, che esegue i test e pubblica come artefatti l'eseguibile (`FT991A-CTRL-win-x64`) e l'installer (`FT991A-CTRL-setup`).
Un tag `v0.x.y` (es. `git tag v0.2.0 && git push origin v0.2.0`) crea anche una **Release**, che non scade, con l'installer `FT991A-CTRL-v0.x.y-setup.exe` e lo zip dell'exe.

L'installer (Inno Setup, script `installer/FT991A-CTRL.iss`) installa di default per il solo utente, senza diritti di amministratore (un dialogo permette di installare per tutti), crea il collegamento nel menu Start e, a scelta, sul desktop, chiede di chiudere il programma se è aperto e si installa sopra la versione precedente. Impostazioni e log in `%AppData%\FT991A-CTRL` restano anche dopo la disinstallazione.

## Test senza radio (simulatore)

`src/FT991A.Sim` contiene un FT-991A simulato lato CAT (modellato su `simft991.c` di Hamlib) e un trasporto in memoria con iniezione di guasti:
risposte a pezzi, ritardi, risposte tardive, frame non richiesti (Auto-Information), `?;`, byte spazzatura, radio muta,
perdite casuali, scrittura bloccata dall'handshake, cavo USB scollegato.

`tests/FT991A.Cat.Tests` (xUnit) verifica il CatController, il RadioPoller e il parsing contro il simulatore, incluso il test 1000 × `FA;`.
Il simulatore **non sostituisce** la prova con la radio: non può verificare il menu 033 / RTS reale, i codici `BS` reali né DT GAIN.

## Prossimi passi

1. Superare il test 1000 × FA; con la radio reale.
2. Taratura di ROS e ALC (procedura guidata nelle Impostazioni).
3. Memorie CW (`KY`/`KM`), quick split per modo, studio DT GAIN automatico.
4. Prova del decoder CW con la radio; multi-segnale nella banda audio.

## Riferimenti

- Yaesu FT-991A CAT Operation Reference Manual
- Hamlib `rigs/yaesu/ft991.c`, `ft991.h` (LGPL-2.1): parametri seriali, calibrazioni, codici modo

## Licenza

FT991A-CTRL è software libero: GNU General Public License v3.0 o successiva (file [LICENSE](LICENSE)).
Copyright (C) 2026 IC8TEM. Nessuna garanzia.

### Terze parti

- **Hamlib** (`rigs/yaesu/ft991.c`, `newcat.c`, `simft991.c`, LGPL-2.1): riferimento per comandi, tabelle di calibrazione (ROS, tensione, corrente, S-meter, PO) e simulatore; nessun file copiato nel programma.
- **CWKey** (github.com/IZ0JNY/CWKey) e **IP-TRX-CTRL** (github.com/ic8tem/IP-TRX-CTRL), GPL-3.0: decoder CW classico, DeepCW in C#, spettro e cascata (`src/FT991A.Cw`, `CwWaterfall.cs`).
- **DeepCW** (github.com/e04/deepcw-engine), licenza MIT: modello neurale `models/model_narrow.onnx` (`models/LICENSE-DeepCW.txt`).
- **PortAudio** e **PortAudioSharp2**, licenza MIT: ingresso audio MME, WASAPI e WDM-KS.
- **ONNX Runtime** (Microsoft), licenza MIT.
- **.NET 8 / WPF** (Microsoft), licenza MIT.
