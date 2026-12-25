# ClipStudio v2 – Plan (Video, RAM-Replay, MKV-Bibliothek, Medal-Import)

Ziel: schlanker Medal-Ersatz, nicht an einen bestimmten PC gebunden, nur ein Master-MKV pro Clip,
Bibliothek ausschließlich aus MKV-Dateien rekonstruierbar, Versionierung über Git.

## 1. Modi (Standard: Aus)

| Modus | Verhalten |
|---|---|
| **Aus** | Keine Aufnahme, kein Puffer, keine Last. |
| **Clip-Puffer (Replay)** | Durchgehende Aufnahme in einen **RAM-Ring** mit den letzten X Min Y Sek (Standard 5:00). **F9** speichert den Ausschnitt als MKV, Puffer läuft weiter. Keine automatischen Dateien, keine SSD-Dauerlast. |
| **Daueraufnahme** | Schreibt direkt in die Bibliothek (eine Master-MKV pro Aufnahme, crashsicher geflusht, optionale Rotation). |

Audio (Mikrofon, Discord, PC-Audio) und Video sind einzeln zuschaltbar.

## 2. Video, Monitore, Codecs

- Hardware wird zur Laufzeit erkannt und getestet: **AMF** (Ziel-PC AMD RDNA GPU: H.264/HEVC/AV1),
  NVENC, QSV, sonst Software-Fallback. Auswahl **Auto / Hardware / Software** + Codec + Qualität.
- Primär **Monitoraufnahme**: Monitor 1..n einzeln + **„Alle Monitore“** als zusammengesetztes Bild
  im Windows-Layout (skalierbar). Fensteraufnahme optional später.
- Audio-Codec wählbar (Opus Standard, AAC, FLAC).
- Standardwerte werden auf dem Haupt-PC per kurzem Benchmark festgelegt.

## 3. RAM-Puffer (kein SSD-Dauerwrite)

- Im RAM liegen nur **fertig encodierte 1–2-Sekunden-Segmente**, niemals Rohvideo.
- **F9 = Stream-Copy**: Segmente aus dem RAM + Audio-Chunks werden ohne Neuencodierung in die Master-MKV gemuxt.
- Verbrauch ca.: 5 Min 1080p60 ≈ 0,3–0,8 GB, 1440p bis ~1,2 GB (codec-/bitratenabhängig).
- RAM-Limit einstellbar (Standard 2 GB), Live-Anzeige und Warnung. Puffer geht bei Absturz verloren;
  Daueraufnahme liegt auf der Platte.

## 4. Nur Master-MKV, flache Bibliothek, kein JSON

- Ein flaches Bibliotheksverzeichnis, **ein `.mkv` pro Clip** – kein Ordner pro Video, keine Sidecar-JSONs.
- **Alle Metadaten stehen als Matroska-Tags in der MKV**: ID, Titel, Aufnahmezeit (UTC + Zeitzone),
  Dauer, Spiel/App, Quellen, Codecs, Modus, bei Importen Medal-Originalname.
- Dateiname: `JJJJ-MM-TT_HH-MM-SS_Titel_kurzID.mkv`. Umbenennen/Verschieben erlaubt; App findet Clips
  über die eingebettete ID/Tags wieder.
- `library.db` ist nur ein **rebuildbarer Cache** und wird ausschließlich aus den MKVs aufgebaut
  (beim Start / „Bibliothek hinzufügen“).
- Titeländerung: Tags per Remux (`-c copy`) aktualisieren, Datei umbenennen.

## 5. Spuren & Teilen

- Master-MKV: Video + 4 Audiospuren (**Mix, Mikrofon, Discord, PC-Audio**).
- Teilen nur über die Bibliothek: Clip öffnen, Spuren mischen (Pegel/Mute/Solo), Export als
  MP4 oder MKV (Video kopiert, nur Audio neu gemuxt) nach Downloads oder gewählten Ordner.
- Master bleibt unverändert.

## 6. Verzeichnisse

- **Installation:** nur Programm, frei wählbar.
- **Daten:** frei wählbarer Bibliotheksordner (`clips\`, `library.db`, `cache\`, `logs\`, `config\`),
  komplett verschiebbar; Deinstallation löscht keine Daten.

## 7. Medal-Import (Haupt-PC, ca. 300 GB Clips, 1080p 30/60 fps)

- Import-Assistent findet Medal-Daten, inventarisiert Clips (Anzahl, fps, Bitrate, Codec, Dauer, Größe)
  und zeigt eine Vorschau inkl. geschätzter Zielgröße.
- **Modi pro Import wählbar:**
  1. **Original behalten (Remux):** MP4 → MKV ohne Qualitätsverlust, schnell, gleiche Größe.
  2. **Komprimieren (Re-Encode):** Presets z. B. Platzsparend / Ausgewogen / Hohe Qualität,
     Codec wählbar (auf AMD RDNA GPU: HEVC/AV1 per AMF, H.264 für Kompatibilität), 1080p und
     30/60 fps bleiben erhalten; Ziel-Bitrate/Qualität und ggf. Downscale einstellbar.
     Vorher Größenprognose (z. B. 300 GB → X GB), Auswahl einzelner Clips möglich.
- Batch-Queue mit Fortschritt, Pause/Fortsetzen, Duplikaterkennung; Originale bleiben standardmäßig
  unangetastet (Löschen nur als separate, ausdrücklich bestätigte Option).
- Übernahme: Medal-Titel, Datum und Originalname als MKV-Tags; neue Datei nach eigenem Schema.

## 8. Reihenfolge

1. Benchmark Haupt-PC: AMF vs. Software, AV1/HEVC/H.264, RAM/Bitrate, Monitor-Capture, Audio-Sync.
2. MKV-Tags + Bibliotheks-Sync + Verzeichnistrennung.
3. Video-RAM-Ring + F9-Speichern (Stream-Copy).
4. Daueraufnahme.
5. Bibliothek mit Mischer/Export.
6. Medal-Import inkl. Komprimierungsoptionen.
7. Langzeit-/Crash-Tests, Packaging.

## 9. Noch zu klären

- Medal-Datenstruktur auf dem Haupt-PC (Pfad/Beispielclips) für den Importer.
- Medal-Standard: Originale nach erfolgreichem Import behalten? (Empfehlung: ja)
- „Alle Monitore“ kombiniert gewünscht oder nur einzelne Monitore?
- Daueraufnahme: eine MKV pro Session oder Rotation (z. B. 60 Min)?
- Default-Qualität für eigene Clips: Platzsparend (HEVC/AV1 + Opus) oder kompatibel (H.264 + Opus/AAC)?
- Soll der Titel bei Monitoraufnahmen automatisch das laufende Spiel/Programm übernehmen?

## Git

- Privates Repo: https://github.com/BenGhosti/ClipStudio (Branch `main`).
- Jede Änderung wird klein und nachvollziehbar committet; größere Features auf eigenen Branches.
- `dist/`, `bin/`, `obj/` bleiben ausgeschlossen (GitHub-Dateilimit 100 MB; EXE wird lokal gebaut).
