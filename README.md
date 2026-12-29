# <img src="assets/icon-256.png" width="48" align="top" alt=""> Condor2NMEA

Windows-Programm, das **alle Datenquellen von Condor 3** zusammenführt und als sauberes NMEA per TCP/UDP an
XCSoar, LK8000, SeeYou Navigator & Co. weitergibt – inklusive **eigenem virtuellem COM-Port** (über com0com),
sodass HW VSP3 o. ä. nicht mehr nötig ist.

Du fliegst **X-Plane 12**? Dafür gibt es das Schwesterprogramm [**Xplane2nmea**](#xplane2nmea-für-x-plane-12) für Windows und Mac.

| Eingang | Woher | Was |
|---|---|---|
| NMEA | Condor → virtueller COM-Port | `$GPRMC`, `$GPGGA`, `$LXWP0` (Position, Baro-Höhe, TAS, TE-Vario, Wind) |
| UDP | `UDP.ini` (Port 55278) | Netto, pneumatisches/E-Vario, Lage, Drehraten, G-Last, MC, Wasser, Klappen, Funkfrequenz, HUD-Meldungen … |
| Spectate | `Condor3\Logs\Spectate.json` oder `http://localhost:8080/allPilots` | alle Multiplayer-Flugzeuge → FLARM-Verkehr |

| Ausgabe | Sätze |
|---|---|
| GPS | `$GPRMC` (mit Datum), `$GPGGA` (Geoid-Separation 0.0 → keine 40-m-Höhenfehler in XCSoar) |
| LX | `$LXWP0` wie Condor (TAS in Feld 1), optional `$LXWP2` (MacCready) |
| FLARM | `$PFLAA` und `$PFLAU` nach FLARM Data Port ICD (FTD-012 7.23) mit berechneten Kollisionswarnungen (Stufe 1–3, siehe [docs/FLARM-Warnungen.md](docs/FLARM-Warnungen.md)), `$PFLAM` (Pilot, Wettbewerbskennung, Kennzeichen, Muster) |
| OpenVario | `$POV` (TE, unkompensiert, TAS, G-Last) für ein zweites XCSoar-Gerät |
| Raw | Condor-NMEA unverändert |
| Cloudbase | eigene Sätze `$PCBC,DATA/INFO/EVENT` mit Netto, IAS, Lage, G-Last, Höhe über Grund, MacCready, Ballast, Klappen, Funkfrequenz, Rennstand und Condor-Meldungen – siehe [docs/PCBC.md](docs/PCBC.md) |

## Schnellstart

`Condor2NMEA.exe` starten. Bis alles einmal eingerichtet ist, öffnet sich die **Einrichtung**: ein Assistent, der Schritt für Schritt
durch fünf Schritte führt, erledigte Schritte selbst erkennt und überspringt (*Alle Schritte zeigen* blendet alle auf einmal ein):

1. **com0com installieren** – der Knopf *com0com installieren und Port anlegen* lädt die **signierte Version 2.2.2.0**
   ([`com0com-2.2.2.0-x64-fre-signed.zip`](https://sourceforge.net/projects/com0com/files/com0com/2.2.2.0/com0com-2.2.2.0-x64-fre-signed.zip/download)),
   prüft die Datei gegen eine feste SHA-256-Prüfsumme, installiert sie still und legt gleich den COM-Port an. Windows fragt einmal nach
   Administratorrechten und, beim ersten Mal, ob die Gerätesoftware von „Steven William Hatchett“ installiert werden soll – beides bestätigen
   (die Abfrage liegt manchmal hinter anderen Fenstern). Version 3.0 ist nur testsigniert und wird von Windows 10/11 nicht geladen;
   Condor2NMEA erkennt sie und warnt. Die Installation von Hand ist weiter möglich (aufklappbar in der Einrichtung).
2. **Virtuellen COM-Port anlegen** – erledigt Schritt 1 schon mit; sonst ein Klick. Es entsteht z. B. `COM9` für Condor ↔ `CNCB0` für Condor2NMEA.
3. **Condor-Ausgaben einschalten** – in Condor *Setup → Options → NMEA output* den angezeigten Port wählen; „UDP-Ausgabe einrichten“ schreibt die `UDP.ini` (mit Sicherung).
   Fliegt Condor, kommt aber kein NMEA auf dem Port an, weist Condor2NMEA darauf hin.
4. **Condor starten und fliegen** – Condor erst *nach* dem Anlegen des Ports starten.
5. **Flugcomputer verbinden** – in XCSoar *Konfiguration → Geräte → Gerät A*: Port **TCP-Client**, angezeigte IP-Adresse, Port **4353**,
   Treiber **Condor Soaring Simulator 3**. *Firewall freigeben* erlaubt Verbindungen zu den TCP-Ausgängen in allen Netzwerken
   (auch „Öffentlich“) und hebt Sperren auf, die Windows für Condor2NMEA angelegt hat.

Die **Übersicht** zeigt danach auf einen Blick, ob Daten aus Condor ankommen und ob der Flugcomputer verbunden ist, dazu Höhe, Fahrt,
Vario, Netto, Wind und MacCready. Hakt es, nennt die Statuskarte die wahrscheinliche Ursache und führt mit einem Knopf zum passenden
Schritt der Einrichtung. IP-Adresse und Port lassen sich einzeln kopieren. Unter **Verkehr** gibt es ein Radar der Multiplayer-Flugzeuge
und eine Auswahl des eigenen Flugzeugs (automatisch oder manuell aus der Liste der Piloten), der **NMEA-Monitor** zeigt alle Sätze.
Weitere Geräte (z. B. ein zweites XCSoar-Gerät mit Profil *OpenVario* oder den umgekehrten Verbindungsweg *TCP-Client*) legst du unter
**Einstellungen → Ausgänge** an.

Beim **Minimieren** wandert Condor2NMEA in den Infobereich neben der Uhr und arbeitet weiter; ein farbiger Punkt am Symbol zeigt den
Zustand (grün: alles verbunden, gelb: wartet, rot: Problem, grau: gestoppt). Fenstergröße und -position merkt sich das Programm.
Beim Start fragt es GitHub, ob es eine neuere Version gibt, und zeigt dann einen Hinweis (abschaltbar unter *Einstellungen → Programm*).

### Flugcomputer erreicht den PC nicht

Zeigt der Ausgang „Wartet auf Verbindung“, lauscht Condor2NMEA bereits; dann liegt es fast immer am Netzwerk:

- **Falsche IP-Adresse.** VPN-Programme wie Hamachi, Radmin VPN, ZeroTier oder Tailscale und virtuelle Adapter (Hyper-V, WSL,
  VirtualBox) bringen eigene Adressen mit, z. B. `25.x.x.x` bei Hamachi. Das Handy im WLAN erreicht sie nicht.
  Condor2NMEA zeigt die WLAN- oder LAN-Adresse zuerst an und nennt den Adapter darunter; alle anderen Adressen stehen unter
  *Andere Adressen dieses PCs*. Im Zweifel mit `ipconfig` vergleichen.
- **Firewall.** Die Einrichtung (Schritt 5) zeigt, ob die Windows-Firewall die Ports freigibt; *Firewall freigeben* legt die Regel
  für alle Netzwerkprofile an, auch für „Öffentlich“, und hebt Sperren auf, die Windows nach einer abgelehnten Abfrage angelegt hat.
- **Gast-WLAN oder Client-Isolation** im Router: Handy und PC müssen sich gegenseitig sehen dürfen.
- **iPhone:** In *Einstellungen → Datenschutz → Lokales Netzwerk* muss der Flugcomputer (z. B. Cloudbase) eingeschaltet sein.
- **Port:** XCSoar 4353, Cloudbase 4354.

### Ohne COM-Port

Ist kein NMEA vorhanden, verwendet Condor2NMEA die eigene Position aus Spectate.json (1 Hz) und die übrigen Werte aus UDP.
Das eigene Flugzeug wird über `"selected":"True"` in Spectate.json erkannt oder über die eingestellte Wettbewerbskennung.

## Kommandozeile

```
condor2nmea run [--settings datei] [--replay aufnahme.c2nrec] [--speed 4] [--out]
condor2nmea com0com list | create [COM-Nummer] | remove <index>
condor2nmea com0com download | install [COM-Nummer]
condor2nmea firewall [--fix]
condor2nmea version
condor2nmea udp-ini [--condor C:\Condor3] [--apply]
condor2nmea convert-logs --nmea nmea.txt --udp udplog.txt --spectate Spectate.json -o aufnahme.c2nrec
condor2nmea default-settings
```

Einstellungen liegen in `%APPDATA%\Condor2NMEA\settings.json`. Mit *Aufzeichnung* werden alle Eingangsdaten in
`%APPDATA%\Condor2NMEA\recordings\*.c2nrec` gespeichert und lassen sich mit `--replay` ohne Condor abspielen.

## Xplane2nmea für X-Plane 12

<img src="assets/xplane2nmea/icon-256.png" width="48" align="left" alt=""> Xplane2nmea gibt die Flugdaten aus **X-Plane 12** im selben Format an XCSoar, LK8000, Cloudbase & Co. weiter. Es läuft unter
**Windows 10/11** und **macOS ab Version 12**. Treiber, COM-Port und Plugin sind nicht nötig: Es fragt die Werte über X-Planes
eingebaute UDP-Schnittstelle ab (RREF, Port 49000).

### Installieren

| System | Datei | Erster Start |
|---|---|---|
| Windows | `Xplane2nmea-win-x64.zip` | `Xplane2nmea.exe` starten |
| Mac mit Apple-Prozessor (M1 und neuer) | `Xplane2nmea-mac-arm64.zip` | siehe unten |
| Mac mit Intel-Prozessor | `Xplane2nmea-mac-x64.zip` | siehe unten |

**Erster Start auf dem Mac:** Das Programm ist nicht von Apple beglaubigt, deshalb blockiert macOS den ersten Start.

1. ZIP-Datei öffnen, `Xplane2nmea` in den Ordner *Programme* ziehen und starten. Die Meldung mit *Fertig* schließen.
2. *Systemeinstellungen → Datenschutz & Sicherheit* öffnen, nach unten scrollen und bei „Xplane2nmea“ auf *Dennoch öffnen* klicken.
3. Fragt macOS nach eingehenden Netzwerkverbindungen oder dem lokalen Netzwerk: *Erlauben*.

### Einrichten

1. In X-Plane unter *Einstellungen → Netzwerk* eingehende Verbindungen erlauben („Accept incoming connections“). In der Datenausgabe
   ist nichts einzustellen. Dann einen Flug laden. Xplane2nmea erkennt X-Plane auch, wenn es später gestartet wird.
2. In XCSoar *Konfiguration → Geräte → Gerät A*: Port **TCP-Client**, die angezeigte IP-Adresse, Port **4353**, Treiber
   **Condor Soaring Simulator 3** (er passt auch für X-Plane). Cloudbase verbindet sich mit Port **4354**.

Läuft X-Plane auf einem anderen Computer, dessen IP-Adresse unter *Einstellungen → X-Plane* eintragen. Findet der Flugcomputer den
Computer nicht, hilft [dieser Abschnitt](#flugcomputer-erreicht-den-pc-nicht). Condor2NMEA und Xplane2nmea benutzen dieselben Ports
und können deshalb nicht gleichzeitig laufen.

### Was übertragen wird

| Wert | Quelle in X-Plane |
|---|---|
| Position, Höhe über Meer, Kurs und Geschwindigkeit über Grund, IAS, TAS, Lage, G-Last, Höhe über Grund, Wind, Funkfrequenz, Uhrzeit | Datarefs, 10 Hz (Frequenz und Uhrzeit 1 Hz) |
| TE-Vario | aus Steigrate und TAS berechnet |
| Wölbklappenstellung | Raste des Klappenhebels, 0 = erste Stellung: `flap_handle_request_ratio` × `acf_flap_detents`. Leer bei Flugzeugen ohne Klappen. Flugzeuge, die ihre Klappen mit einem eigenen Plugin steuern, melden sie eventuell nicht. |
| Wasserballast | abwerfbare Last (`m_jettison`), erst sobald etwas an Bord war |
| Verkehr als FLARM-Ziele | X-Planes TCAS-Ziele: KI-Flugzeuge, LiveTraffic, Online-Netzwerke; höchstens 30, Flugzeugtyp „unbekannt“ |
| Netto | experimentell, ab Werk aus: X-Planes Vertikalwind am Flugzeug. Ob er die Thermik enthält, ist nicht dokumentiert. |

Alle Datarefs stehen in X-Planes [amtlicher Liste](https://developer.x-plane.com/datarefs/). MacCready, Rennstand und Meldungen gibt es
mit X-Plane nicht.

Einstellungen und Aufzeichnungen liegen unter Windows in `%APPDATA%\Xplane2nmea`, auf dem Mac in
`~/Library/Application Support/Xplane2nmea`. `condor2nmea run --replay` spielt auch Aufzeichnungen aus Xplane2nmea ab.

## Bauen

```
dotnet build Condor2Nmea.sln
dotnet test tests/Condor2Nmea.Tests
dotnet publish src/Condor2Nmea.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
dotnet publish src/Xplane2Nmea.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

Auf einem Mac baut `packaging/macos/bundle.sh arm64 publish` (oder `x64`) das Programm `Xplane2nmea.app` samt ZIP-Datei. Tests und
Xplane2nmea lassen sich auf Windows, macOS und Linux bauen, Condor2NMEA nur auf Windows.

Condor2NMEA ist ein reines Windows-Programm (.NET 8, WPF mit [WPF-UI](https://github.com/lepoco/wpfui) im Fluent-Design),
Xplane2nmea benutzt .NET 8 und [Avalonia](https://avaloniaui.net), weil WPF nicht auf dem Mac läuft.
GitHub Actions baut bei jedem Push auf einen Arbeitsbranch (nicht beim Öffnen eines PRs, nicht beim Merge auf `main`, nicht bei reinen Doku-Änderungen) und stellt `Condor2NMEA.exe`, `condor2nmea.exe` und Xplane2nmea für Windows und Mac als Artefakte bereit. Von Hand startbar unter Actions → build → Run workflow.

**Release:** Ein Tag wie `v0.2` (`git tag v0.2 && git push origin v0.2`) baut genau diese Version und veröffentlicht
die ZIP-Dateien beider Programme als GitHub-Release (Vorabversion; existiert das Release schon, werden nur die ZIP-Dateien ersetzt).
Beide Programme zeigen dann bei allen Nutzern mit älterer Version einen Hinweis auf das neue Release.

## Projektstruktur

```
src/Condor2Nmea.Core      Parser (NMEA, UDP, Spectate, X-Plane), Datenfusion, Verkehr, Satz-Generatoren, Einstellungen
src/Condor2Nmea.Runtime   Quellen (COM, UDP, Spectate, X-Plane), Ausgänge (TCP-Server/-Client, UDP), Engine, com0com, UDP.ini
src/Condor2Nmea.Cli       Kommandozeile
src/Condor2Nmea.App       Condor2NMEA: WPF-Oberfläche
src/Xplane2Nmea.App       Xplane2nmea: Avalonia-Oberfläche für Windows und macOS
packaging/macos/          Paket für den Mac
assets/                   App-Icon als SVG (icon-small.svg für 16–24 px); daraus erzeugt: App/Assets/Condor2NMEA.ico; xplane2nmea/ für Xplane2nmea
tests/                    xUnit-Tests mit (anonymisierten) echten Condor-3-Mitschnitten und einem nachgebildeten X-Plane
docs/PLAN.md              Entwurf
```
