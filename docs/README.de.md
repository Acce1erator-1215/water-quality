# Water Quality für World of Warships

[繁體中文](../README.md) · [English](README.en.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · **Deutsch** · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Vergleiche beide Teams, werte Replays aus und sieh dir die letzten Gefechte eines Spielers an. Für die Auswertung brauchst du keinen zusätzlichen Replay-Viewer.

⬇　**[Für Windows herunterladen](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　**[Anleitung mit Bildern](manual/de-de.md)**

![Teams](manual/images/de-de-teams.png)

[Spielordner und Schiffsnamen](manual/de-de.md#install)　 · 　[Gegner beim Gefechtsstart einschätzen](manual/de-de.md#teams)　 · 　[Ein Gefecht finden](manual/de-de.md#history)　 · 　[Das Ergebnis lesen](manual/de-de.md#report)　 · 　[Spielerwerte nachschlagen](manual/de-de.md#stats)

---

## Erste Schritte

> **Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)
>
> Diese Datei enthält bereits .NET. Wähle per Rechtsklick „Alle extrahieren“.

1. Entpacke das gesamte Archiv und starte `水質檢測器.exe`.
2. Wähle unter **Einstellungen → Allgemein** den Ordner mit der Datei `WorldOfWarships.exe`, den Server und die Anzeigesprache. Die Schiffsnamen lassen sich separat einstellen.
3. Wähle im **Gefechtsverlauf** ein Gefecht aus, um beide Teams anzusehen oder eine CSV-Datei zu exportieren. Liegt nur die Teilnehmerliste vor, fragt die App die Werte im Hintergrund ab. Den Fortschritt siehst du unten im Fenster. Nach einem Neustart geht es an der letzten gespeicherten Stelle weiter.

**Karma**　Die Zahl neben dem Namen ist das Karma. Es hängt von Lob und Meldungen ab. Ein Strich steht für fehlende Daten. Türkis zeigt im Verlauf das aktuelle Karma.

**Einstellungen → Allgemein**　Water Quality mit World of Warships starten

Erkennt das Spiel im Hintergrund, nachdem Sie sich bei Windows angemeldet haben, auch wenn dieses Fenster geschlossen ist.

---

## Statistiken lesen

Unter **Spielerwerte** kannst du zwischen den letzten Gefechten und der Gesamtstatistik wechseln. BXP steht für Basis-EP. Bei 35/43 neben dem PR fließen 35 von 43 Gefechten in die Wertung ein. Ein Strich kennzeichnet fehlende Daten. Nachträglich abgerufene Werte entsprechen dem öffentlichen Stand zum Zeitpunkt der Abfrage.

## Gemeinsamer Verlauf und lokale Daten

Die automatische Erfassung ist standardmäßig aktiv. Beim Update von Version 2.4.27 oder älter wird sie einmalig eingeschaltet, auch wenn sie zuvor deaktiviert war. Unter **Einstellungen → Allgemein** kannst du sie ausschalten. Manuelle Abfragen bleiben möglich.

Für den täglichen Abruf öffentlicher Statistiken über Vortex werden nur Server und Konto-ID jedes Spielers beider Teams übermittelt. Namen, Teamzuordnung, Gefechts-ID, Chat und Replays bleiben lokal. Die Daten werden etwa 31 Tage nach der letzten Abfrage oder Erfassung aufbewahrt und bei einem nachweislich privaten Profil gelöscht. Beim ersten Abruf sind nur bereits erfasste Zeiträume verfügbar. Cache, Verlauf und gekürzte Protokolle liegen in den lokalen Windows-Anwendungsdaten. Eine vorhandene PotatoAlert-Datenbank wird nur gelesen.

## Updates

Die App prüft beim Start und stündlich auf Updates. Pro Sitzung erscheint jeder Versionshinweis nur einmal. Ist die automatische Installation unter **Updates und Hilfe** aktiv, pausiert der 60-Sekunden-Countdown, solange das Spiel im Vordergrund ist. Unterbrochene Downloads lassen sich fortsetzen. Vor Installation und Neustart prüft die App Dateigröße und SHA-256.

<details>
<summary><strong>Kompilieren und testen</strong></summary>

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust verarbeitet Replays als Datenstrom. C# übernimmt Wertung, Verlauf, Oberfläche und bei Bedarf die Auswertung. Die native Bibliothek ist im Download enthalten. Für die WG Public API setzt du `WATER_QUALITY_WG_APP_ID`. Andernfalls wird Vortex verwendet.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Passe den Spielpfad und die Zahl der erwarteten Berichte (hier 649) an. Die Befehle messen die Leistung nach dem Aufwärmen, vergleichen C# und Rust ohne Berichtscache und prüfen gespeicherte Berichte schreibgeschützt.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

</details>
