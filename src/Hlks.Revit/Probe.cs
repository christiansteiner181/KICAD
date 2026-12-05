// Machbarkeitsprobe: Revit-Netz → KICAD-Projekt → Sanitär-Dimensionierung des Kerns (Modul 4 Teil B) → Ergebnis als Kommentar zurück ans
// Revit-Element. Schreiben in einer Revit-Transaktion; Trockenlauf = Transaktion zurückrollen (wie der Trockenlauf des Kerns).
// Bericht als JSON unter %USERPROFILE%\HLKS_CAD_build\revit_probe\.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Hlks.Kern;

namespace Hlks.Revit;

public static class Probe
{
    public static string BerichtOrdner => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HLKS_CAD_build", "revit_probe");

    /// <summary>Führt die Probe am Dokument aus und gibt den Bericht zurück (auch als Datei abgelegt, Pfad in «datei»).</summary>
    public static JsonObject Ausfuehren(Document doc, bool schreiben)
    {
        var uhr = Stopwatch.StartNew();
        var bericht = new JsonObject
        {
            ["modell"] = doc.PathName is { Length: > 0 } pn ? pn : doc.Title,
            ["revit"] = doc.Application.VersionNumber + " " + doc.Application.VersionBuild,
            ["zeit"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
            ["schreiben"] = schreiben,
        };
        try
        {
            var katalog = Katalog.Laden(Katalog.StandardOrdner());
            bericht["katalog"] = katalog.Ordner;
            var netz = new RevitNetz(doc, katalog);
            bericht["lesen_ms"] = uhr.ElapsedMilliseconds;
            bericht["statistik"] = netz.Statistik.DeepClone();
            bericht["meldungen"] = netz.Meldungen.DeepClone();

            var t0 = uhr.ElapsedMilliseconds;
            var dim = (JsonObject)Tuer.Abfrage(netz.Projekt, "sanitaer_dimensionierung", []);
            bericht["rechnen_ms"] = uhr.ElapsedMilliseconds - t0;
            bericht["normtabellen"] = dim["normtabellen"]?.DeepClone();
            bericht["hinweise"] = dim["hinweise"]?.DeepClone();
            var zeilen = (dim["leitungen"] as JsonArray ?? []).OfType<JsonObject>().ToList();

            // Ergebnis je Leitung als Kommentar
            var texte = new Dictionary<ElementId, string>();
            int zuKlein = 0, mitSoll = 0;
            foreach (var z in zeilen)
            {
                if ((string?)z["leitung"] is not { } kz || !netz.Zuordnung.TryGetValue(kz, out var id)) continue;
                var t = Kommentar(z);
                if (t is null) continue;
                texte[id] = t; mitSoll++;
                if (z["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var b) && !b) zuKlein++;
            }
            bericht["ergebnis"] = new JsonObject
            {
                ["leitungenGerechnet"] = zeilen.Count, ["mitErgebnis"] = mitSoll, ["gezeichnetZuKlein"] = zuKlein,
                // Hauptleitungen zur Plausibilität: je Medium die drei mit der grössten Summe
                ["hauptleitungen"] = new JsonArray(zeilen.Where(z => z["dnSoll"] is not null || z["qd"] is not null)
                    .GroupBy(z => (string?)z["medium"] ?? "")
                    .SelectMany(g => g.OrderByDescending(z => (double?)(z["summeDu"] ?? z["summeLu"]) ?? 0).Take(3))
                    .Select(z => (JsonNode)z.DeepClone()).ToArray()),
                ["trinkwasserMitRohr"] = zeilen.Count(z => z["rohrSoll"] is JsonValue),
                ["trinkwasserOhneTabelle"] = zeilen.Count(z => z["qd"] is not null && z["tabelle"] is null),
            };

            var t1 = uhr.ElapsedMilliseconds;
            using (var tr = new Transaction(doc, "KICAD-Probe: Sanitär dimensioniert"))
            {
                tr.Start();
                int geschrieben = 0;
                foreach (var (id, text) in texte)
                    if (doc.GetElement(id)?.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) is { IsReadOnly: false } p && p.Set(text)) geschrieben++;
                // Gegenprobe: zurücklesen
                int gelesen = texte.Count(x => doc.GetElement(x.Key)?.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == x.Value);
                if (schreiben) tr.Commit(); else tr.RollBack();
                bericht["rueckschreiben"] = new JsonObject
                {
                    ["geschrieben"] = geschrieben, ["zurueckgelesen"] = gelesen,
                    ["status"] = schreiben ? "übernommen" : "Trockenlauf – zurückgerollt",
                    ["ms"] = uhr.ElapsedMilliseconds - t1,
                };
            }
        }
        catch (Exception ex)
        {
            bericht["fehler"] = ex.ToString();
        }
        bericht["gesamt_ms"] = uhr.ElapsedMilliseconds;
        Directory.CreateDirectory(BerichtOrdner);
        var datei = Path.Combine(BerichtOrdner, $"bericht_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        bericht["datei"] = datei;
        File.WriteAllText(datei, bericht.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return bericht;
    }

    static string Z(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString("0.###", CultureInfo.InvariantCulture) : n?.ToString() ?? "–";

    /// <summary>Kurztext für den Revit-Kommentar: Abwasser ΣDU → DN Soll, Trinkwasser ΣLU, QD (und Rohr, wenn eine Tabelle passt).</summary>
    static string? Kommentar(JsonObject z)
    {
        var ok = z["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) ? (b ? "" : " – gezeichnet zu klein") : "";
        if (z["dnSoll"] is not null)
            return $"KICAD {z["medium"]} {z["art"]}: ΣDU {Z(z["summeDu"])} → DN {Z(z["dnSoll"])}{ok}";
        if (z["qd"] is not null)
            return $"KICAD {z["medium"]}: ΣLU {Z(z["summeLu"])}, QD {Z(z["qd"])} l/s{(z["rohrSoll"] is { } r ? " → " + r : "")}{ok}";
        return null;
    }
}
