# Machbarkeitsprobe «KICAD-Kern in Revit» – 05.12.2026

Auftrag Christian, 05.12.2026: «Machbarkeitsprobe Kern». Das ist der erste Schritt des Konzepts «KICAD als Revit-Erweiterung»: ein Sanitärnetz aus Revit lesen, mit dem Kern dimensionieren und zurückschreiben.

## Ergebnis: machbar

Der KICAD-Kern (`Hlks.Kern`, net10.0) läuft **unverändert in Revit 2027** (.NET 10). Zwischen Revit und Kern braucht es nur eine Übersetzungsschicht, keinen Umbau des Kerns.

Lauf am Autodesk-Beispiel «Snowdon Towers Sample Plumbing.rvt», Revit 2027.4, unbeaufsichtigt mit `werkzeuge/revit_probe.ps1 -Modell …`:

| Schritt | Ergebnis | Zeit |
|---|---|---|
| Revit lesen → KICAD-Projekt | 3051 Rohre (KW 1538, WW 681, SW 832), 2776 Formteile, 178 Apparate, 31 Wassererwärmer; 3041 Leitungen übernommen, 10 abgelehnt | 200 s |
| Kern rechnen (`sanitaer_dimensionierung`, Normtabellen aus dem Büroordner) | 3041 Leitungen, 2625 mit Ergebnis | 0,3 s |
| Zurückschreiben (Kommentar am Rohr, eine Transaktion) | 2625 geschrieben, alle 2625 zurückgelesen | 2,3 s |

Fliessrichtung: 35 von 41 Netzteilen haben eine Wurzel. Wurzeln sind der Gebäudeanschluss aus Revit («BuildingConnection») bzw. der Wassererwärmer. Die 6 kleinen Netzteile ohne Wurzel (zusammen 90 Leitungen) bekamen eine zufällige Richtung.

Beispiel eines Kommentars am Rohr: `KICAD SW anschluss: ΣDU 2 → DN 90`, mit Beleg im Bericht (`Tabelle 9 …, S. 8`).

## Aufbau

- `src/Hlks.Revit/` (nicht in `HLKS_CAD.slnx`, braucht Revit): Add-in mit Register «KICAD», Knopf «Sanitär dimensionieren». Wahl: Trockenlauf (Transaktion zurückgerollt) oder Kommentare schreiben.
  - `RevitNetz.cs` überträgt Revit nach KICAD: Rohr/Schlauch → Leitung, Formstück/Armatur → T-Stück mit einem Anschluss je Connector, Apparat nach Familienname, Fliessrichtung per Breitensuche ab der Wurzel.
  - `Probe.cs` rechnet, schreibt zurück und legt den Bericht ab.
  - `ProbeApp.cs` enthält Knopf und unbeaufsichtigten Lauf (Umgebungsvariable `HK_REVIT_PROBE`).
- `werkzeuge/revit_probe.ps1` baut mit SDK 10, meldet das Add-in in Revit 2027 an und führt bei Bedarf einen Lauf aus. Der Bericht liegt unter `%USERPROFILE%\HLKS_CAD_build\revit_probe\`.

## Befunde und offene Punkte

1. **Lesen ist langsam (200 s).** Der Kern führt rund 6000 einzelne Befehle mit voller Prüfung aus. Das Rechnen selbst ist schnell. Für den Einsatz Leitungen gebündelt anlegen, oder eine Abbildung ohne Befehlsweg vorsehen.
2. **Apparateart nur aus dem Namen** (WC, Waschtisch, Dusche usw., deutsch und englisch). Urinale und Gartenventile («Hose Bib») sind nicht zugeordnet. Für den Einsatz: Zuordnung über einen Familienparameter oder eine Tabelle.
3. **Leitungsart Abwasser geschätzt.** Revit kennt keine Stränge mit Art (Fallstrang usw.). Darum rechnet der Kern Anschlussleitungen als Einzelanschluss, und senkrechte Kurzstücke erscheinen mit unsinnigem Gefälle (z. B. 39 051 %). Nötig ist eine Strangbildung aus Revit-Systemen bzw. aus der Geometrie (senkrecht = Fallleitung).
4. **Trinkwasser ohne Rohrwahl.** Ohne Zuordnung Revit-Rohrtyp ↔ KICAD-Produktlinie gibt es keine Belastungswerttabelle. Geschrieben werden darum nur ΣLU, QT und QD.
5. **Bericht unvollständig.** «Gezeichnet zu klein» meldet der Kern bei 335 Leitungen. Das US-Modell hat Zollmasse, die DN ist aus dem Durchmesser gerundet. Die Hauptleitungen (grösste ΣDU/ΣLU) sind im Bericht noch nicht aufgeführt, die Plausibilität ist darum noch nicht beurteilt.
6. **Armaturen sind als T-Stück abgebildet** (Ventile, Zähler), Ringe werden in Suchreihenfolge gerichtet.
7. **Nicht geprüft:** das deutsche Beispiel «BIM_Projekt_Golden_Nugget-Gebaeudetechnik.rvt», ein echtes H+K-Revit-Projekt, der Knopf in der Oberfläche (nur der unbeaufsichtigte Lauf ist erprobt), und das gleichzeitig geladene HK-AI-BIM-Add-in. In den Läufen hat es keine Dialoge ausgelöst.

## Nächste Schritte (Vorschlag)

Zuordnungstabellen für Apparate und Rohrtypen. Strangbildung für Abwasser. Gebündeltes Anlegen. Danach ein echtes H+K-Modell, und die Ergebnisse statt als Kommentar in eigene Parameter (gemeinsame Parameter KICAD_DN_Soll, KICAD_Beleg).
