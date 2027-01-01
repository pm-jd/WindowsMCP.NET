# Opensky-Vergleich und Plan für schnellere UI-Steuerung

**Datum:** 2026-12-30
**Status:** Recherche fertig. A1 ist ausgeliefert (2026.12.9) und in Claude Code gegengeprüft. A2 ist ausgeliefert (2026.12.10). A4 ist ausgeliefert (2026.12.11). A3, B2 und C2 sind im Code umgesetzt, B4 ist gemessen und verworfen. A2 bis A4 sind auf einem Testrechner mit echten Klicks geprüft (eigenes Testprogramm und `winver`, 18 von 18 Prüfungen). Alles Weitere wartet auf Freigabe
**Stand WindowsMCP.NET:** `b0f3f78` (`origin/master`)
**Stand Opensky:** Tag `v0.9.19`, Commit `5d243b03eb13c60502d82429456b4be5155cf2e1` (<https://github.com/saadkamal/opensky>)

Pfade mit `app/`, `scripts/` oder `docs/latency.md` und `docs/desktop-benchmarks.md` gehören zu Opensky an diesem Commit. Pfade mit `src/` und `tests/` gehören zu diesem Repo.

„Im Mittel“ meint hier immer den Median.

Belegarten: **[G]** im Code oder in der Doku gelesen, **[M]** hier gemessen, **[V]** Vermutung.

---

## 1. Kurzfassung

Opensky klickt lokal nicht schneller als WindowsMCP.NET. Schnell wirkt es, weil jede Aktion ein frisches Bild zurückgibt, das erst entsteht, wenn der Bildschirm zur Ruhe gekommen ist. Das Modell braucht dadurch wenige Runden. Laut eigener Messung des Entwicklers fielen mit diesem Umbau und neuen Anweisungen die Schritte von 94 auf 40 Bündel und die mittlere Zeit je Aufgabe von 28,2 auf 13,9 s (`docs/desktop-benchmarks.md:68-69`) [G].

Bei uns fehlt genau dieser Teil. Die wichtigsten Hebel:

1. **`Wait` wartet in Claude Code nicht vor dem Screenshot.** `Wait` ist als `ReadOnly` markiert. Claude Code führt solche Aufrufe einer Nachricht gleichzeitig aus. In 162 von 163 Fällen aus lokalen Sitzungen war das Bild vor dem Ende der Wartezeit fertig [M]. Claude sieht dann den alten Zustand und wartet trotzdem die volle Zeit ab. `WaitFor` trägt dieselbe Markierung.
2. **`Perform` macht sein Bild sofort nach dem letzten Schritt.** Bei Klicks auf Koordinaten gibt es davor keine Wartezeit [G]. Claude hängt deshalb an 52 von 60 Ketten ein geratenes `wait` an [M].
3. **Aktionen sollten den beruhigten Zustand selbst zurückgeben**, als Bild oder als `Observe`-Liste mit neuen Ids. Das ersetzt geratene Wartezeiten und spart Runden.
4. **Die Prüfung mit Element-Ids ist teuer.** Jeder geprüfte Schritt liest den ganzen Prozess zweimal per UI Automation. Eine Lesung dauerte im Mittel 0,5 bis 5,6 s, je nach Programm und unter Last [M].

**Empfohlener erster Schritt:** Maßnahme A1, die Markierung von `Wait` und `WaitFor` ändern. Das sind zwei Zeilen und ein Test, und es behebt einen echten Fehler im Alltag.

---

## 2. Vergleich beider Abläufe

### 2.1 Ein Schritt vom Auftrag bis zur geprüften Aktion

| Abschnitt | Opensky | WindowsMCP.NET mit Claude Code |
|---|---|---|
| Auftrag | Bild und Text gehen zusammen an das Modell (`app/codex.js:532-551`) | Claude ruft erst `Context`, `Screenshot` oder `Observe` auf |
| Modell | Denkaufwand fest auf `low`, Tempostufe wählbar (`app/codex.js:548-550`) | bestimmt der Client |
| Plan | 1 bis 8 Schritte je Aufruf, höchstens 20 Runden (`app/commands.js:306-309`) | `Perform` ohne feste Obergrenze, in der Praxis im Mittel 2 Schritte [M] |
| Vor der Aktion | Bildvergleich am Ziel, Fenster und Fokus geprüft (`app/controls/guard.js:719-929`) | Element-Id: live aufgelöst und geprüft. Koordinate: nur `ControlGuard` |
| Aktion | Win32 über FFI im selben Prozess (`app/native.js:132-160`) | Win32 `SendInput` im Server (`src/WindowsMCP.NET/Native/InputFactory.cs:135`) |
| Danach | wartet, bis das Bild ruhig ist, mit Obergrenze (`app/controls/guard.js:1536-1624`) | Element-Id: feste 300 ms (`ActionExecutor.cs:572-576`). Koordinate: nichts |
| Rückgabe | Ergebnistext und neues Bild in derselben Antwort (`app/codex.js:636-670`) | `Click`, `Type`, `Scroll`, `Shortcut`: nur Text. `Perform`: Text und PNG |

### 2.2 Wo die Zeit bleibt

**Modellzeit.** Zwischen zwei Aufrufen von windows-mcp lagen in lokalen Sitzungen im Mittel 4,6 s (25 %: 3,0 s, 75 %: 7,0 s, n = 1.209) [M]. Das ist der größte Einzelposten und liegt nicht im Server. Der Server kann nur dafür sorgen, dass weniger Runden nötig sind und Antworten kleiner ausfallen.

**Zahl der Runden.** Claude bündelt schon heute oft: Bei 227 von 264 Aktionen stand der erste Blick auf das Ergebnis in derselben Nachricht [M]. Verloren gehen Runden, weil dieser Blick zu früh kommt, siehe A1 und A2.

**Lokale Zeit.** Auf die Aktion selbst entfällt fast nichts. Zeit kosten geratene Wartezeiten (`Wait` im Mittel 4 s, n = 198) [M], das Lesen per UI Automation und das Kodieren der Bilder.

**Transport.** Der anonyme `/health`-Aufruf auf dem lokalen Server brauchte 1,7 bis 4,3 ms, nur der erste 323 ms [M]. HTTP ist kein Hebel.

### 2.3 Was übertragbar ist

| Übertragbar | Nicht übertragbar |
|---|---|
| Warten, bis der Bildschirm ruhig ist, statt fester Zeiten | Modellwahl, Denkaufwand und Tempostufe |
| Bild oder Zustand direkt in der Antwort der Aktion | Bild schon mit dem Auftrag mitschicken |
| Hinweis „unverändert“ statt eines gleichen Bildes | gehaltene Modellverbindung über 90 s (`docs/latency.md:93`) |
| Plan abbrechen, wenn sein Ziel nicht mehr stimmt | Sprachbefehle ganz ohne Modell (`docs/latency.md:3`) |
| kurze, eindeutige Regeln in den Tool-Beschreibungen | Videostrom des Bildschirms ans Modell |

Wie viel von Openskys Tempo auf `gpt-6.1-terra` zurückgeht, lässt sich aus dem Code nicht sagen. Der Entwickler nennt für Terra 9,0 s je Aufgabe, für Astra 11,8 bis 13,9 s (`docs/desktop-benchmarks.md:69-74`) [G]. Die Läufe stammen von einem Mac mit Übungsprogrammen und sind mit unserem Messrechner nicht vergleichbar.

### 2.4 Bildschirmaufnahme

| | Opensky | WindowsMCP.NET |
|---|---|---|
| Quelle | offener Videostrom über `getDisplayMedia` (`app/bar.js:640-676`), sonst Einzelbild (`app/main.js:2248-2274`) | GDI-Kopie je Aufruf (`ScreenCaptureService.cs:149-163`) |
| Größe | längste Kante 1440 px (`app/screen-sample.js:28-37`) | volle Auflösung. Nur `Observe` verkleinert auf 1568 px (`ScreenCaptureService.cs:56`) |
| Format | JPEG, Qualität 78, Ausschnitt 92 | PNG. Nur `Observe` liefert JPEG 80 |
| Ausschnitt | `zoom`, höchstens dreimal je Auftrag (`app/zoom.js:10-11`) | `region` und `display`, ohne Grenze |
| Koordinaten | 0 bis 1000, unabhängig von der Bildgröße | Bildschirmpixel, passen nur zum unverkleinerten Bild |
| Gleiches Bild | wird nicht erneut gesendet (`app/codex.js:639-668`) | wird immer gesendet |

Der Videostrom ist nicht verzögerungsfrei: Unter Windows lagen Änderungen 25 bis 113 ms später im Bild (`app/pointer.js:78-81`) [G]. Unsere GDI-Kopie ist für einzelne Bilder schnell genug.

Bildkosten für Claude laut Anthropic-Doku: `ceil(Breite/28) × ceil(Höhe/28)` Token, je nach Modell höchstens 4.784 bei 2.576 px Kantenlänge (<https://platform.claude.com/docs/en/build-with-claude/vision>) [G]. Daraus gerechnet: 2560 × 1440 kostet 4.784 Token, 1568 × 882 kostet 1.792, ein Fenster mit 1280 × 800 kostet 1.334. Claude Code kann Bilder zusätzlich selbst verkleinern.

### 2.5 Bedienelemente und die Rolle von `opensky-controls.exe`

`opensky-controls.exe` ist ein kleines C#-Programm, das nur das Fenster im Vordergrund liest. Es läuft getrennt, weil ein einziges hängendes Programm UI Automation dauerhaft blockieren kann (`app/controls/windows-helper.cs:1-6`) [G].

| | Opensky | WindowsMCP.NET |
|---|---|---|
| Lesen | Knoten für Knoten mit `TreeWalker` (`windows-helper.cs:293-307`) | ganzer Teilbaum in einem Aufruf (`ObservationService.cs:397-421`) |
| Grenze | 512 Knoten, 600 ms, 96 Elemente (`windows-helper.cs:89`, `:282-289`) | 5 s Budget, 300 bis 500 Elemente (`ObservationService.cs:26`) |
| Umfang | nur Vordergrundfenster, keine Eingabefelder (`windows-helper.cs:184-207`) | alle Fenster des Prozesses, auch Felder, Werte und Texte |
| Ans Modell | höchstens 48 Einträge (`app/controls/map.js:139`), nur wenn die Einstellung an ist (`app/main.js:203-204`) | bis `max_elements`, mit Gruppen, Zuständen und Texten |
| Ids | gelten für genau ein Bild (`app/controls/map.js:113-137`) | gelten über mehrere `Observe`-Aufrufe, solange das Programm läuft |
| Hänger | Prozess wird beendet (`app/controls/windows.js:375-381`) | Fenster wird als `unreadable` gemeldet, der Aufruf selbst kann über 20 s dauern [M] |

Die Bedienelemente machen Opensky nicht schnell. Es steuert vor allem über das Bild und nutzt sie zum Absichern.

### 2.6 Eingabe, Warten und Prüfen

- **Tippen:** Opensky wartet unter Windows nach jedem Zeichen 15 ms und prüft das Zielfenster (`app/input-guard.js:219-240`). 100 Zeichen dauern dort mindestens 1,5 s. Wir senden alles in einem Block oder setzen den Wert direkt.
- **Klicken:** Opensky leiht sich den Mauszeiger, hält ihn 15 ms fest, klickt und stellt ihn nach 30 ms zurück (`app/pointer.js:24-75`).
- **Scrollen:** Opensky wartet 100 ms vor dem Mausrad, weil Chrome sonst doppelt zählen kann (`app/pointer.js:7-9`).
- **Nach einer Aktion:** Opensky wartet 55 ms (`app/main.js:3213`) und vergleicht dann etwa alle 100 bis 220 ms zwei Bilder. Nach einem Klick endet das spätestens nach rund 1,2 s, nach dem Öffnen eines Programms später (`app/controls/guard.js:1550-1575`).
- **Veraltetes Ziel:** Hat sich nach einer Aktion etwas geändert, führt Opensky einen weiteren Klick aus demselben Plan nicht mehr aus, sondern zeigt zuerst das neue Bild (`app/commands.js:564-572`, `app/controls/guard.js:60-67`).
- **Keine Wirkung:** Der Antworttext sagt dem Modell, dass es nicht wiederholen soll (`app/controls/guard.js:21-30`).

---

## 3. Maßnahmen nach Priorität

Bei allen Maßnahmen wird nur die Idee übernommen, kein Code. Zur Lizenz siehe Abschnitt 4.4.

### A1 — `Wait` und `WaitFor` nicht mehr parallel zum Blick ausführen

- **Nutzen:** `Wait` und danach `Screenshot` liefern endlich den Zustand nach der Wartezeit. Weniger falsche Schlüsse und weniger Wiederholungen.
- **Beleg:**
  - `InputTools.cs:348` und `WaitForTools.cs:15` setzen `ReadOnly = true` [G].
  - Claude Code führt Aufrufe von Werkzeugen mit `readOnlyHint` laut Doku parallel aus (<https://code.claude.com/docs/en/mcp.md>) [G].
  - In lokalen Sitzungen kam das Bild in 162 von 163 Fällen zuerst, im Mittel 3,5 s vor dem Ende von `Wait` [M].
  - Gegenprobe auf dem lokalen Server in einer Nachricht: `Wait` (4 s), `DisplayInventory` (nur lesend), `ControlStatus` (nicht nur lesend). `DisplayInventory` war nach 0,5 s fertig, `ControlStatus` erst nach `Wait` [M].
- **Änderung:** `ReadOnly = false`, `Destructive = false`, `Idempotent = true`. Ein Kommentar erklärt den Grund.
- **Dateien:** `src/WindowsMCP.NET/Tools/InputTools.cs`, `src/WindowsMCP.NET/Tools/WaitForTools.cs`, `tests/WindowsMCP.NET.Tests/Tools/ToolSchemaTests.cs`, `CLAUDE.md`
- **Aufwand:** sehr klein. **Risiko:** gering. Ein Client könnte für `Wait` eine Freigabe verlangen, dazu steht nichts in der Doku. Mehrere `WaitFor` laufen nacheinander.
- **Abnahme:** Ein Test hält die Markierungen fest. `Wait(4)` und `Screenshot` in einer Nachricht: Das Bild entsteht nach dem Ende von `Wait`.

### A2 — `Perform` wartet auf einen ruhigen Bildschirm, bevor es das Bild macht

- **Nutzen:** Das mitgelieferte Bild zeigt das Ergebnis ohne geratenes `wait` am Ende der Kette. Zusammen mit B1 gibt es weniger Anlass, das Bild abzuschalten.
- **Beleg:** Die Pause gilt nur zwischen Schritten (`PerformTools.cs:116-117`), danach folgt sofort die Aufnahme (`PerformTools.cs:56-60`) [G]. 52 von 60 Ketten endeten mit einem `wait`-Schritt [M]. In 41 Aufrufen war das Bild mit `snapshot_after=false` abgeschaltet, in 34 davon folgte ein eigener `Screenshot`. Bei den 19 Aufrufen mit Bild kam nie einer [M]. Warum Claude das Bild abschaltet, ist offen, denkbar sind Größe und fehlender Ausschnitt [V].
- **Änderung:** Neuer Dienst `ScreenSettler`. Er nimmt das Zielfenster wiederholt auf und ist fertig, wenn zwei Bilder nacheinander gleich sind.
  - Startwerte: mindestens 400 ms, höchstens 1.200 ms, Abstand 100 ms. Neuer Parameter `settle_max_ms`. (Bei der Umsetzung von 100 auf 400 ms erhöht: Mit 100 ms gilt ein Programm als ruhig, das noch gar nicht reagiert hat, und die Abnahme mit 300 ms wäre nicht erfüllbar.)
  - Kleine Änderungen wie ein blinkender Cursor zählen nicht.
  - Endet das Warten an der Obergrenze, steht im Text `screen still changing`.
  - Die Entscheidung ist reine Logik mit eigenen Tests, die Aufnahme bleibt austauschbar.
  - Das Steuerungs-Overlay wird für die ganze Schleife einmal ausgeblendet. `CaptureSuspension` zählt verschachtelte Aufnahmen schon mit.
- **Dateien:** neu `Services/ScreenSettler.cs`, dazu `Tools/PerformTools.cs`, `Server/McpServerSetup.cs`, Tests
- **Kosten:** Eine Aufnahme von 2560 × 1440 dauerte 44 ms, von 1280 × 800 24 ms, der exakte Vergleich zweier Vollbilder 1,4 ms [M].
- **Aufwand:** mittel. **Risiko:** Videos und Ladeanzeigen erreichen immer die Obergrenze. Ein Programm, das erst nach mehr als etwa 400 ms reagiert, wirkt zu früh ruhig. Dafür bleibt `WaitFor`.
- **Abnahme:** Testfenster mit einer Änderung nach 80, 300 und 800 ms sowie mit Dauerbewegung. Die Grenzen stehen als Tests fest. Der Fall 800 ms wird mit `WaitFor` abgedeckt und so beschrieben.

### A3 — Aktionen geben auf Wunsch den neuen Zustand zurück

- **Nutzen:** Ein Aufruf statt `Click`, `Wait` und `Screenshot`. Mit `state` kommen gleich die neuen Element-Ids, ein eigenes `Observe` entfällt.
- **Beleg:** Opensky liefert das Bild in derselben Antwort (`app/codex.js:636-670`) [G]. Dort sanken damit und mit neuen Anweisungen die Bündel von 94 auf 40 (`docs/desktop-benchmarks.md:68-69`) [G]. Bei uns folgte auf `Click` zu 52 % `Wait` und zu 24 % `Screenshot`, bezogen auf Folgeaufrufe von windows-mcp [M].
- **Änderung:** Parameter `look` mit `none`, `image`, `state` und `both`.
  - `Click`, `Type`, `Scroll` und `Shortcut`: Vorgabe `none`, damit nichts bricht.
  - `Perform`: `snapshot_after` bleibt gültig, `look` kommt dazu.
  - `state` nutzt `ObservationService.Observe` und `ObservationStore.Remember` wie `Observe`.
  - Ist das Bild gleich dem zuletzt gesendeten, reicht `screen unchanged`. Das gilt nur für Bilder aus demselben Aufruf davor und danach, weil der HTTP-Server zustandslos ist und mehrere Clients haben kann.
- **Dateien:** `Tools/InputTools.cs`, `Tools/PerformTools.cs`, `Tools/ToolEnums.cs`, `Server/McpServerSetup.cs`, Schema- und Paritätstests
- **Aufwand:** mittel. **Risiko:** Der Rückgabetyp wechselt von Text zu mehreren Blöcken. `ErrorFlagFilter` muss `[ERROR]` weiter erkennen.
- **Abnahme:** Der Ablauf „Menü öffnen, Eintrag wählen, Dialog lesen“ kommt ohne einzelnes `Wait`, `Screenshot` oder `Observe` aus. Bestehende Aufrufe liefern denselben Text wie vorher.

### A4 — Klicks auf Koordinaten stoppen, wenn das Fenster gewechselt hat

- **Nutzen:** Kein Klick mehr in einen Dialog, der mitten in der Kette aufgegangen ist. Das schließt eine Lücke bei Koordinaten, die Element-Ids nicht haben.
- **Beleg:** Der Weg über `loc` klickt ohne Fensterprüfung (`InputTools.cs:82-85`) [G]. In lokalen Sitzungen gingen 242 von 251 Klicks über Koordinaten und 8 über Element-Ids [M]. Opensky bricht den Plan in diesem Fall ab (`app/controls/guard.js:60-67`) [G].
- **Änderung:** `Perform` merkt sich bei jedem Koordinaten-Klick das Vordergrundfenster, das angeklickte Fenster und dessen Besitzer. (Bei der Umsetzung erweitert: Nur das Vordergrundfenster vor dem ersten Klick zu merken, hätte jede Kette gestoppt, deren erster Klick das Zielfenster erst nach vorn holt.) Kommt ein anderes Fenster nach vorn, wird der nächste Koordinaten-Klick nicht gesendet. Die Kette endet mit einem Bild und einer klaren Meldung. Tasten bleiben erlaubt, damit `win+r` und Tippen weiter funktionieren. Abschaltbar mit `stop_on_window_change=false`.
- **Dateien:** `Tools/PerformTools.cs`, `PerformToolsTests`, `CLAUDE.md`
- **Aufwand:** klein. **Risiko:** Ketten, die absichtlich über Fenster hinweg klicken, brauchen den Schalter.
- **Abnahme:** Tests mit gespieltem Fensterwechsel: Klick wird gestoppt, Taste nicht, mit Schalter läuft alles durch.

### B1 — Kleinere Bilder ohne falsche Koordinaten

- **Ergebnis (2027-01-01): anders umgesetzt als geplant.** Ein ausgeschnittenes Fenster senkt die Trefferquote, siehe 5.4. Das Bild
  beginnt deshalb immer bei (0, 0) und endet am rechten und unteren Rand der Fenster im Vordergrund. Es gilt für `look`, `Perform` und
  `Observe` (dort vorher ausgeschnitten, verkleinert und ohne Hinweis). `image_format` für `Screenshot` entfällt: JPEG spart keine Token
  und machte die Antwort nicht messbar schneller.
- **Nutzen:** Das Bild nach einer Aktion kostet weniger Token. Ein Fenster mit 1280 × 800 braucht rund 1.330 statt 4.784. Ob Claude dadurch schneller antwortet, ist offen [V] und wird gemessen.
- **Beleg:** `Perform`, `Screenshot` und `Context` senden PNG in voller Auflösung (`ScreenCaptureService.cs:98-105`) [G]. Auf dem Messrechner waren das 370 KB, als JPEG mit 1568 px 137 KB [M].
- **Änderung:** Für `look=image` nur das Vordergrundfenster aufnehmen, unverkleinert und als JPEG. Die Lage steht wie bei `region` im Text (`DisplayLayout.OriginNote`). Nicht verkleinern, solange das Modell in Pixeln klickt. Für `Screenshot` ein Parameter `image_format`, Vorgabe bleibt PNG.
- **Dateien:** `Services/ScreenCaptureService.cs`, `Tools/PerformTools.cs`, `Tools/SnapshotTools.cs`
- **Aufwand:** klein bis mittel. **Risiko:** Kleine Schrift leidet unter JPEG. Menüs und Dialoge außerhalb des Fensters müssen mit ins Bild, deshalb die sichtbaren Fenster des Prozesses zusammenfassen wie `ObserveTools.ScreenshotRegion`.
- **Abnahme:** 20 Zielklicks aus Fensterbildern treffen genauso oft wie aus Vollbildern.

### B2 — PNG nicht zweimal kodieren

- **Nutzen:** rund 70 ms je `Perform`, `Screenshot` und `Snapshot` ohne Beschriftungen.
- **Beleg:** `AnnotateScreenshot` dekodiert und kodiert auch bei leerer Liste (`ScreenCaptureService.cs:165-186`) [G]. Gemessen: 73 ms zusätzlich zu 110 ms für Aufnahme und erstes PNG [M].
- **Änderung:** Bei leerer Liste das Original zurückgeben. Später direkt auf das Bitmap zeichnen.
- **Dateien:** `Services/ScreenCaptureService.cs`, Test. **Aufwand:** sehr klein. **Risiko:** gering.
- **Abnahme:** Ein Test prüft, dass dieselben Bytes zurückkommen.

### B3 — Weniger Lesungen je geprüftem Schritt

- **Ergebnis (2027-01-01): Punkt 1 umgesetzt, 2 und 3 nicht.** Statt auf Ruhe zu warten (Punkt 2, mindestens 400 statt 300 ms je Schritt) vergleicht `SignatureReuse` Bilder: Die alte Lesung gilt nur, wenn die Fenster des Programms noch Pixel für Pixel so aussehen wie vor dieser Lesung. So wird eine späte, sichtbare Wirkung nicht dem nächsten Schritt zugerechnet. Unter 250 ms je Lesung lohnt der Vergleich nicht, dann wird wie bisher gelesen. Punkt 3 entfällt: Auch der Explorer mit 12 Fenstern brauchte nur noch 477 ms.
- **Nutzen:** Bei Ketten mit Element-Ids entfällt fast die Hälfte der teuren Lesungen.
- **Beleg:** `Click` liest vor und nach der Aktion den ganzen Prozess (`ActionExecutor.cs:287`, `:564-570`, `ObservationService.cs:144-156`) [G]. Median einer Lesung (Excel und Explorer nur ein Lauf): Electron-App A 0,7 s, Mailprogramm 0,5 s, Electron-App B 0,6 s, Excel 2,4 s, Explorer 5,6 s [M].
- **Änderung:**
  1. In `Perform` die Lesung nach Schritt n als Ausgangswert für Schritt n+1 nehmen, wenn beide denselben Prozess betreffen und dazwischen kein anderer Schritt lag.
  2. Vor der zweiten Lesung mit A2 auf Ruhe warten, statt fest 300 ms.
  3. Erst nach einer Messung entscheiden, ob bei Programmen mit vielen Fenstern nur das Zielfenster und die Fensterliste gelesen werden.
- **Bewusst nicht:** Pixel statt UI Automation als Urteil über `changed`. Ein Knopf, der unter dem Zeiger aufleuchtet, sähe wie ein Erfolg aus. Auch Opensky behandelt das als Sonderfall (`app/controls/guard.js:1607-1614`).
- **Geprüft und verworfen:** weniger Eigenschaften abfragen. Selbst mit nur einer Eigenschaft blieb der größte Teil der Zeit übrig, zum Beispiel 286 statt 436 ms bei Electron-App A [M].
- **Dateien:** `Services/ActionExecutor.cs`, `Tools/PerformTools.cs`, `Tools/ElementTargets.cs`
- **Aufwand:** mittel. **Risiko:** Eine späte Wirkung von Schritt n kann Schritt n+1 zugerechnet werden. Punkt 2 verringert das.
- **Abnahme:** Kette mit fünf Klicks: 6 statt 10 Lesungen, dieselben Ergebnisse in den vorhandenen Tests.

### B4 — Hängende Programme schneller aufgeben

- **Ergebnis (2026-12-30): geprüft und verworfen.** Mit eigenen Testfenstern gemessen: Fragt der Server ein Fenster ab, dessen Programm blockiert, kommt der Fehler schon mit den Standardwerten nach 2,0 bis 3,5 s (`ConnectionTimeout` 2 s), auch wenn das Programm vorher schon gelesen wurde oder ein `Invoke` einen Dialog offen hält. Die 20 s entstehen nur bei einer Abfrage an ein bereits gemerktes Element (20,8 s), danach scheitert alles sofort. Eine Vorabfrage mit kurzem Limit brachte keinen Gewinn. Beide Limits gelten für den ganzen Prozess, eine eigene Instanz trennt sie nicht. Ein pauschal kürzeres `TransactionTimeout` würde langsame, gesunde Programme abschneiden (3D-Programm: 4,8 s). Woher die 21,7 s unten kamen, ist nicht geklärt.
- **Nutzen:** `Observe` und die Prüfung hängen nicht mehr über 20 s an einem Fenster.
- **Beleg:** Ein nicht antwortendes Fenster kostete 21,7 s trotz 5 s Budget [M]. Das Budget wird nur zwischen Fenstern geprüft (`ObservationService.cs:342`) [G]. FlaUI wartet je Anfrage standardmäßig 20 s (`TransactionTimeout`) [G].
- **Änderung:** `TransactionTimeout` der lesenden Instanz auf etwa 5 s setzen. Vorher klären, ob Pattern-Aufrufe über dieselbe Instanz laufen und ihre eigene 2-s-Regel (`PatternCall.cs:32`) unberührt bleibt.
- **Dateien:** `Services/ObservationService.cs`. **Aufwand:** klein. **Risiko:** Langsame, aber gesunde Programme gelten zu früh als nicht lesbar. Der Explorer brauchte in einem Lauf 7,7 s für zehn Fenster zusammen.
- **Abnahme:** Ein Testfenster mit blockiertem UI-Thread wird in höchstens 6 s als `unreadable` gemeldet. MCS bleibt lesbar.

### B5 — Element-Ids schneller auflösen

- **Nutzen:** rund 30 bis 100 ms je Element-Schritt.
- **Beleg:** `WalkPath` fragt jedes Geschwister-Element einzeln ab (`ObservationService.cs:620-643`) [G]. Mit einer gebündelten Abfrage je Ebene sank die Zeit von 162 auf 95 ms (Electron-App A), von 199 auf 103 ms (Electron-App B) und von 146 auf 113 ms (Explorer). Alle 24 Stichproben fanden dasselbe Element [M].
- **Änderung:** Je Ebene ein `CacheRequest` für Element und Kinder mit demselben Filter wie bei `Observe`.
- **Dateien:** `Services/ObservationService.cs`. **Aufwand:** klein. **Risiko:** gering, der bisherige Weg bleibt als Rückfall.
- **Abnahme:** Gleiche Treffer wie vorher auf MCS, Explorer und einer Chromium-App.

### C1 — `wait_for` als Schritt in `Perform`

- **Nutzen:** „Klicken, auf Dialog warten, tippen“ in einem Aufruf, auch wenn die Reaktion länger dauert als A2 abdeckt.
- **Beleg:** `Perform` kennt nur `wait` in Sekunden (`PerformTools.cs:14`, `:239-240`) [G]. `WaitFor` und `WaitRules` gibt es schon.
- **Abgrenzung:** `feat/expect` baut ein eigenes Prüfwerkzeug und nennt einen `expect`-Schritt in `Perform` als spätere Folge. Erst über diesen Branch entscheiden, dann C1 bauen.
- **Dateien:** `Tools/PerformTools.cs`, `Tools/WaitForTools.cs`. **Aufwand:** mittel. **Risiko:** lange Aufrufe, deshalb höchstens 30 s je Schritt.
- **Abnahme:** Die Kette wartet auf einen Dialog und tippt erst danach. Nach Ablauf der Zeit endet sie ohne weitere Eingabe.

### C2 — Anweisungen des Servers auf den kurzen Weg ausrichten

- **Nutzen:** Claude nutzt die schnellen Wege von selbst. Heute steht `Context` mit Vollbild an erster Stelle (`McpServerSetup.cs:41`) [G].
- **Beleg:** Opensky sagt in wenigen Sätzen, wann das Modell bündeln und wann es neu hinsehen soll (`app/realtime.js:14-17`) [G]. Im Dezember gingen bei `Click` und `Type` zusammen 8 von 25 Aufrufen über Element-Ids [M]. Das ist zu wenig für ein Urteil, deshalb vorher und nachher zählen.
- **Änderung:** Drei Regeln nach vorn: mit `Observe` oder Fensterbild beginnen, zusammengehörige Schritte in `Perform` bündeln, `look` statt `Wait` und `Screenshot` nutzen. Erst nach A2 und A3.
- **Dateien:** `Server/McpServerSetup.cs`, Beschreibungen in `Tools/`, `README.md`
- **Aufwand:** klein. **Risiko:** gering. **Abnahme:** Messreihe aus Abschnitt 5 mit weniger Runden bei gleicher Erfolgsquote.

---

## 4. Was wir nicht übernehmen, und was wir besser machen

### 4.1 Nicht übernehmen

| Opensky | Grund |
|---|---|
| Zeichenweises Tippen mit 15 ms Pause | langsamer als `SetValue` oder ein `SendInput`-Block |
| `TreeWalker` Knoten für Knoten | 512 Knoten in 3,0 s, während unser Lauf über das ganze Fenster 0,4 s brauchte (Electron-App B) [M]. Gemessen mit einem Nachbau über FlaUI, nicht mit `opensky-controls.exe` |
| Koordinaten von 0 bis 1000 | bricht alle bestehenden Aufrufe, bringt Rundung und löst nichts, solange Bilder unverkleinert sind |
| Dauerhafter Videostrom | ständige Last und Aufnahmeanzeige, bei 24 bis 44 ms je Bild unnötig |
| Wechsel zu DXGI oder Windows Graphics Capture | gleiche Begründung. Erst prüfen, wenn die Aufnahme in der Messung auffällt |
| Eigener Hilfsprozess für UI Automation | großer Umbau. B4 löst den häufigsten Fall. Wieder prüfen, wenn Hänger bleiben |
| Rückfrage beim Menschen vor jedem Klick | WindowsMCP.NET läuft oft ohne Person am Gerät, Freigaben regelt der Client |

### 4.2 Was WindowsMCP.NET schon besser macht

- Element-Ids halten über mehrere Aufrufe und werden vor jeder Aktion live geprüft.
- `Observe` liefert auch Eingabefelder, Werte und Zustände. Opensky lässt Felder weg.
- Werte werden nach dem Tippen zurückgelesen (`value_verified`).
- `WaitFor` wartet auf eine Bedingung. Opensky kennt nur `wait` mit 400 ms (`app/main.js:3004-3007`).
- Bilder funktionieren auch in getrennten RDP-Sitzungen.
- Mehrere Clients können über das Netz zugreifen, mit Schlüssel und IP-Liste.

`WaitFor`, `ControlStatus`, `DisplayInventory` und `region` sind auf `origin/master` vorhanden. Die Branches `claude/waitfor` und `claude/region-screenshots` sind inhaltlich übernommen. Offen sind `feat/expect` (Prüfwerkzeug, Stand Oktober), ein Testfix zu `ProcessGuard` und zwei Branches zur .NET-Laufzeit. Keiner davon enthält Maßnahmen aus Abschnitt 3.

### 4.3 Schutzfunktionen, die nicht für Tempo geopfert werden

- Eingaben erreichen nur das aufgelöste Ziel, keine Aktion läuft doppelt (`ActionExecutor.cs:240-245`).
- `ControlGuard.Enter()` vor jeder Aktion und jedem Schritt (`PerformTools.cs:134-137`).
- Tasten nur bei bestätigtem Fokus.
- Passwortfelder werden weder gelesen noch geprüft oder gemeldet.
- Ein laufender Pattern-Aufruf wird nie mit der Maus wiederholt.
- Das Overlay ist nie im eigenen Bild. Der `ScreenSettler` muss dieselbe Aufnahme nutzen.
- Nicht lesbare Fenster werden gemeldet, nie verschwiegen.

Opensky schützt zusätzlich gegen Anweisungen aus Bildschirminhalten: Beschriftungen gehen als „Untrusted screen data only“ ans Modell (`app/controls/map.js:143`), auffällige Namen wie Schlüssel werden ausgefiltert (`app/controls/map.js:18-27`). Der Hinweis passt als ein Satz in C2.

### 4.4 Lizenzen

Beide Projekte stehen unter der MIT-Lizenz (`LICENSE` in beiden Repos) [G]. Für Ideen ist kein Hinweis nötig. Würde später Code übernommen, müssten der Urheberhinweis „Copyright (c) 2026 Saad Kamal and Opensky contributors“ und der Lizenztext mitgeliefert werden, etwa in einer Datei `THIRD-PARTY-NOTICES.md`. Dieser Plan sieht das nirgends vor.

---

## 5. Messplan

### 5.1 Ausgangswerte vom 2026-12-30

Entwicklungsrechner mit 8 Kernen, Bildschirme 2560 × 1440 und 1920 × 1080. Das Messprogramm nutzte eine Kopie des Quellstands `b0f3f78`. Es lief mit niedriger Priorität auf 6 Kernen, daneben lief mindestens ein NUnit-Lauf. Die Werte taugen für Verhältnisse, nicht als Bestwerte. Keine Eingaben, keine Bilder gespeichert oder verschickt.

**Bilder**, Median und Spanne:

| Vorgang | Zeit | Größe |
|---|---:|---:|
| GDI-Kopie 340 × 240 | 21 ms (6–38) | – |
| GDI-Kopie 1280 × 800 | 24 ms (21–40) | – |
| GDI-Kopie 2560 × 1440 | 44 ms (39–72) | – |
| Kopie und PNG | 110 ms (101–133) | 371 KB |
| zusätzlich `AnnotateScreenshot` ohne Beschriftung | 73 ms (65–323) | 371 KB |
| Kopie und JPEG 1568 px, Qualität 80 | 105 ms (90–243) | 137 KB |
| Kopie und JPEG 1440 px, Qualität 78 | 92 ms (83–101) | 113 KB |

**UI Automation**, Fenster meist im Hintergrund:

| Programm | `Observe` | Lesung für die Prüfung | Läufe |
|---|---:|---:|---:|
| Mailprogramm | 572 ms | 536 ms | 5 / 5 |
| Electron-App A | 854 ms | 736 ms | 5 / 5 |
| Electron-App B | 5.092 ms, davon 4.711 ms Sichtbarkeitsprüfung | 593 ms | 1 / 5 |
| Excel | 3.732 ms | 2.361 ms | 2 / 1 |
| 3D-Programm | 5.940 ms | 4.779 ms | 1 / 1 |
| Explorer, 10 Fenster | 7.806 ms | 5.562 ms | 1 / 1 |

Zur Gegenprobe der installierte Server mit normaler Priorität: Explorer 3.004 ms, 3D-Programm 1.090 ms und beim zweiten Mal 5.020 ms. Die hohen Zeiten liegen also nicht nur am Messprogramm, schwanken aber stark.

**Nutzung aus 82 lokalen Claude-Code-Protokollen**, September bis Dezember, alle Rechner. Ausgewertet wurden nur Werkzeugnamen, Zeiten, Größen und Zielart, keine Inhalte:

| Kennzahl | Wert |
|---|---:|
| Aufrufe von windows-mcp | 2.643 |
| `Screenshot` / `Click` / `Wait` / `Perform` / `Observe` / `WaitFor` | 418 / 251 / 199 / 60 / 18 / 13 |
| Pause des Modells zwischen zwei Aufrufen (n = 1.209) | 4,6 s |
| Bild vor dem Ende von `Wait` fertig | 162 von 163 |

Die Protokolle mischen ältere Serverversionen. `Observe` und `WaitFor` gibt es erst seit Herbst, ihre geringe Zahl zeigt deshalb nicht allein fehlende Nutzung.

### 5.2 Offene Messungen

Alle brauchen Klicks und laufen deshalb auf einem Testrechner oder in einer VM, nicht auf einem Arbeitsplatz.

| Nr. | Messung | Klärt |
|---|---|---|
| M1 | Fünf feste Aufgaben, je fünf Läufe, vor und nach jeder Stufe: Editor-Text speichern, Rechner, Explorer-Ordner anlegen, Einstellung ändern, MCS-Dialog ausfüllen. Gezählt werden Runden, Gesamtzeit, Token, Erfolg | Gesamtnutzen |
| M2 | Zeit von der Aktion bis zum ruhigen Bild in denselben Programmen | Startwerte für A2 |
| M3 | Antwortzeit des Modells mit Vollbild, Fensterbild und `Observe`-Text | ob B1 Zeit spart |
| M4 | `Observe` und Prüflesung im Vordergrund auf ruhigem Rechner, je 20 Läufe | Umfang von B3 |
| M5 | Dieselben Aufgaben mit Opensky auf demselben Rechner | fairer Vergleich |

Ziel nach Stufe 2: mindestens 30 % weniger Runden in M1 bei gleicher Erfolgsquote. Das ist eine Zielmarke, keine Vorhersage.

### 5.3 Ergebnis von M1 (2027-01-01): Zielmarke verfehlt

Testrechner mit Windows 11 (VM, echte Mausklicks), Version 2026.12.8 gegen 2027.01.3, Claude Sonnet 5.6 ohne Kopf, abwechselnd,
fünf Aufgaben mit je fünf Läufen. Statt des MCS-Dialogs ein eigenes WinForms-Formular mit 1,5 s Ladezeit und Rückfrage.
PowerShell, Dateien und Registry waren gesperrt. Der Erfolg wurde außerhalb von Claude geprüft (Datei, Ordner, Registry, Anzeige).

| Summe der Mittel über fünf Aufgaben | 2026.12.8 | 2027.01.3 | Unterschied | 95-%-Bereich |
|---|---:|---:|---:|---:|
| Erfolg | 25 / 25 | 25 / 25 | – | – |
| Runden | 43,8 | 48,2 | +10 % | +2 bis +19 % |
| Werkzeugaufrufe | 69,6 | 57,2 | −18 % | −26 bis −9 % |
| Gesamtzeit | 228 s | 211 s | −7 % | −14 bis 0 % |
| Eingabe-Token (mit Cache) | 1,08 Mio. | 1,30 Mio. | +21 % | +7 bis +37 % |
| Kosten laut Claude Code | 0,52 $ | 0,61 $ | +18 % | +7 bis +30 % |

Median der Gesamtzeit je Aufgabe (alt → neu): Editor 72 → 56 s, Rechner 29 → 31 s, Explorer 42 → 22 s, Ordneroptionen 50 → 63 s,
Formular 32 → 37 s.

- **`look` spart Aufrufe, keine Runden:** Die alte Version bekam in 106 von 219 Runden mehrere Aufrufe auf einmal, meist Aktion und `Observe`.
  Die neue in 39 von 241. Die Annahme aus A3, jeder Aufruf koste eine Runde, stimmt für dieses Modell nicht.
- **Mehr Token:** `look=both` wurde in 66 von 129 Fällen gewählt und liefert Bild und Liste. Die Werkzeugbeschreibungen sind rund 1.160 Token länger.
- **Fehler, beide Versionen: Tippen ohne Element-Id kam im Windows-11-Editor falsch an.** In 10 von 10 Läufen, in den gemeldeten
  Inhalten stand „Messung / 22222222222“ statt „Messung eins / Wert 42“. Claude bemerkte es jedes Mal und tippte neu.
  **Behoben (`TextTyper`):** Der Editor hängt nach einem Leerzeichen kurz nach, wartende Unicode-Tasten werden dann alle zum zuletzt
  gesendeten Zeichen. Pausen zwischen Wörtern oder Zeichen (1 bis 40 ms) halfen nicht, der Text geht dort jetzt in einer Nachricht hinein.
- **Fehler, beide Versionen: falsche Meldung „the user took over the desktop“.** Nach jeder Auswahl einer Registerkarte im Win32-Dialog
  über SelectionItem (in 7 von 7 Läufen) wurde danach eine Aktion abgelehnt, in den 3 Läufen ohne diese Auswahl nie. Traf 5 von 5
  neuen und 2 von 5 alten Läufen und verzerrt den Vergleich bei den Ordneroptionen.
  **Behoben (`HookClassifier.IsAccessibilityKey`):** Windows drückt bei solchen Aufrufen selbst die reservierte Taste 0xB9, unser
  Schutz hielt das für den Menschen.
- Beide Korrekturen sind auf dem Testrechner gegengeprüft: alte Version in allen Fällen falsch, neue in allen richtig. M1 ist damit
  nicht wiederholt.
- **Kleinigkeit:** `wait` in `Perform` lehnt Kommazahlen wie `1.5` mit `FormatException` ab.

Grenzen: ein Modell, kurze Aufgaben, kein MCS. Der Stand vor den Umbauten ist nachträglich mit der alten Version gemessen.

### 5.4 Ergebnis von M3 und neue Nutzenmessung (2027-01-01)

M3: 24 Ziele in vier Fenstern (Formular, Rechner, Explorer, Ordneroptionen) auf 1920 × 1080, Claude Sonnet 5.6 nennt die Klickstelle.

| Was das Modell sieht | Treffer | Eingabe-Token je Frage | Antwortzeit | Größe |
|---|---:|---:|---:|---:|
| Ganzer Bildschirm, PNG | 48 / 48 | 3.445 | 0,95 s | 1.472 KB |
| Ganzer Bildschirm, JPEG | 48 / 48 | 3.445 | 0,88 s | 182 KB |
| Fenster ausgeschnitten, Lage im Text | 123 / 144 | 1.660 | 0,84 bis 1,13 s | 54 bis 61 KB |
| Ab (0, 0) bis Fensterrand, mit Hinweis, JPEG | 96 / 96 | 2.140 | 0,79 bis 0,83 s | 91 KB |
| Ab (0, 0) bis Fensterrand, mit Hinweis, PNG | 48 / 48 | 2.144 | 0,87 bis 0,93 s | 529 KB |
| Nur Elementliste | 48 / 48 | 1.864 | 0,71 s | – |

- Kleinere Bilder sparen Token, aber kaum Antwortzeit. Die Fehler beim Ausschnitt entstanden fast alle, weil die Lage nicht addiert wurde.
- Ohne den Hinweis trafen nur 26 von 96: Das Modell kannte die Bildschirmgröße und hielt das Bild für verkleinert.

Nutzen wie in 5.3, neuer Stand mit B1 und den beiden Korrekturen, je drei Läufe, später am selben Tag und nicht abwechselnd:

| Summe der Mittel über fünf Aufgaben | 2026.12.8 | 2027.01.3 | neuer Stand | gegen 2026.12.8 (95-%-Bereich) |
|---|---:|---:|---:|---:|
| Erfolg | 25 / 25 | 25 / 25 | 15 / 15 | – |
| Runden | 43,8 | 48,2 | 41,0 | −6 % (−12 bis 0) |
| Werkzeugaufrufe | 69,6 | 57,2 | 46,7 | −33 % (−39 bis −26) |
| Gesamtzeit | 228 s | 211 s | 161 s | −29 % (−34 bis −24) |
| Eingabe-Token | 1,08 Mio. | 1,30 Mio. | 1,02 Mio. | −5 % (−14 bis +4) |

Die Zielmarke von 30 % weniger Runden ist weiter verfehlt, die Zeit sinkt aber deutlich. Welcher Anteil auf B1 und welcher auf die
Korrekturen entfällt, ist nicht getrennt gemessen.

### 5.5 Ergebnis von M2 (2027-01-01): Startwerte bleiben

Testrechner mit Windows 11 (VM), echte Maus- und Tastatureingaben, 18 Aktionen in Editor, Rechner, Explorer, Ordneroptionen,
Startmenü und einem WinForms-Formular, je 6 Läufe. Aufgenommen wurde derselbe Ausschnitt wie bei `ScreenSettler`, alle 25 bis 40 ms,
2,6 s lang. Die Regel wurde danach auf den Aufnahmen nachgerechnet, nicht im Server gemessen. Zeit null ist das Ende der Eingabe.

| Aktion (Median) | erste Änderung | ganz ruhig |
|---|---:|---:|
| Text tippen, Ziffer, Reiter wechseln | 0 ms | 0 bis 36 ms |
| Ordner öffnen, neuer Ordner, Auswahlliste, Rückfrage | 0 bis 92 ms | 92 bis 345 ms |
| Menüs, Kontextmenü | 30 bis 216 ms | 352 bis 422 ms |
| Neues Explorer-Fenster, Häkchen, Suchleiste | 32 bis 77 ms | 520 bis 692 ms |
| Speichern-Dialog | 131 ms | 1.018 ms |
| Startmenü | 0 ms | 2.082 ms |

Ohne das Formular, das absichtlich 1,5 s lädt (102 Läufe). „Grob falsch“ heißt: Mehr als 5 % des Bildes weichen vom Endbild ab,
oder ein Fenster fehlt.

| Mindestzeit / Abstand | Bild im Mittel nach | grob falsch | kleine Reste |
|---|---:|---:|---:|
| 200 / 100 ms | 444 ms | 4 | 17 |
| 300 / 100 ms | 493 ms | 2 | 16 |
| **400 / 100 ms (heute)** | **546 ms** | **1** | **18** |
| 600 / 100 ms | 689 ms | 0 | 11 |
| 400 / 200 ms | 688 ms | 0 | 6 |

- Entscheidung: 400, 100 und 1.200 ms bleiben. Die Obergrenze wurde nie erreicht, das späteste Bild kam nach 920 ms.
- Der eine grobe Fehler war ein Kontextmenü, das sich erst nach mehr als 600 ms zeigte. Ein Abstand von 200 ms hätte
  ihn vermieden, kostet aber jede Kette im Mittel 140 ms.
- Die kleinen Reste: Der Editor zeichnet Suchleiste (0,1 % der Bildpunkte) und Speichern-Dialog (0,3 %) in zwei Schüben fertig, das
  Startmenü einen Teil seines Inhalts nach 1,5 s (1,5 bis 2 %). Menü und Dialog sind auf diesen Bildern schon da.
- Das Formular mit 1,5 s Ladezeit war in allen 6 Läufen zu früh fotografiert, wie erwartet. Dafür gibt es `wait_for` (C1).
- Nicht gemessen: MCS, langsamere Rechner, erster Start eines Programms, 2026.12.8 zum Vergleich.

## 6. Reihenfolge

Jeder Schritt ist ein eigener Branch mit eigenem Test und kann allein ausgeliefert werden.

**Stufe 1 — Fehler beheben**
- [x] 1a. A1: Markierung von `Wait` und `WaitFor`, Test
- [x] 1b. A1: Gegenprobe in Claude Code nach der Installation
- [x] 2. B2: kein zweites PNG
- [x] 3. M1 und M2 auf dem Testrechner: nachgeholt, siehe 5.3 und 5.5

**Stufe 2 — Runden sparen**
- [x] 4. A2: `ScreenSettler`, zuerst nur in `Perform`. Startwerte mit M2 bestätigt, siehe 5.5
- [x] 5. A4: Stopp bei Fensterwechsel
- [x] 6. A3: `look` für `Perform` und die Einzelwerkzeuge
- [x] 7a. C2: Anweisungen anpassen
- [x] 7b. M1 wiederholen: Zielmarke verfehlt, siehe 5.3

**Stufe 3 — Lokale Zeit senken**
- [x] 8a. Neu: Sichtbarkeitsprüfung in `Observe` beschleunigen (Electron-App B: 4,7 von 5,1 s), sie bremst auch `look=state`
  - Umgesetzt mit `VisibilityPass` und `LayerOrder`: UI Automation wird nur noch gefragt, wo frühere Antworten nichts zeigen. Gemessen alt gegen neu (Median aus 6 Läufen, nur die Prüfung): Mailprogramm mit 500 Elementen 2.452 → 163 ms, WinForms-Testfenster mit verdeckten Panes 718 → 329 ms.
  - Gleiche Elemente im WinForms-Fenster. Im Mailprogramm eine Abweichung, dort war die alte Antwort falsch: ein sichtbarer Button fehlte, weil sein Bild als „offscreen“ gemeldet wird.
  - Nebenbefund: Chromium antwortet auf die erste Abfrage an einem Punkt teils anders als auf die folgenden (14 von 142 Elementen). Nicht behoben.
  - Vergleich an MCS (31.12.2026): alt und neu liefern dieselben Elemente, aber kein Zeitgewinn: Das Hauptfenster
    wird in beiden Versionen nicht geprüft. Als Hauptfenster gilt das unterste Fenster des Prozesses, und das ist
    dort ein minimiertes Nebenfenster. Mit einer Messvariante, die das größte Fenster prüft: wieder dieselben
    Elemente, 25 statt 32 Abfragen, Prüfung 702 → 439 ms (Median aus je 4 Läufen).
  - Behoben mit `WindowRoles`: Geprüft werden alle eigenständigen Fenster eines Prozesses, nicht mehr nur das unterste.
    Minimierte Fenster liefern keine Elemente. Dialoge, Menüs und Panes mit Besitzerfenster gelten weiter als sichtbar.
  - Gemessen an WinForms-Testfenstern (01.01.2027, sichtbarer Desktop): Mit minimiertem Nebenfenster zuunterst fallen
    genau die 16 Knöpfe einer verdeckten Pane, das verdeckte Fenster dahinter und das minimierte Fenster weg (61 → 32 Elemente),
    bei offenem Menü dieselben 16 Knöpfe und die fünf doppelt gelisteten Einträge (58 → 37). Unverändert: Dialog mit Besitzer, zwei gleichwertige Fenster
    und das Testfenster mit verdeckten Panes (122 Elemente, Prüfung 325 → 335 ms). Wo das Hauptfenster vorher ungeprüft
    blieb, kostet die Prüfung jetzt rund 130 bis 160 ms.
  - Mailprogramm, unverdeckt: dieselben 500 Elemente (Obergrenze der Messung), Prüfung 176 → 189 ms, im Rahmen der Streuung.
  - Offen: Vorher/nachher-Messung der Korrektur an MCS.
- [x] 8b. M4, danach B3. B4 ist verworfen, siehe dort
  - M4 (01.01.2027, Arbeitsplatz mit laufenden Programmen, Fenster nicht gezielt im Vordergrund), Median einer
    Prüflesung: Electron-App 140 ms, Explorer mit 12 Fenstern 477 ms, Messenger 136 ms, Telefonprogramm 1.569 ms,
    WinForms-Testfenster mit 120 Elementen 319 ms, mit 350 Elementen 982 ms. Zwei Bilder samt Vergleich: 33 bis 207 ms.
  - B3 umgesetzt mit `SignatureReuse`: Kette mit fünf Klicks 6 statt 10 Lesungen, im Testfenster in allen vier Läufen,
    alle Wirkungen richtig gemeldet. Ganze Kette im Mittel 6,9 → 6,3 s (120 Elemente, je 4 Läufe, stark streuend) und
    14,1 → 11,7 s (350 Elemente, je 3 Läufe). Geklickt wurde über UIA-Patterns, nicht mit der Maus.
- [x] 8c. B5: Element-Ids schneller auflösen
  - Gemessen alt gegen neu, nur lesend, je 24 Elemente in zwei Durchgängen (Mediane): Electron-App 66 → 42 und 50 → 30 ms,
    Explorer 43 → 35 und 42 → 29 ms, WinForms-Testfenster mit 120 Elementen 181 → 157 und 203 → 191 ms. Alle 144 Treffer
    sind dieselben Elemente. Der Gewinn je Schritt ist klein, die Vermutung „größter Rest der Zeit“ traf nicht zu.
  - Falle: Die Abfrage braucht `TreeFilter` wie bei `Observe`. Ohne ihn lieferte UI Automation in der Taskleiste und in
    Chromium nur eines von drei Kindern, obwohl die Suche dieselbe Bedingung hat.
  - Nicht an MCS geprüft.
- [x] 9. M3, danach B1: siehe 5.4
- [x] 10. C1: `wait_for` als Schritt in `Perform`
  - Baut nur auf `WaitFor` auf (`WaitForTools.Run`) und braucht `feat/expect` nicht. Über den Branch muss dafür nicht entschieden werden.
  - Nicht erfüllt oder nicht prüfbar: Die Kette endet immer, auch mit `stop_on_error=false`. `changed` ist gesperrt, weil die
    Änderung vor Beginn des Schritts schon vorbei sein kann.
  - Dabei geschlossen: Greift während einer langen Wartezeit jemand ein und ist die Sperrzeit wieder um, hätte die Kette
    weitergetippt. `ControlTurn` lehnt den nächsten Schritt jetzt ab.
  - Geprüft auf dem Testrechner (01.01.2027, WinForms-Testfenster, je ein Lauf): Dialog nach 2,5 s, Text landet im Dialog, ganze Kette
    3,9 s; Warten auf ein Element im Dialog; Dialog bleibt aus, es wird nichts getippt; Taste während der Wartezeit, der nächste
    Schritt wird abgelehnt. Nicht an MCS geprüft, Nutzen in Runden nicht gemessen.

Nach Stufe 2 entscheiden die Messwerte, ob und in welcher Reihenfolge Stufe 3 nötig ist.

**Für die Umsetzung:** Testgetrieben arbeiten. Bei jeder Änderung an Tool-Parametern `ToolSchemaTests`, Paritätstests und die Angaben in `CLAUDE.md` und `README.md` nachziehen.
