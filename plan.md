# ClipStudio v2 – Plan

Schlanker Medal-Ersatz, nicht an einen PC gebunden. Nur ein Master-MKV pro Clip, Bibliothek ausschließlich
aus MKV-Dateien rekonstruierbar, Versionierung über Git.

## 1. Aufnahmemodi (Standard: Aus)

| Modus | Verhalten |
|---|---|
| **Aus** | Keine Last, kein Puffer, keine Dateien. |
| **Clip-Puffer (Replay)** | Läuft durchgehend im **RAM-Ring** mit den letzten X Min Y Sek (Standard 5:00). **F9** speichert den Ausschnitt als MKV, Puffer läuft weiter. Keine SSD-Dauerlast. |
| **Daueraufnahme** | **Genau eine MKV pro Session**, direkt in die Bibliothek geschrieben (crashsicher geflusht, beim nächsten Start ggf. wiederherstellbar). Keine automatische Rotation. |

Audio (Mikrofon, Discord, PC-Audio) und Video sind einzeln zuschaltbar.

## 2. Video & Monitore

- **Ein Monitor ODER mehrere Monitore als getrennte Videospuren** in derselben MKV (kein Zusammenschneiden).
  - 1 Monitor = 1 Videospur; 2 Monitore = 2 Videospuren usw., alle mit gemeinsamer Timeline/Audio synchron.
  - Jede Videospur hat eigene Auflösung/FPS; Codec/Qualität global; Anzahl gleichzeitiger Spuren wird auf dem
    Haupt-PC gebenchmarkt (AMF-Limit), UI warnt bei zu vielen/zu großen Monitoren.
- Hardware zur Laufzeit erkennen/testen: **AMF** (AMD RDNA GPU: H.264/HEVC/AV1), NVENC, QSV, sonst Software.
  Auswahl **Auto / Hardware / Software** + Codec.
- Master-MKV enthält: n Videospuren (Monitor 1..n) + 4 Audiospuren (Mix, Mikrofon, Discord, PC-Audio).
- **Auto-Titel = nur die Quellmonitore:** Hauptmonitor zuerst, danach Monitor 2, 3, 4 … nach Windows-Nummerierung
  (z. B. `Hauptmonitor`, `Hauptmonitor + Monitor 2`, `Monitor 2 + Monitor 3`). Kein Spiel-/Programmname.
- Benchmark auf dem Haupt-PC folgt später; bis dahin Encoder-Auto-Erkennung und konservative Startwerte.

## 3. Qualität: Presets + Custom mit Ampel

- Presets: **Platzsparend / Ausgewogen (Standard) / Hohe Qualität** (Codec, Bitrate/Qualität, Audio-Bitrate, GOP).
- **Custom:** Video-Codec, Bitrate (Mbps) bzw. Qualitätsmodus, FPS, Encoder-Speed/GOP, Audio-Codec/Bitrate,
  optional Downscale.
- **Ampel (grün/gelb/rot)** bewertet die Sinnhaftigkeit der Einstellung für Auflösung × FPS × Codec:
  - Grün = sinnvoller Bereich (gute Qualität, vertretbare Größe)
  - Gelb = grenzwertig (sehr niedrige Bitrate → Qualitätsverlust, oder unnötig hoch → Verschwendung)
  - Rot = unsinnig (z. B. 1080p60 mit 1 Mbps oder 1080p30 mit 60 Mbps)
- Anzeige von **geschätzter GB/Min** und benötigtem **RAM für den Puffer** direkt daneben.
- Schwellenwerte werden auf dem Haupt-PC kalibriert (Codec/AMF).

## 4. RAM-Puffer

- Nur **fertig encodierte 1–2-Sekunden-Segmente** liegen im RAM, niemals Rohvideo.
- **F9 = Stream-Copy**: Segmente + Audio-Chunks werden ohne Neuencodierung in die Master-MKV gemuxt.
- Richtwerte: 5 Min 1080p60 ≈ 0,3–0,8 GB, 1440p bis ~1,2 GB (codec-/bitratenabhängig).
- RAM-Limit einstellbar (Standard 2 GB), Live-Anzeige + Warnung. Puffer ist bei Absturz weg;
  Daueraufnahme liegt auf der Platte.

## 5. Nur Master-MKV, flache Bibliothek, kein JSON

- Ein flaches Bibliotheksverzeichnis, **ein `.mkv` pro Clip** – keine Ordner pro Video, keine Sidecar-JSONs.
- **Alle Metadaten als Matroska-Tags in der MKV:** ID, Titel, Aufnahmezeit (UTC + Zeitzone), Dauer, Spiel/App,
  Quellen, Video-/Audio-Codecs, Bitraten, Monitor-Spuren, Modus, bei Importen Medal-Originalname.
- Dateiname: `JJJJ-MM-TT_HH-MM-SS_Titel_kurzID.mkv`. Umbenennen/Verschieben erlaubt; App findet Clips über
  eingebettete ID/Tags wieder.
- `library.db` ist nur ein **rebuildbarer Cache** und wird ausschließlich aus den MKVs aufgebaut
  (Start / „Bibliothek hinzufügen“). Titeländerung = Tags per Remux aktualisieren + Datei umbenennen.

## 6. Bibliothek, Mischen, Export

- Clip öffnen, Spuren mischen (Pegel/Mute/Solo), **Export nach Downloads oder gewählten Ordner**:
  - **MP4** (H.264/AAC, kompatibel): eine Videospur auswählen (Monitor), Mix-Audio.
  - **MKV**: gewünschte Video-/Audiospuren, Video kopiert, nur Audio neu gemuxt.
- Master-MKV bleibt unverändert.

## 7. Installation, Verzeichnisse, Setup-Assistent

- **Installer (Inno Setup, per-user ohne Admin):** installiert nur das Programm in den gewählten
  Installationsordner, Startmenü-/Desktop-Verknüpfung, Deinstaller; rührt den Datenordner nicht an.
- **Datenordner:** frei wählbar (`clips\`, `library.db`, `cache\`, `logs\`, `config\`), komplett verschiebbar;
  Deinstallation löscht keine Daten.
- **Setup-Assistent beim ersten Start** (später über Einstellungen erneut aufrufbar):
  1. Datenordner wählen (mit Speicherplatzanzeige; vorhandene Bibliothek einlesen oder neu anlegen)
  2. Quellen: Mikrofon (mit Pegeltest), Discord, PC-Audio, Monitore (einzeln/mehrere als Videospuren)
  3. Encoder-Test: Hardware (AMF/NVENC/QSV) vs. Software, Codec + Preset (Standard: Ausgewogen) mit Ampel
  4. Pufferlänge X Min Y Sek + RAM-Bedarf; Standardmodus bleibt „Aus“
  5. Hotkey (F9), Autostart optional, Tray-Verhalten
  6. Optional Medal-Import anbieten (nur `D:\Medal\Clips\`)
  - Konfiguration wird im Datenordner gespeichert, nicht im Installationsordner.

## 8. Medal-Import (Haupt-PC: `D:\Medal`, ~411 GB in `Clips`, 1080p 30/60 fps)

**Erkannte Struktur (Stand 25.12.2026):**

- Clip-Ordner: `D:\Medal` (Registry `HKCU\Software\Medal\ClipFolders\<id>`).
  - `Clips\`: **about 2,000 MP4 / ~411 GB** (various games and screen recordings, …)
  - `Top Clips` 13, `Imported` 12, `Edits` 142, `editor\` (Drafts/Render) 177, `.Thumbnails` (JPGs)
- Metadaten: `%APPDATA%\Medal\store\clips.json` (20,9 MB, Objekt mit ~2.010 UUID-Einträgen):
  `GameTitle`, `TimeCreated` (Unix), `duration`, `Size`, `clipType`, `FilePath`, `originalFilePath`,
  `clipID`/`Content.contentId`, `metadata.bitrate`, `Content.sourceWidth/Height`. SQLite-DB als Backup.
- Videos: H.264, meist 1920×1080 ~60 fps, **7–21 Mbit/s (Median 16,3)**, 5-Min-Clips 560–740 MB; einzelne
  1600×900/720p, VFR und lange Screen Recordings (25 Min / 5,3 GB). Remux nach MKV möglich, Kompressionspotenzial groß.
- Pfade in `clips.json` sind teils veraltet (`C:\Medal\...`): Zuordnung zuerst über Dateiname im aktuellen
  Clip-Ordner, dann über Metadaten; Dateien ohne Metadateneintrag werden aus Dateiname/Ordner/Timestamp importiert.

**Import (nur `Clips\`):**

- Es werden **ausschließlich die Roh-Clips aus `D:\Medal\Clips\`** importiert (1.978 Dateien / 410,8 GB).
  - `Top Clips` = Kopien bereits vorhandener Clips → nicht importieren.
  - `Edits` = fertige bearbeitete Exporte, `editor\` = unfertige Drafts/Render → nicht importieren.
  - `Imported` = von Medal importierte Fremdclips → nicht Teil des Clips-Bestands.
- Optionen pro Import: **Remux** (Original behalten) oder **komprimieren** (Presets + Custom/Ampel, 1080p,
  30/60 fps, optional Downscale). Batch-Queue, Pause/Fortsetzen, Duplikaterkennung, Größenprognose.
- Pro importierter MKV Tags: `MEDAL_SOURCE_ID` (= Medal-UUID, sonst Pfad+Größe-Hash), Originaldateiname,
  Originaltitel (`GameTitle`), `TimeCreated` (UTC + lokal), Dauer, Spiel/Kategorie, Quellpfad, Quell-Bitrate.
  Neue Datei im eigenen Schema (`Zeit_Titel_kurzID.mkv`).
- **ClipStudio löscht niemals Medal-Originale** (Löschen ausschließlich in Medal selbst).

**Automatischer Abschluss-Checkup:**

- Erwartete Menge = alle Clips aus `Clips\` (mit `clips.json`-Metadaten abgeglichen; Clips ohne Metadateneintrag
  über Dateinamen/Timestamp). Jeder erwartete Clip muss als gültige MKV mit `MEDAL_SOURCE_ID`, passender Dauer
  und Video-Stream in der Bibliothek vorliegen.
- Bericht: „X von Y übernommen“ + Liste fehlend/fehlerhaft, Buttons „Fehlende nachimportieren“ und
  „Erneut prüfen“. Erneutes Scannen findet neue Medal-Clips, ohne Duplikate anzulegen.

## 9. Reihenfolge

1. Haupt-PC-Benchmark: AMF (H.264/HEVC/AV1), mehrere Monitore/Videospuren, RAM/Bitrate, Audio-Sync.
2. MKV-Tags + Bibliotheks-Sync + Verzeichnistrennung.
3. Video-RAM-Ring + F9-Speichern (Stream-Copy, Mehrfach-Videospuren).
4. Daueraufnahme (eine MKV pro Session).
5. Bibliothek mit Mischer/Export.
6. Medal-Import (nur `Clips\`) mit Presets/Custom/Ampel + Abschluss-Checkup.
7. Installer + Setup-Assistent.
8. Langzeit-/Crash-Tests, Packaging.

## 10. Noch zu klären

- Benchmark auf dem Haupt-PC (AMF, mehrere Monitore, AV1) später – legt Ampel-Schwellen und maximale
  Anzahl Videospuren fest; bis dahin Auto-Erkennung mit Software-Fallback.
- Alles andere (Import nur `Clips\`, Speicherort frei wählbar, Installer + Setup-Assistent, Git) ist geklärt.

## Git

- Privates Repo: https://github.com/BenGhosti/ClipStudio (Branch `main`), Plan: `plan.md`.
- Jede Änderung klein committen; größere Features auf eigenen Branches. `dist/`, `bin/`, `obj/` bleiben draußen.
