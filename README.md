# ClipStudio

Ein einfaches Replay-Aufnahmeprogramm für Windows: Es nimmt **Mikrofon**, **Discord** und **PC-Audio** dauerhaft auf allen Spuren auf. Mit **F9** werden die **letzten 5 Minuten** (einstellbar von 0:30 bis 2 Stunden) als Clip gespeichert – die Aufnahme läuft dabei nahtlos weiter. Discord und PC-Audio werden in zwei getrennte Spuren getrennt.

## Sofort starten

`dist\ClipStudio\ClipStudio.exe` doppelklicken (Desktop-Verknüpfung **ClipStudio**).

> Hinweis: `dist/` (fertige EXE, ca. 129 MB) sowie `bin/` und `obj/` sind nicht im Git-Repo, weil GitHub Dateien über 100 MB ablehnt. Die EXE wird lokal mit dem Publish-Befehl unten erzeugt.

1. **Aufnahme starten** – die Daueraufnahme läuft, es werden **keine** Clips automatisch gespeichert.
2. **F9** drücken (oder **„Letzte 5 Min speichern“**) – die letzten 5 Minuten aller Spuren werden als Clip gespeichert. Die Aufnahme läuft weiter.
3. **Aufnahme beenden** beendet die Daueraufnahme. Was nicht per F9 gespeichert wurde, ist danach weg.
4. War die Aufnahme beim Drücken von F9 kürzer als die Puffergröße, wird einfach der vorhandene Teil seit Aufnahmestart gespeichert.

F9 funktioniert global, auch wenn ClipStudio nicht im Vordergrund ist (z. B. während eines Spiels).

## Was wird gespeichert?

Standardmäßig liegt jeder Clip in `C:\Users\<Name>\Music\ClipStudio\Clip_JJJJ-MM-TT_HH-MM-SS\`:

| Datei | Inhalt |
|---|---|
| `Clip_..._mix.wav` | Fertige Mischung (Mikrofon + Discord + PC-Audio), 48 kHz, 16 Bit, Stereo |
| `Clip_..._mehrspur.mkv` | Mehrspurdatei (FLAC, verlustfrei) mit 4 Audiospuren: **Mix**, **Mikrofon**, **Discord**, **PC-Audio** |
| `spuren\*.wav` | Optional (Schalter „Einzelspuren (WAV)“): die 3 Einzelspuren als WAV |

- Die Spuren werden **einzeln** gespeichert (Mikrofon roh, Discord roh, PC roh). Die Lautstärkeregler gelten für die Mischung (`_mix.wav` und Mix-Spur im MKV); die Einzelspuren bleiben unverändert.
- Übersteuert die Mischung, wird sie automatisch insgesamt leiser geregelt (kein Verzerren).
- **FFmpeg** wird für die Mehrspur-MKV benötigt. Es wird automatisch gesucht (PATH, WinGet usw.). Fehlt es, speichert ClipStudio trotzdem Mix-WAV + die 3 WAV-Spuren und weist darauf hin.

## Spuren im Detail

- **Mikrofon:** wählbares Aufnahmegerät (Standard: Windows-Standardmikrofon).
- **Discord:** wird automatisch erkannt (auch `DiscordPTB`/`DiscordCanary`). Nutzt die Windows-Prozessschleife (Process Loopback) für den gesamten Discord-Prozessbaum. Startet oder beendet man Discord während der Aufnahme, werden die Quellen automatisch umgestellt.
- **PC-Audio:** alle anderen Programme und Systemtöne – Discord wird per Prozessschleife ausgeschlossen, damit nichts doppelt in Mix oder PC-Spur landet.

Voraussetzung: Windows 10 Version 2004 (Build 19041) oder neuer, 64-Bit.

## Bedienung / Tipps

- **Clip-Länge (F9):** Dropdown unten links (Standard: 5 Min). Bestimmt, wie viele Minuten der Rollpuffer vorhält und beim Drücken von F9 gespeichert werden. Änderungen gelten für die nächste Aufnahme.
- **Rollpuffer:** während der Aufnahme wird nur die letzte eingestellte Zeitspanne aller Spuren temporär vorgehalten (bei 5 Min ca. 350 MB); ältere Abschnitte werden automatisch gelöscht. Beim Beenden wird der Puffer entfernt.
- **Mix-Pegel:** Schieberegler je Spur (0–200 %, Doppelklick = 100 %). Die Spur muss aktiviert sein, damit sie aufgenommen und gemischt wird.
- **Letzte Clips:** Abspielen öffnet das Mix-WAV mit dem Standard-Player; das Ordner-Symbol öffnet den Clip-Ordner im Explorer.
- Schließen während einer Aufnahme fragt nach, ob beendet werden soll; nicht per F9 gespeicherte Minuten gehen dabei verloren.
- Einstellungen und letzte Clips werden unter `%LOCALAPPDATA%\ClipStudio\` gespeichert; Logs unter `%LOCALAPPDATA%\ClipStudio\logs\`.

## Selbst bauen

Voraussetzungen: .NET 10 SDK, optional FFmpeg.

```powershell
cd ClipStudio
dotnet build src\ClipStudio.App\ClipStudio.App.csproj -c Debug
dotnet run --project src\ClipStudio.Tests\ClipStudio.Tests.csproj   # stille Tests, spielt keinen Ton ab!
dotnet publish src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=none -o dist\ClipStudio
```
