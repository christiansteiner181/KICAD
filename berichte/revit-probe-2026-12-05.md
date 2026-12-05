# Machbarkeitsprobe «KICAD-Kern in Revit» – 05.12.2026

Auftrag Christian, 05.12.2026: «Machbarkeitsprobe Kern». Das ist der erste Schritt des Konzepts «KICAD als Revit-Erweiterung»: ein Sanitärnetz aus Revit lesen, mit dem Kern dimensionieren und zurückschreiben.

## Ergebnis: machbar

Der KICAD-Kern (`Hlks.Kern`, net10.0) läuft **unverändert in Revit 2027** (.NET 10). Zwischen Revit und Kern braucht es nur eine Übersetzungsschicht, keinen Umbau des Kerns.

Lauf am Autodesk-Beispiel «Snowdon Towers Sample Plumbing.rvt», Revit 2027.4, unbeaufsichtigt mit `werkzeuge/revit_probe.ps1 -Modell …`:

| Schritt | Ergebnis | Zeit |
|---|---|---|
| Revit lesen → KICAD-Projekt | 3051 Rohre (KW 1538, WW 681, SW 832), 2776 Formteile, 178 Apparate, 31 Wassererwärmer; alle 3051 Leitungen übernommen, 0 abgelehnt (6240 Kern-Befehle) | 1,7 s (Revit lesen 0,3 s, Netz richten 0,7 s, Kern 0,8 s) |
| Kern rechnen (`sanitaer_dimensionierung`, Normtabellen aus dem Büroordner) | 3051 Leitungen, 2627 mit Ergebnis | 0,5 s |
| Zurückschreiben (Kommentar am Rohr, eine Transaktion) | 2627 geschrieben, alle 2627 zurückgelesen | 2,3 s |
| **Gesamt** | | **5,5 s** |

Im ersten Lauf dauerte das Lesen 200 s, weil der Kern jeden der rund 6000 Befehle einzeln ausführte und dabei jedes Mal das ganze Modell kopierte und das Umfeld prüfte. Seit dem 05.12.2026 läuft die Übernahme als **ein** eigener Kern-Befehl (`revit_uebernahme`, registriert über `Projekt.Befehle.Hinzufuegen`, am Kern selbst unverändert). Die Teilbefehle laufen in einer einzigen Arbeitskopie; ein abgelehnter Teilbefehl bricht die Folge nicht ab. Rohre, deren Richtung einem Apparateanschluss widerspricht (Netzteile ohne Wurzel), werden umgedreht (8 Rohre).

Fliessrichtung: 35 von 41 Netzteilen haben eine Wurzel. Wurzeln sind der Gebäudeanschluss aus Revit («BuildingConnection») bzw. der Wassererwärmer. Die 6 kleinen Netzteile ohne Wurzel (zusammen 90 Leitungen) bekamen eine zufällige Richtung.

Beispiel eines Kommentars am Rohr: `KICAD SW anschluss: ΣDU 2 → DN 90`, mit Beleg im Bericht (`Tabelle 9 …, S. 8`).

## Aufbau

- `src/Hlks.Revit/` (nicht in `HLKS_CAD.slnx`, braucht Revit): Add-in mit Register «KICAD», Knopf «Sanitär dimensionieren». Wahl: Trockenlauf (Transaktion zurückgerollt) oder Kommentare schreiben.
  - `RevitNetz.cs` überträgt Revit nach KICAD: Rohr/Schlauch → Leitung, Formstück/Armatur → T-Stück mit einem Anschluss je Connector, Apparat nach Familienname, Fliessrichtung per Breitensuche ab der Wurzel.
  - `Probe.cs` rechnet, schreibt zurück und legt den Bericht ab.
  - `ProbeApp.cs` enthält Knopf und unbeaufsichtigten Lauf (Umgebungsvariable `HK_REVIT_PROBE`).
- `werkzeuge/revit_probe.ps1` baut mit SDK 10, meldet das Add-in in Revit 2027 an und führt bei Bedarf einen Lauf aus. Der Bericht liegt unter `%USERPROFILE%\HLKS_CAD_build\revit_probe\`.

## Befunde und offene Punkte

1. ~~Lesen ist langsam (200 s).~~ Behoben am 05.12.2026, jetzt 1,7 s: Die Übernahme läuft als ein Paket (siehe oben).
2. **Apparateart nur aus dem Namen** (WC, Waschtisch, Dusche usw., deutsch und englisch). Urinale und Gartenventile («Hose Bib») sind nicht zugeordnet. Für den Einsatz: Zuordnung über einen Familienparameter oder eine Tabelle.
3. **Leitungsart Abwasser geschätzt.** Revit kennt keine Stränge mit Art (Fallstrang usw.). Darum rechnet der Kern Anschlussleitungen als Einzelanschluss, und senkrechte Kurzstücke erscheinen mit unsinnigem Gefälle (z. B. 39 051 %). Nötig ist eine Strangbildung aus Revit-Systemen bzw. aus der Geometrie (senkrecht = Fallleitung).
4. **Trinkwasser ohne Rohrwahl.** Ohne Zuordnung Revit-Rohrtyp ↔ KICAD-Produktlinie gibt es keine Belastungswerttabelle. Geschrieben werden darum nur ΣLU, QT und QD.
5. **Bericht unvollständig.** «Gezeichnet zu klein» meldet der Kern bei 335 Leitungen. Das US-Modell hat Zollmasse, die DN ist aus dem Durchmesser gerundet. Die Hauptleitungen (grösste ΣDU/ΣLU) sind im Bericht noch nicht aufgeführt, die Plausibilität ist darum noch nicht beurteilt.
6. **Armaturen sind als T-Stück abgebildet** (Ventile, Zähler), Ringe werden in Suchreihenfolge gerichtet.
7. **Nicht geprüft:** das deutsche Beispiel «BIM_Projekt_Golden_Nugget-Gebaeudetechnik.rvt», ein echtes H+K-Revit-Projekt, der Knopf in der Oberfläche (nur der unbeaufsichtigte Lauf ist erprobt), und das gleichzeitig geladene HK-AI-BIM-Add-in. In den Läufen hat es keine Dialoge ausgelöst.

## Nächste Schritte (Vorschlag)

Zuordnungstabellen für Apparate und Rohrtypen. Strangbildung für Abwasser. Danach ein echtes H+K-Modell, und die Ergebnisse statt als Kommentar in eigene Parameter (gemeinsame Parameter KICAD_DN_Soll, KICAD_Beleg).
