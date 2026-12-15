# Water Quality für World of Warships

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · [Русский](README.ru.md) · [Français](README.fr.md) · **Deutsch** · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Vergleiche beide Teams, werte Replays aus und sieh dir die letzten Gefechte eines Spielers an. Für die Auswertung brauchst du keinen zusätzlichen Replay-Viewer.

⬇　**[Für Windows herunterladen](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## Von der Teamaufstellung bis zum Replay

**Einstieg** | **Gefechte und Replays** | **Spielerstatistik**
:--- | :--- | :---
[Spielordner und Schiffsnamen](#install) | [Teams](#teams) | [Karma](#karma) · [★ Clangefechte](#clan-battles)
[Einstellungen → Allgemein](#settings) | [Teams vergleichen](#compare) | [Spielerwerte](#stats)
[Darstellung](#appearance) | [Gefechtsverlauf](#history) | [Gesamtstatistik](#overall)
[Seitenleiste ausblenden](#wide) | [Gefechtschat](#chat) | [Spielerliste](#tracker)
[Updates](#updates) | [Gefechtsbericht](#report) | [Gemeinsamer Verlauf und lokale Daten](#data)

> Vom Teamvergleich bis zum Ergebnis eines Gefechts. Die Namen und Werte in den Abbildungen sind Beispieldaten.

<a name="teams"></a>

## 01　Gegner beim Gefechtsstart einschätzen

Öffne beim Laden des Gefechts „Teams“. Links steht dein Team, rechts die Gegenseite. Vergleiche Schiffe derselben Klasse und Stufe. Die Zeilenfarbe zeigt das Konto-PR. Prüfe danach, wie viel Erfahrung der Gegner auf diesem Schiff hat. Zum Vergrößern auf das Bild klicken.

[![Teams](screenshots/de-de/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/teams.png)

> Captain_P hat insgesamt 59,5 % Siege, auf der Yamato aber 52,2 % bei 207 Gefechten. Achte auf die Gefechtszahl. Ein Strich steht für fehlende Daten.

<a name="karma"></a>

### Teams · Karma

Die Zahl neben dem Namen ist das Karma. Es hängt von Lob und Meldungen ab. Ein Strich steht für fehlende Daten. Türkis zeigt im Verlauf das aktuelle Karma.

<a name="clan-battles"></a>

### ★ Clangefechte

Ein goldener ★ neben dem Namen zeigt, dass der Spieler in der letzten vom Server gemeldeten Saison oder der Saison davor mindestens ein Clangefecht gespielt hat. Auch bei privaten oder fehlenden Daten bleibt der Stern aus.

Die Anzeige ist standardmäßig aktiv. Zum Ausblenden und Beenden der Abfragen deaktiviere diese Option.

**Einstellungen → Darstellung → Teamtisch → Teilnehmer an Clangefechten mit ★ markieren**

Der goldene Stern passt sich der Schriftgröße der Spielernamen an. Vergleiche in beiden Beispielen den Platz links neben NorthBay in der ersten Zeile des eigenen Teams.

**Sterne eingeblendet**

[![Sterne eingeblendet](screenshots/de-de/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/clan-stars-on.png)

**Sterne ausgeblendet**

[![Sterne ausgeblendet](screenshots/de-de/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/clan-stars-off.png)

[↑ Inhalt](#guide)

<a name="wide"></a>

### Seitenleiste ausblenden

Blende die Seitenleiste aus, um beiden Teams mehr Platz zu geben. Mit ☰ oben links blendest du sie wieder ein.

[![Seitenleiste ausblenden](screenshots/de-de/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/wide.png)

<a name="compare"></a>

### Teams vergleichen

Wähle **Teams vergleichen**. Oben sind die Spieler nach Siegquote sortiert, unten siehst du die Verteilung. Prüfe rechts, für wie viele Spieler Daten vorliegen, bevor du Mittelwert, Median und Schiffstypen vergleichst.

[![Teams vergleichen](screenshots/de-de/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/compare.png)

[↑ Inhalt](#guide)

<a name="install"></a>

## 02　Spielordner und Schiffsnamen

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Diese Datei enthält bereits .NET. Wähle per Rechtsklick „Alle extrahieren“.
2. Starte `水質檢測器.exe`. Wähle unter Einstellungen → Allgemein den Ordner mit `WorldOfWarships.exe` und prüfe den Server.
3. Wähle bei den Schiffsnamen English, wenn die Oberfläche auf Deutsch bleiben soll. Mit Kurzformen wird aus Vittorio Veneto der Name V. Veneto. Prüfe die Vorschau und klicke auf Speichern.

[![Spielordner und Schiffsnamen](screenshots/de-de/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/settings.png)

[↑ Inhalt](#guide)

<a name="settings"></a>

## 03　Einstellungen → Allgemein

**Water Quality mit World of Warships starten**

Erkennt das Spiel im Hintergrund, nachdem Sie sich bei Windows angemeldet haben, auch wenn dieses Fenster geschlossen ist.

[![Water Quality mit World of Warships starten](screenshots/de-de/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/start.png)

<a name="appearance"></a>

**Darstellung**　Passe die Schriftgröße für Namen und Werte getrennt an.

[![Darstellung](screenshots/de-de/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/appearance.png)

**Hintergrund**　Wähle ein Bild und stelle die Transparenz ein.

**Updates und Hilfe**　Updates automatisch herunterladen und installieren

[↑ Inhalt](#guide)

<a name="history"></a>

## 04　Ein Gefecht finden

Wähle im Gefechtsverlauf dein Konto. Suche nach Datum, Karte oder Schiff. Klappe den Tag auf und wähle North. Mit „Auf dem Hauptbildschirm anzeigen“ siehst du die Teams, mit „Gefechtsergebnis“ die Einzelwerte. Du kannst das Gefecht oder die gefilterte Liste als CSV exportieren.

[![Ein Gefecht finden](screenshots/de-de/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/history.png)

Gib `North` ein. Von den zwölf Gefechten bleiben die beiden auf dieser Karte übrig. Mit × setzt du den Filter zurück.

[![Gefechtsverlauf · North](screenshots/de-de/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/filter.png)

Liegt nur die Teilnehmerliste vor, fragt die App die Werte im Hintergrund ab. Den Fortschritt siehst du unten im Fenster. Nach einem Neustart geht es an der letzten gespeicherten Stelle weiter.

> Fehlt ein Gefecht, setze die Filter zurück und prüfe Konto, Spielordner und Replays.

[↑ Inhalt](#guide)

<a name="chat"></a>

## 05　Chat im Replay lesen

Öffne „Gefechtschat“ und wähle ein Replay. Bei 00:22 schreibt Captain_B ans Team, bei 00:26 antwortet Captain_A nur der Division. Die Zeit läuft ab Replaybeginn. Sichtbar sind nur Nachrichten, die der aufzeichnende Spieler empfangen hat.

[![Gefechtschat](screenshots/de-de/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/chat.png)

[↑ Inhalt](#guide)

<a name="report"></a>

## 06　Das Ergebnis lesen

Captain_A erzielte mit der Yamato 123.456 Schaden, versenkte zwei Schiffe, schoss vier Flugzeuge ab und erhielt 1.840 Basis-EP (BXP). Das Gefechts-PR von 2.090 beruht auf Vergleichswerten für dieses Schiff. MC schätzt den Beitrag anhand der Gefechtsdaten.

[![Gefechtsergebnis · Detaillierte Spalten](screenshots/de-de/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/score.png)

> Ein Strich steht für fehlende Daten, eine 0 für einen gemessenen Nullwert. Zum Abspielen im Spiel brauchst du die ursprüngliche .wowsreplay-Datei und eine kompatible Spielversion.

[↑ Inhalt](#guide)

<a name="stats"></a>

## 07　Spielerwerte nachschlagen

Spielerwerte öffnet den Reiter „Letzte Gefechte“. Wähle dein Konto oder gib den genauen Spielernamen und den Server an und klicke auf Suchen. Prüfe den Namen über der Statistik. Ändere den Zeitraum oder öffne die Gesamtstatistik.

[![Spielerwerte nachschlagen](screenshots/de-de/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/recent.png)

> Im Beispiel wurden in sieben Tagen zwei von drei Gefechten gewonnen. Der mittlere Schaden liegt bei 103.456. Die Angabe 35/43 beim PR bedeutet, dass 35 von 43 Gefechten eingeflossen sind. Verborgene Profile, fehlende Tagesdaten oder unvollständige Replays können Lücken verursachen.

### Statistiken lesen

BXP steht für Basis-EP. Ein Strich kennzeichnet fehlende Daten. Nachträglich abgerufene Werte entsprechen dem öffentlichen Stand zum Zeitpunkt der Abfrage.

<a name="overall"></a>

### Gesamtstatistik

Vergleiche die Anzahl der Gefechte und die Siegquote im Solospiel und in Divisionen. Das Ringdiagramm zeigt die Verteilung nach Schiffstyp, die Balken die Gefechte je Stufe.

[![Gesamtstatistik](screenshots/de-de/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/overall.png)

[↑ Inhalt](#guide)

<a name="tracker"></a>

## 08　Spieler wiedererkennen

Die Spielerliste zählt beide Teams ohne dein eigenes Konto. Jeder Spieler zählt einmal pro Gefecht. Wähle einen Zeitraum, suche den Namen, markiere die Zeile und klicke auf Beobachten. Du kannst nach Spielern mit Stern filtern. Captain_B war in sieben Gefechten dabei.

[![Spieler wiedererkennen](screenshots/de-de/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/tracker.png)

[↑ Inhalt](#guide)

<a name="data"></a>

## 09　Gemeinsamer Verlauf und lokale Daten

Die automatische Erfassung ist standardmäßig aktiv. Beim Update von Version 2.4.27 oder älter wird sie einmalig eingeschaltet, auch wenn sie zuvor deaktiviert war. Unter **Einstellungen → Allgemein** kannst du sie ausschalten. Manuelle Abfragen bleiben möglich.

Für den täglichen Abruf öffentlicher Statistiken über Vortex werden nur Server und Konto-ID jedes Spielers beider Teams übermittelt. Namen, Teamzuordnung, Gefechts-ID, Chat und Replays bleiben lokal. Die Daten werden etwa 31 Tage nach der letzten Abfrage oder Erfassung aufbewahrt und bei einem nachweislich privaten Profil gelöscht. Beim ersten Abruf sind nur bereits erfasste Zeiträume verfügbar. Cache, Verlauf und gekürzte Protokolle liegen in den lokalen Windows-Anwendungsdaten. Eine vorhandene PotatoAlert-Datenbank wird nur gelesen.

[↑ Inhalt](#guide)

<a name="updates"></a>

## Updates

**Einstellungen → Updates und Hilfe → Nach Updates suchen**

[![Updates](screenshots/de-de/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/de-de/updates.png)

Die App prüft beim Start und stündlich auf Updates. Pro Sitzung erscheint jeder Versionshinweis nur einmal. Ist die automatische Installation unter **Updates und Hilfe** aktiv, pausiert der 60-Sekunden-Countdown, solange das Spiel im Vordergrund ist. Unterbrochene Downloads lassen sich fortsetzen. Vor Installation und Neustart prüft die App Dateigröße und SHA-256.

[↑ Inhalt](#guide) · [Kompilieren und testen](#build)

<a name="build"></a>

## Kompilieren und testen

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

[↑ Inhalt](#guide)
