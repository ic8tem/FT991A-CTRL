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

- VFO A grande (rotella: 100 Hz, Shift 10 Hz, Ctrl 1 kHz; inserimento diretto in kHz), VFO B, A→B, A⇄B
- S-meter in unità S (calibrazione Hamlib, indicata come provvisoria), PO in watt, SWR e ALC (valori grezzi 0-255)
- Bande 160–6 m tramite band stack (`BS`); 60 m, 2 m e 70 cm impostando la frequenza (Hamlib numera diversamente questi codici BS)
- Modi LSB, USB, CW, CW-R, AM, FM, DATA-L, DATA-U, RTTY, C4FM
- AF, RF, SQL, MIC, potenza; NB, DNR, ATT, preamplificatore IPO/AMP1/AMP2; PTT

## Finestra Log / Test

- traffico TX/RX con orario al millisecondo, copia negli appunti;
- **Test 1000 × FA;** — obiettivo: 1000 risposte corrette, 0 timeout;
- invio manuale di comandi (le impostazioni chiedono conferma);
- **Istantanea A / B** — lettura di EX001–EX153 e dei livelli principali, poi confronto.

## Studio DT GAIN

DT GAIN non compare tra i comandi del manuale CAT del FT-991A. Il firmware DSP fornito (`AH067_V0112.dat`) è un'immagine compressa/cifrata senza testo leggibile e non contiene la gestione CAT, quindi non è utile.

Procedura (solo letture, nessuna scrittura nella radio):

1. collega la radio, apri **LOG / TEST**, premi **Istantanea A**;
2. sulla radio cambia DT GAIN (per esempio da 50 a 20);
3. premi **Istantanea B e confronta**.

Possibili esiti:
- compare una voce `EXnnn` → DT GAIN è un menu leggibile e si potrà impostare con `EXnnn…;`;
- cambia `MG` → in modo DATA il comando del guadagno microfono agisce su DT GAIN (prova a farlo in DATA-U);
- nessuna differenza → DT GAIN non è raggiungibile via CAT; resta la regolazione del livello audio dal lato PC.

## Compilazione

```powershell
dotnet build .\FT991A-CTRL.sln -c Release
dotnet test  .\FT991A-CTRL.sln -c Release
dotnet publish .\src\FT991A.Ctrl\FT991A.Ctrl.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Ogni push su `main` avvia la GitHub Action `build`, che esegue i test e pubblica l'eseguibile come artefatto `FT991A-CTRL-win-x64`.

## Test senza radio (simulatore)

`src/FT991A.Sim` contiene un FT-991A simulato lato CAT (modellato su `simft991.c` di Hamlib) e un trasporto in memoria con iniezione di guasti:
risposte a pezzi, ritardi, risposte tardive, frame non richiesti (Auto-Information), `?;`, byte spazzatura, radio muta,
perdite casuali, scrittura bloccata dall'handshake, cavo USB scollegato.

`tests/FT991A.Cat.Tests` (xUnit) verifica il CatController, il RadioPoller e il parsing contro il simulatore, incluso il test 1000 × `FA;`.
Il simulatore **non sostituisce** la prova con la radio: non può verificare il menu 033 / RTS reale, i codici `BS` reali né DT GAIN.

## Prossimi passi

1. Superare il test 1000 × FA; con la radio reale.
2. Calibrare SWR e ALC.
3. Filtri (SH0, NA0), AGC, notch, contour, VOX, memorie.
4. Audio USB e decoder CW (dal decoder di IP-TRX-CTRL) nella finestra CW.

## Riferimenti

- Yaesu FT-991A CAT Operation Reference Manual
- Hamlib `rigs/yaesu/ft991.c`, `ft991.h` (LGPL-2.1): parametri seriali, calibrazioni, codici modo
