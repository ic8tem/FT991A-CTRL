#!/usr/bin/env python3
"""Controllo delle traduzioni di FT991A-CTRL (src/FT991A.Ctrl/lingue).

  python3 tools/controlla-lingue.py            controlla tutto; esce con 1 se c'è un errore
  python3 tools/controlla-lingue.py --chiavi   riscrive lingue/chiavi.txt dai testi trovati nel codice
  python3 tools/controlla-lingue.py --uguali   elenca anche le voci rimaste uguali all'italiano (da guardare a mano)
  python3 tools/controlla-lingue.py --larghezze [font.ttf]   stima la larghezza dei testi nei punti stretti (serve Pillow)

Una voce non tradotta non è un guasto del programma (si vede l'italiano), ma qui è segnalata come errore.
"""
import collections, pathlib, re, sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "FT991A.Ctrl"
DIR = APP / "lingue"
CODICI = ("en de fr es pt pt-br nl sv nb da is et lv lt pl cs hu ro el ru uk tr af ar he ur hi bn th id tl "
          "zh zh-tw ja ko sk sl").split()

# Sigle, comandi e nomi uguali in ogni lingua: scritte sui comandi della radio, indirizzi, unità di misura.
NON_TRADURRE = {
    "FT-991A", "CTRL", "FT-991A CTRL", "FT-991A CTRL — CW", "GitHub", "♥ Ko-fi", "MENU", "METER", "LOG / TEST",
    "VFO A", "VFO B", "TX", "RX", "kHz", "SPLIT", "UP 1", "UP 5", "A→B", "B→A", "A⇄B", "S", "PO", "SWR", "ALC", "DC",
    "LSB", "USB", "CW", "CW-R", "AM", "FM", "RTTY-L", "RTTY-U", "DATA-L", "DATA-U", "DATA-FM", "C4FM",
    "AF", "RF", "SQL", "AGC", "AGC (GT0)", "OFF", "FAST", "MID", "SLOW", "AUTO", "t", "NB", "DNR", "ATT", "NAR", "IPO", "AMP 1", "AMP 2",
    "WIDTH", "SHIFT", "NOTCH", "CONTOUR", "DNF", "CONT", "APF", "RESET", "PWR", "MIC", "PROC", "MONI", "VOX G", "VOX D", "M-EQ", "VOX",
    "VOX (VX)", "Monitor (ML0)", "Contour (CO00)", "Noise blanker", "Break-in (BI)", "Audio peak filter, CW (CO02)",
    "CW · CLAR · MEM", "SPEED", "KEYER", "BK-IN", "ZERO-IN", "CLARIFIER", "CLR", "V/M", "QMB STO", "QMB RCL",
    "PTT", "MOX", "TUNER", "TUNE", "Handshake", "Driver", "DeepCW", "UTC", "RF W", "V", "A", "ID", "VDD", "IDQ", "η %", "ID (RM7) 0–25 A", "VDD (RM8) 10–16 V",
    "FT-991A: 2,2 A", "HF/50 MHz: 2 × 1,5 A", "IDQ: 0–10 A", "OK", "Test 1000 × FA;",
    "— WPM", "● CAT {0}", "rigctld :{0}{1}", "{0:0} dBFS · {1} Hz{2}", "Pitch {0} Hz", "Stop",
}
NON_TRADURRE |= {"https://ko-fi.com/ic8tem", "https://github.com/ic8tem/FT991A-CTRL"}
SEGNAPOSTO = re.compile(r"\{\d+(?::[^}]*)?\}")
STRINGA = r'"((?:[^"\\]|\\.)*)"'


def da_tradurre(s):
    nudo = SEGNAPOSTO.sub("", s)
    return any(c.isalpha() for c in nudo) and s.strip() not in NON_TRADURRE


def csharp(s):
    return s.replace('\\"', '"').replace("\\n", "\n").replace("\\\\", "\\")


def chiavi_dal_codice():
    trovate = collections.OrderedDict()

    def add(s):
        if da_tradurre(s):
            trovate.setdefault(s, None)

    for f in sorted(APP.glob("*.xaml")):
        for el in ET.parse(f).iter():
            for nome in ("Title", "Header", "Text", "Content", "ToolTip"):
                v = el.get(nome)
                if v and not v.startswith("{"):
                    add(v)
    for f in sorted(APP.glob("*.cs")):
        testo = f.read_text(encoding="utf-8")
        for m in re.finditer(r"Lang\.(?:M|T)\(\s*(" + STRINGA + r"(?:\s*\+\s*" + STRINGA + r")*)", testo):
            add("".join(csharp(p) for p in re.findall(STRINGA, m.group(1))))
        if re.search(r"Lang\.(?:M|T)\(\s*\$", testo):
            sys.exit(f"{f.name}: Lang.M/T con una stringa interpolata: usare i segnaposto {{0}}")
    # testi in tabelle o costanti
    s = (APP / "SettingsWindow.xaml.cs").read_text(encoding="utf-8")
    for m in re.finditer(r"\(BridgePttLine\.\w+, " + STRINGA + r"\)", s):
        add(csharp(m.group(1)))
    s = (APP / "MenuWindow.xaml.cs").read_text(encoding="utf-8")
    add(csharp(re.search(r"const string NoReply = " + STRINGA, s).group(1)))
    s = (APP / "Lang.cs").read_text(encoding="utf-8")
    blocco = re.search(r"LibraryMessages =\s*\{(.*?)\n    \};", s, re.S).group(1)
    for m in re.finditer(STRINGA, blocco):
        add(csharp(m.group(1)))
    return list(trovate)


def esc(s):
    return s.replace("\n", "\\n")


def leggi(f):
    voci, doppie = {}, []
    for n, riga in enumerate(f.read_text(encoding="utf-8").split("\n"), 1):
        riga = riga.rstrip("\r").lstrip("\ufeff")
        if not riga or riga[0] == "#":
            continue
        if riga.count("\t") != 1:
            print(f"{f.name}:{n}: riga senza un solo TAB")
            continue
        k, v = riga.split("\t")
        if k in voci:
            doppie.append(k)
        voci[k] = v
    return voci, doppie


def librerie():
    """Ogni modello di Lang.LibraryMessages deve esistere ancora nelle librerie."""
    sorgenti = "\n".join(f.read_text(encoding="utf-8") for d in ("FT991A.Cat", "FT991A.Cw", "FT991A.Ctrl")
                         for f in (ROOT / "src" / d).rglob("*.cs") if "obj" not in f.parts and f.name != "Lang.cs")
    s = (APP / "Lang.cs").read_text(encoding="utf-8")
    blocco = re.search(r"LibraryMessages =\s*\{(.*?)\n    \};", s, re.S).group(1)
    err = 0
    for m in re.finditer(STRINGA, blocco):
        for pezzo in SEGNAPOSTO.split(m.group(1)):
            pezzo = pezzo.strip(" ·")
            if len(pezzo) > 3 and pezzo not in sorgenti:
                print(f"Lang.LibraryMessages: «{pezzo}» non c'è più nel codice delle librerie")
                err += 1
    return err


# ---- larghezze: Segoe UI non è libero, si misura con Liberation Sans (Arial), che è larga quanto o poco più.

def larghezze(percorso):
    from PIL import ImageFont
    base = pathlib.Path("/usr/share/fonts")
    altri = {"hi": "**/FreeSans.ttf", "bn": "**/FreeSans.ttf", "th": "**/Loma.otf", "ar": "**/DejaVuSans.ttf", "ur": "**/DejaVuSans.ttf",
             "he": "**/DejaVuSans.ttf", "zh": "**/wqy-zenhei.ttc", "zh-tw": "**/wqy-zenhei.ttc", "ja": "**/wqy-zenhei.ttc",
             "ko": "**/wqy-zenhei.ttc"}
    memo = {}

    def larga(c, testo, px, grassetto=False):
        k = (c, px, grassetto)
        if k not in memo:
            f = next(base.glob(altri[c]), None) if c in altri else None
            f = f or percorso or next(base.glob("**/LiberationSans-Bold.ttf" if grassetto else "**/LiberationSans-Regular.ttf"))
            memo[k] = ImageFont.truetype(str(f), px * 10), (1.07 if grassetto and c in altri else 1)
        f, k2 = memo[k]
        return max(f.getlength(r) for r in testo.split("\\n")) / 10 * k2

    def righe(c, testo, px, spazio):
        # a capo tra le parole; giapponese, cinese e thai vanno a capo ovunque
        if c in ("zh", "zh-tw", "ja", "th"):
            return int(larga(c, testo, px) / (spazio - px)) + 1
        n, riga = 1, ""
        for parola in testo.split():
            prova = (riga + " " + parola).strip()
            if larga(c, prova, px) > spazio and riga:
                n, riga = n + 1, parola
            else:
                riga = prova
        return n

    PULSANTE = 22      # margine, bordo e spazio interno dei pulsanti
    guai = 0

    def dice(c, dove, valore, limite, testo=""):
        nonlocal guai
        if valore > limite:
            guai += 1
            print(f"{c}: {dove}: {valore:.0f} su {limite:.0f}  {testo}")

    for c in ["it"] + CODICI:
        voci = leggi(DIR / (c + ".txt"))[0] if c != "it" and (DIR / (c + ".txt")).exists() else {}
        if c != "it" and not voci:
            continue
        T = lambda k: voci.get(k, k)
        W = lambda k, px=12, b=False: larga(c, T(k), px, b)
        P = lambda k: larga("en", k, 12)
        # barra in alto della finestra principale: 924 px in tutto
        fissi = larga("en", "FT-991A", 16, True) + larga("en", " CTRL", 16) + 12 + 8 + 10
        fissi += sum(P(t) + PULSANTE for t in ("GitHub", "♥ Ko-fi", "MENU", "LOG / TEST")) + 44 + W("⚙ Impostazioni") + PULSANTE
        porta = larga("en", "COM12 · 38400 · RTS/CTS", 11)
        connetti = max(90, W("Connetti") + PULSANTE)
        dice(c, "barra, scollegato", fissi + connetti + porta + W("● DISCONNESSO"), 924)
        dice(c, "barra, senza porta", fissi + connetti + W("nessuna porta: apri ⚙ Impostazioni", 11) + W("● DISCONNESSO"), 924)
        dice(c, "barra, collegato", fissi + max(90, W("Disconnetti") + PULSANTE) + porta + P("● CAT COM12"), 924)
        for k, px, b, spazio in (("NB LIV", 11, False, 56), ("DNR LIV", 11, False, 56), ("MESSAGGI VOCALI", 11, False, 142),
                                 ("MEMORIE", 11, False, 152), ("Efficienza RF", 11, False, 240), ("SWR ALTO", 12, True, 106),
                                 ("Porta (lato radio)", 11, False, 130), ("Ponte 1", 12, False, 58), ("Classico", 12, False, 84),
                                 ("PTT dalle linee del programma", 11, False, 370),
                                 ("Connetti all'avvio", 12, False, 440), ("Riconnetti da solo se la porta sparisce", 12, False, 420),
                                 ("AUDIO PER IL DECODER CW", 12, True, 570), ("RIBALTAMENTO CAT SU COM VIRTUALI  (com0com)", 12, True, 570),
                                 ("WDM-KS  (latenza minima, a volte capriccioso)", 12, False, 420), ("eventi ed errori (consigliato)", 12, False, 420),
                                 ("Strumento a lancetta nella finestra principale", 12, False, 570),
                                 ("Non avvisare più fino alla prossima apertura del programma", 12, False, 375)):
            dice(c, "testo", W(k, px, b), spazio, T(k))
        dice(c, "righe scheda FILTRI", righe(c, T("Doppio clic su SHIFT = 0. La larghezza è l'indice del menu SH0: il valore in Hz dipende dal modo (SSB, CW, DATA)."), 11, 142), 10)
        dice(c, "righe scheda TX", righe(c, T("Riproduce le memorie del voice keyer (PB01–PB05). Le memorie CW non sono ancora gestite."), 11, 142), 7)
        for k in ("Porta CAT", "Velocità", "Lettura stato ogni", "Log su file", "Ingresso RX", "Prova"):
            for parola in T(k).split():
                dice(c, "etichetta delle Impostazioni", larga(c, parola, 11), 126, T(k))
        colonne = 112 + 50 + 44 + 44 + W("Efficienza") + 14 + sum(max(m, W(k) + 14) for k, m in (("Banda", 54), ("Modo", 64), ("Finale W", 62), ("ROS", 42)))
        dice(c, "tabella dell'efficienza", colonne, 575)
        riga = larga(c, T("{0:0} WPM  {1:0.0}:1  peso {2}{3:0}%  S/N {4:0} dB"), 13) * 1.1
        dice(c, "barra della finestra CW", W("Decoder", 11) + 4 + 110 + W("Aggancio") + 34 + 14 + riga + W("Audio…") + PULSANTE + W("✕ Pulisci") + PULSANTE, 888)
        menu = max(94, W("Leggi tutti") + PULSANTE) + W("Interrompi") + PULSANTE + W("Filtro") + 18 + 150 + W("Solo cambiate") + 34 + W("Salva…") + W("Copia") + 2 * PULSANTE
        dice(c, "barra della finestra MENU", menu, 860)
        dice(c, "avviso di riga in basso", max(W(k) for k in ("Un ponte non può usare la porta della radio",)), 800)
    print("larghezze stimate:", "tutto a posto" if not guai else f"{guai} testi troppo larghi")
    return guai


def controlla(chiavi, uguali):
    err = librerie()
    attese = {esc(k) for k in chiavi}
    elenco = {r for r in (DIR / "chiavi.txt").read_text(encoding="utf-8").split("\n") if r and r[0] != "#"}
    for k in sorted(attese ^ elenco):
        print(f"chiavi.txt: {'manca' if k in attese else 'di troppo'}: {k}")
        err += 1
    ammessi = {c + ".txt" for c in CODICI} | {"chiavi.txt"}
    for f in DIR.iterdir():
        if f.name not in ammessi:
            print(f"file non previsto: {f.name}")
            err += 1
    for c in CODICI:
        f = DIR / (c + ".txt")
        if not f.exists():
            print(f"{c}: manca il file")
            err += 1
            continue
        voci, doppie = leggi(f)
        problemi = [f"voce doppia: {k}" for k in doppie]
        problemi += [f"manca: {k}" for k in attese if k not in voci]
        problemi += [f"di troppo: {k}" for k in voci if k not in attese]
        stessi = []
        for k, v in voci.items():
            if sorted(SEGNAPOSTO.findall(k)) != sorted(SEGNAPOSTO.findall(v)):
                problemi.append(f"segnaposto diversi: {k} => {v}")
            if re.sub(r"\{\d+(?::[^}]*)?\}", "", v).count("{") or not v.strip():
                problemi.append(f"graffe sbagliate o voce vuota: {k} => {v}")
            if (len(k) - len(k.lstrip()), len(k) - len(k.rstrip())) != (len(v) - len(v.lstrip()), len(v) - len(v.rstrip())):
                problemi.append(f"spazi iniziali/finali: {k!r} => {v!r}")
            if k.count("\\n") != v.count("\\n"):
                problemi.append(f"a capo diversi: {k} => {v}")
            # sigle e numeri del testo italiano: se spariscono, la voce è forse scalata di una riga
            for t in set(re.findall(r"\b(?:EX\d{3}|0\d\d|RM\d|[A-Z]{2}\d?;|WASAPI|WSJT-X|DATA OUT LEVEL|DT GAIN|com0com|Hamlib|rigctld|USB)", k)):
                if t not in v:
                    problemi.append(f"manca «{t}»: {k} => {v}")
            if k == v:
                stessi.append(k)
        for p in problemi:
            print(f"{c}: {p}")
        err += len(problemi)
        if uguali and stessi:
            print(f"{c}: uguali all'italiano ({len(stessi)}): " + " | ".join(stessi))
    print(f"{len(attese)} chiavi, {len(CODICI)} lingue più l'italiano: " + ("tutto a posto" if not err else f"{err} problemi"))
    return err


if __name__ == "__main__":
    chiavi = chiavi_dal_codice()
    if "--chiavi" in sys.argv:
        DIR.mkdir(exist_ok=True)
        (DIR / "chiavi.txt").write_text("# Testi italiani da tradurre: scritto da tools/controlla-lingue.py --chiavi\n"
                                        + "\n".join(map(esc, chiavi)) + "\n", encoding="utf-8")
        print(len(chiavi), "chiavi")
    elif "--larghezze" in sys.argv:
        resto = sys.argv[sys.argv.index("--larghezze") + 1:]
        sys.exit(1 if larghezze(resto[0] if resto else None) else 0)
    else:
        sys.exit(1 if controlla(chiavi, "--uguali" in sys.argv) else 0)
