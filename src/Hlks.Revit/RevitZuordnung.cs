// Zuordnung Revit → KICAD aus kataloge/revit_zuordnung.json (Apparateklasse und Sanitärart, Produktlinie der Rohre). Vorrang: Parameter am
// Revit-Exemplar bzw. -Typ (KICAD_Apparat, KICAD_SanitaerArt, KICAD_Produktlinie) › Tabelle › nicht zugeordnet. Jede Zuordnung trägt ihre
// Quelle, damit der Bericht zeigt, woher sie kommt.

using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Hlks.Kern;
using Element = Autodesk.Revit.DB.Element;

namespace Hlks.Revit;

/// <summary>EigeneAnschluesse: Anschlüsse aus der Tabelle statt der Katalogvorgabe (Träger-Klasse, z. B. Urinal als WC).</summary>
public sealed record ApparatWahl(string Klasse, string? SanitaerArt, string[] Anschluesse, string Quelle, bool EigeneAnschluesse = false);

public sealed class RevitZuordnung
{
    public const string Datei = "revit_zuordnung.json";

    /// <summary>Anschlüsse der Apparateklassen des Katalogs (kataloge/klassen.json); Tabelleneinträge mit «anschluesse» ersetzen sie.</summary>
    static readonly Dictionary<string, string[]> KlassenAnschluesse = new(StringComparer.Ordinal)
    {
        ["WC"] = ["sw", "kw"], ["Waschtisch"] = ["sw", "kw", "ww"], ["Dusche"] = ["sw", "kw", "ww"], ["Badewanne"] = ["sw", "kw", "ww"],
        ["Spueltisch"] = ["sw", "kw", "ww"], ["Waschmaschine"] = ["sw", "kw"], ["Ausgussbecken"] = ["sw", "kw", "ww"], ["Bodenablauf"] = ["sw"],
        ["Wassererwaermer"] = ["kw", "ww"],
    };

    sealed record ApparatEintrag(string[] Muster, string Klasse, string? SanitaerArt, string[]? Anschluesse, string? Annahme);

    readonly List<ApparatEintrag> apparate = [];
    readonly List<(string[] Muster, string Produktlinie)> rohre = [];
    readonly List<(double BisDn, string Art)> bodenablauf = [];
    public string[] Wassererwaermer { get; } = [];
    public string[] Gebaeudeanschluss { get; } = [];
    readonly HashSet<string> arten;
    public string Pfad { get; }

    public RevitZuordnung(Katalog k)
    {
        Pfad = Path.Combine(k.Ordner, Datei);
        var j = File.Exists(Pfad) ? JsonNode.Parse(File.ReadAllText(Pfad)) as JsonObject ?? [] : throw new HlksFehler($"{Pfad} fehlt.");
        static string[] Liste(JsonNode? n) => (n as JsonArray ?? []).Select(x => x!.GetValue<string>().ToLowerInvariant()).ToArray();
        foreach (var a in (j["apparate"] as JsonArray ?? []).OfType<JsonObject>())
            apparate.Add(new(Liste(a["muster"]), (string)a["klasse"]!, (string?)a["sanitaerArt"], a["anschluesse"] is JsonArray an ? Liste(an) : null, (string?)a["annahme"]));
        foreach (var r in (j["rohre"] as JsonArray ?? []).OfType<JsonObject>()) rohre.Add((Liste(r["muster"]), (string)r["produktlinie"]!));
        foreach (var b in (j["bodenablaufNachDn"] as JsonArray ?? []).OfType<JsonObject>()) bodenablauf.Add(((double)b["bisDn"]!, (string)b["sanitaerArt"]!));
        Wassererwaermer = Liste(j["wassererwaermer"]);
        Gebaeudeanschluss = Liste(j["gebaeudeanschluss"]);
        arten = (k.Sanitaer?.Arten.Select(x => x.Schluessel) ?? []).ToHashSet(StringComparer.Ordinal);
        // Tabelle prüfen: unbekannte Sanitärart oder Klasse sofort melden statt still falsch rechnen
        foreach (var a in apparate)
        {
            if (a.SanitaerArt is { } s && arten.Count > 0 && !arten.Contains(s)) throw new HlksFehler($"{Datei}: Sanitärart «{s}» gibt es im Katalog nicht.");
            if (!k.Klassen.ContainsKey(a.Klasse)) throw new HlksFehler($"{Datei}: Klasse «{a.Klasse}» gibt es im Katalog nicht.");
        }
    }

    static string? Param(Element e, string name)
    {
        var p = e.LookupParameter(name);
        if (p is null && e is FamilyInstance fi) p = fi.Symbol?.LookupParameter(name);
        if (p is null && e.Document.GetElement(e.GetTypeId()) is { } t) p = t.LookupParameter(name);
        return p?.AsString() is { Length: > 0 } s ? s.Trim() : null;
    }

    public static string Text(Element e)
    {
        var fam = e is FamilyInstance f ? f.Symbol?.FamilyName + " " + f.Symbol?.Name : "";
        return (fam + " " + e.Name).ToLowerInvariant();
    }

    /// <summary>Apparat zu einem Revit-Sanitärobjekt; null = nicht zugeordnet. dnAnschluss = grösster Revit-Anschluss (für Bodenabläufe).</summary>
    public ApparatWahl? Apparat(Element e, double dnAnschluss)
    {
        string? klasse = Param(e, "KICAD_Apparat"), art = Param(e, "KICAD_SanitaerArt");
        string quelle = klasse is not null ? "Parameter KICAD_Apparat" : "";
        string[]? an = null;
        if (klasse is null)
        {
            var t = Text(e);
            var treffer = apparate.FirstOrDefault(a => a.Muster.Any(t.Contains));
            if (treffer is null) return null;
            klasse = treffer.Klasse; art ??= treffer.SanitaerArt; an = treffer.Anschluesse;
            quelle = $"Tabelle «{treffer.Muster.First(t.Contains)}»" + (treffer.Annahme is null ? "" : " (Annahme)");
        }
        else if (art is not null) quelle += ", KICAD_SanitaerArt";
        if (art is null && klasse == "Bodenablauf" && bodenablauf.FirstOrDefault(b => dnAnschluss <= b.BisDn + 0.5) is { Art: { } ba })
        { art = ba; quelle += $", Bodenablauf nach Anschluss {Math.Round(dnAnschluss)} mm"; }
        bool eigene = an is not null;
        an ??= KlassenAnschluesse.GetValueOrDefault(klasse) ?? ["kw", "ww", "sw"];
        return new ApparatWahl(klasse, art, an, quelle, eigene);
    }

    /// <summary>Produktlinie zu einem Rohrtyp/-segment: Name und Quelle (Parameter, Tabelle oder «Revit: Segment»).</summary>
    public (string Name, string Quelle) Produktlinie(Element rohrtyp, string segment)
    {
        if (Param(rohrtyp, "KICAD_Produktlinie") is { } p) return (p, "Parameter KICAD_Produktlinie");
        var t = (rohrtyp.Name + " " + segment).ToLowerInvariant();
        foreach (var (m, name) in rohre)
            if (m.FirstOrDefault(t.Contains) is { } w) return (name, $"Tabelle «{w}»");
        return ($"Revit: {segment}", "nicht zugeordnet (Name aus dem Revit-Segment)");
    }
}
