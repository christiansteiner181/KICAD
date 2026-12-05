// Machbarkeitsprobe Revit ↔ KICAD-Kern: das Sanitärnetz (Trinkwasser kalt/warm, Schmutzwasser) eines Revit-Modells als KICAD-Projekt.
// Abbildung: Rohr/Schlauch (MEPCurve) → Leitung (leitung_ziehen, Punkte in Fliessrichtung); Formstück und Armatur → Formteil «TStueck» mit je
// einem ungerichteten Anschluss pro Revit-Connector (c<Id>); Sanitärapparat → Apparateklasse des Katalogs nach Familien-/Typname
// (Anschlüsse kw/ww/sw nach PipeSystemType des Connectors); Wassererwärmer nach Name. Fliessrichtung je Netzteil per Breitensuche ab einer
// Wurzel: Kaltwasser ab dem offenen Rohrende mit der grössten Nennweite (dort ein Hausanschluss), Warmwasser ab dem Wassererwärmer,
// Schmutzwasser ab dem tiefsten offenen Rohrende (dort ein Kontrollschacht, Fluss zur Wurzel hin).
// ANNAHMEN der Probe (im Bericht genannt): Apparateart nur aus dem Namen; Ringe werden in Suchreihenfolge gerichtet; Armaturen als T-Stück;
// ein Geschoss «EG» für alles; Produktlinie (Serie) nicht zugeordnet, darum Trinkwasser ohne Belastungswerttabelle (nur ΣLU, QT, QD).

using System.Text.Json.Nodes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Hlks.Kern;
using Element = Autodesk.Revit.DB.Element;

namespace Hlks.Revit;

public sealed class RevitNetz
{
    const double Mm = 304.8;   // Revit rechnet intern in Fuss

    public Projekt Projekt { get; }
    /// <summary>Kennzeichen im KICAD-Projekt → Revit-Element (nur Leitungen und Apparate).</summary>
    public Dictionary<string, ElementId> Zuordnung { get; } = new(StringComparer.Ordinal);
    public JsonObject Statistik { get; } = [];
    public JsonArray Meldungen { get; } = [];

    readonly Document doc;
    readonly Dictionary<ElementId, Knoten> knoten = [];
    readonly Befehlsfolge folge = new();

    /// <summary>Alle Befehle der Übernahme als EIN Kern-Befehl in einer Arbeitskopie (Leistung 05.12.2026: einzeln kopierte der Kern je Befehl
    /// das ganze Modell und prüfte das Umfeld – bei rund 6000 Befehlen 200 s). Ein abgelehnter Teilbefehl bricht die Folge nicht ab; was er bis
    /// zum Fehler angelegt hat, bleibt (z. B. eine Leitung ohne die widersprüchliche Verbindung).</summary>
    sealed class Befehlsfolge : IBefehl
    {
        public const string Befehlsname = "revit_uebernahme";
        public string Name => Befehlsname;
        public string Beschreibung => "Übernahme eines Revit-Sanitärnetzes (Machbarkeitsprobe): führt die gesammelten Befehle in einem Paket aus.";
        public IReadOnlyList<ParameterDef> Parameter { get; } = [];
        public List<(string Befehl, JsonObject Parameter)> Befehle { get; } = [];
        public List<string> Fehler { get; } = [];

        public void Ausfuehren(Kontext k, JsonObject p)
        {
            foreach (var (name, par) in Befehle)
            {
                try { k.Projekt.Befehle.Hole(name).Ausfuehren(k, par); }
                catch (HlksFehler f) { Fehler.Add($"{name} abgelehnt: {f.Message} ({par["kennzeichen"] ?? par["von"]?.ToString()})"); }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException or KeyNotFoundException or System.Text.Json.JsonException)
                { Fehler.Add($"{name} abgelehnt: {ex.Message} ({par["kennzeichen"] ?? par["von"]?.ToString()})"); }
            }
        }
    }

    enum Art { Leitung, Formteil, Apparat, Wassererwaermer }

    sealed class Knoten
    {
        public required Element E;
        public required Art Art;
        public required string Kz;
        public string? Klasse;           // Apparat
        public string? Medium;           // Leitung, Formteil (aus dem Netz)
        public List<Connector> Conn = [];
        public int Reihe = -1;           // Reihenfolge der Breitensuche (Abstand zur Wurzel)
        public Connector? Anfang;        // Leitung: Connector am Anfang (Fliessrichtung)
    }

    static readonly (string Klasse, string[] Worte)[] ApparatNamen =
    [
        ("WC", ["wc", "toilet", "klosett", "water closet", "closet"]),
        ("Waschtisch", ["waschtisch", "lavabo", "lavatory", "washbasin", "wash basin", "handwasch", "vanity"]),
        ("Dusche", ["dusche", "shower"]),
        ("Badewanne", ["badewanne", "bathtub", "bath tub", "tub", "wanne"]),
        ("Waschmaschine", ["waschmaschine", "washing machine", "washer"]),
        ("Ausgussbecken", ["ausguss", "mop", "service sink", "utility sink"]),
        ("Spueltisch", ["spül", "spuel", "kitchen", "küche", "kueche", "sink"]),
        ("Bodenablauf", ["bodenablauf", "floor drain", "ablauf", "drain"]),
    ];
    static readonly string[] WassererwaermerNamen = ["warmwasser", "wassererwärmer", "wassererwaermer", "boiler", "water heater", "speicher"];
    /// <summary>Gebäudeanschluss in Revit (Netzende zum Versorger bzw. zur Kanalisation) – dort beginnt die Fliessrichtung.</summary>
    static readonly string[] AnschlussNamen = ["buildingconnection", "building connection", "hausanschluss", "gebäudeanschluss", "gebaeudeanschluss"];
    /// <summary>Anschlüsse der Katalogklassen (kataloge/klassen.json); ein Revit-Connector ohne passenden Anschluss wird nicht verbunden.</summary>
    static readonly Dictionary<string, string[]> Anschluesse = new()
    {
        ["WC"] = ["sw", "kw"], ["Waschtisch"] = ["sw", "kw", "ww"], ["Dusche"] = ["sw", "kw", "ww"], ["Badewanne"] = ["sw", "kw", "ww"],
        ["Spueltisch"] = ["sw", "kw", "ww"], ["Waschmaschine"] = ["sw", "kw"], ["Ausgussbecken"] = ["sw", "kw", "ww"], ["Bodenablauf"] = ["sw"],
        ["Wassererwaermer"] = ["kw", "ww"],
    };
    /// <summary>Connector im Netz (Rohr/Formteil), der an einem Gebäudeanschluss hängt.</summary>
    readonly List<Connector> gebaeudeanschluss = [];

    public RevitNetz(Document doc, Katalog katalog)
    {
        this.doc = doc;
        Projekt = Projekt.Anlegen(katalog, null, $"Revit: {doc.Title}", "Revit-Probe", Environment.MachineName, "import");
        Befehl("element_anlegen", new JsonObject { ["klasse"] = "Gebaeude", ["kennzeichen"] = "GEB" });
        Befehl("element_anlegen", new JsonObject
        {
            ["klasse"] = "Geschoss", ["kennzeichen"] = "EG", ["teilVon"] = "GEB", ["eigenschaften"] = new JsonObject { ["kote"] = 0, ["hoehe"] = 3000 },
        });
        Befehl("element_anlegen", new JsonObject { ["klasse"] = "Anlage", ["kennzeichen"] = "A-REVIT", ["name"] = $"Sanitär aus {doc.Title}" });
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        Sammeln();
        long sammeln = uhr.ElapsedMilliseconds;
        Uebertragen();
        long aufbau = uhr.ElapsedMilliseconds - sammeln;
        // Kern: alles in einem Befehl
        Projekt.Befehle.Hinzufuegen(folge);
        var r = Projekt.Ausfuehren(Befehlsfolge.Befehlsname, null);
        if (!r.Angenommen) Meldungen.Add($"Übernahme abgelehnt: {r.Fehler}");
        foreach (var f in folge.Fehler.Take(40)) Meldungen.Add(f);
        foreach (var kz in Zuordnung.Keys.Where(kz => Projekt.Modell.Finde(kz) is null).ToList()) Zuordnung.Remove(kz);
        Statistik["befehle"] = folge.Befehle.Count;
        Statistik["abgelehnt"] = folge.Fehler.Count;
        Statistik["zeiten_ms"] = new JsonObject { ["revitLesen"] = sammeln, ["netzRichten"] = aufbau, ["kern"] = uhr.ElapsedMilliseconds - sammeln - aufbau };
    }

    // ---------- Revit lesen ----------

    static string? Medium(MEPSystemClassification c) => c switch
    {
        MEPSystemClassification.DomesticColdWater => "KW",
        MEPSystemClassification.DomesticHotWater => "WW",
        MEPSystemClassification.Sanitary => "SW",
        _ => null,
    };

    static string? Medium(Connector c)
    {
        if (c.Domain != Domain.DomainPiping) return null;
        return c.PipeSystemType switch
        {
            PipeSystemType.DomesticColdWater => "KW",
            PipeSystemType.DomesticHotWater => "WW",
            PipeSystemType.Sanitary => "SW",
            _ => null,
        };
    }

    string? LeitungMedium(MEPCurve c) =>
        c.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM)?.AsElementId() is { } id && doc.GetElement(id) is PipingSystemType st ? Medium(st.SystemClassification) : null;

    static List<Connector> Connectoren(Element e)
    {
        ConnectorManager? cm = e switch { MEPCurve c => c.ConnectorManager, FamilyInstance f => f.MEPModel?.ConnectorManager, _ => null };
        var l = new List<Connector>();
        if (cm is null) return l;
        foreach (Connector c in cm.Connectors)
            if ((c.ConnectorType & ConnectorType.Physical) != 0 && c.Domain == Domain.DomainPiping) l.Add(c);
        return l;
    }

    /// <summary>Physisch verbundene Connectoren anderer Elemente (ohne System-Verweise).</summary>
    static IEnumerable<Connector> Gegenueber(Connector c)
    {
        if (!c.IsConnected) yield break;
        foreach (Connector r in c.AllRefs)
            if (r.Owner is not null && r.Owner.Id != c.Owner.Id && r.Owner is not MEPSystem && (r.ConnectorType & ConnectorType.Physical) != 0) yield return r;
    }

    static string Text(Element e)
    {
        var fam = e is FamilyInstance f ? f.Symbol?.FamilyName + " " + f.Symbol?.Name : "";
        return (fam + " " + e.Name).ToLowerInvariant();
    }

    static string? ApparatKlasse(Element e)
    {
        var t = Text(e);
        foreach (var (k, w) in ApparatNamen) if (w.Any(t.Contains)) return k;
        return null;
    }

    static bool Kategorie(Element e, BuiltInCategory k) => e.Category?.BuiltInCategory == k;

    void Sammeln()
    {
        var unbekannt = new Dictionary<string, int>(StringComparer.Ordinal);
        var offen = new Queue<Element>();
        foreach (var c in new FilteredElementCollector(doc).OfClass(typeof(MEPCurve)).Cast<MEPCurve>())
        {
            if (c is not (Pipe or FlexPipe) || LeitungMedium(c) is not { } m) continue;
            var k = new Knoten { E = c, Art = Art.Leitung, Kz = $"R-{c.Id.Value}", Medium = m, Conn = Connectoren(c) };
            knoten[c.Id] = k;
            offen.Enqueue(c);
        }
        // Vom Rohrnetz aus alle angeschlossenen Elemente aufnehmen
        while (offen.Count > 0)
        {
            var e = offen.Dequeue();
            foreach (var c in knoten[e.Id].Conn)
                foreach (var r in Gegenueber(c))
                {
                    var o = r.Owner;
                    if (knoten.ContainsKey(o.Id) || o is MEPCurve) continue;
                    Knoten? neu = null;
                    if (Kategorie(o, BuiltInCategory.OST_PipeFitting) || Kategorie(o, BuiltInCategory.OST_PipeAccessory))
                        neu = new Knoten { E = o, Art = Art.Formteil, Kz = $"F-{o.Id.Value}", Medium = knoten[e.Id].Medium, Conn = Connectoren(o) };
                    else if (Kategorie(o, BuiltInCategory.OST_PlumbingFixtures) && ApparatKlasse(o) is { } kl)
                        neu = new Knoten { E = o, Art = Art.Apparat, Kz = $"{kl}-{o.Id.Value}", Klasse = kl, Conn = Connectoren(o) };
                    else if (WassererwaermerNamen.Any(Text(o).Contains))
                        neu = new Knoten { E = o, Art = Art.Wassererwaermer, Kz = $"WE-{o.Id.Value}", Klasse = "Wassererwaermer", Conn = Connectoren(o) };
                    if (neu is null && AnschlussNamen.Any(Text(o).Contains)) { gebaeudeanschluss.Add(c); continue; }
                    if (neu is null)
                    {
                        var name = $"{o.Category?.Name}: {(o is FamilyInstance fi ? fi.Symbol?.FamilyName + " / " + fi.Symbol?.Name : o.Name)}";
                        unbekannt[name] = unbekannt.GetValueOrDefault(name) + 1;
                        continue;
                    }
                    knoten[o.Id] = neu;
                    if (neu.Art == Art.Formteil) offen.Enqueue(o);
                }
        }
        Statistik["leitungen"] = new JsonObject(knoten.Values.Where(k => k.Art == Art.Leitung).GroupBy(k => k.Medium!).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count())));
        Statistik["formteile"] = knoten.Values.Count(k => k.Art == Art.Formteil);
        Statistik["apparate"] = new JsonObject(knoten.Values.Where(k => k.Art == Art.Apparat).GroupBy(k => k.Klasse!).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count())));
        Statistik["wassererwaermer"] = knoten.Values.Count(k => k.Art == Art.Wassererwaermer);
        Statistik["nichtZugeordnet"] = new JsonObject(unbekannt.OrderByDescending(x => x.Value).Take(25).Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value)));
    }

    // ---------- Fliessrichtung ----------

    static bool Durchgang(Knoten k) => k.Art is Art.Leitung or Art.Formteil;

    static double Dn(Knoten k) { try { return k.E is MEPCurve c ? c.Diameter * Mm : 0; } catch (Autodesk.Revit.Exceptions.ApplicationException) { return 0; } }

    /// <summary>Netzteile je Medium (über Leitungen und Formteile zusammenhängend).</summary>
    List<List<Knoten>> Netzteile(string medium)
    {
        var teile = new List<List<Knoten>>();
        var gesehen = new HashSet<ElementId>();
        foreach (var start in knoten.Values.Where(k => Durchgang(k) && k.Medium == medium))
        {
            if (!gesehen.Add(start.E.Id)) continue;
            var teil = new List<Knoten>();
            var q = new Queue<Knoten>([start]);
            while (q.Count > 0)
            {
                var k = q.Dequeue(); teil.Add(k);
                foreach (var c in k.Conn)
                    foreach (var r in Gegenueber(c))
                        if (knoten.TryGetValue(r.Owner.Id, out var n) && Durchgang(n) && gesehen.Add(n.E.Id)) q.Enqueue(n);
            }
            teile.Add(teil);
        }
        return teile;
    }

    /// <summary>Breitensuche ab dem Wurzel-Connector: Reihe je Knoten, Anfang je Leitung (Trinkwasser: Seite zur Wurzel; Abwasser: Gegenseite).</summary>
    void Richten(Connector wurzel, bool zurWurzel)
    {
        var q = new Queue<(Knoten K, Connector Ein)>();
        var w = knoten[wurzel.Owner.Id];
        w.Reihe = 0; q.Enqueue((w, wurzel));
        while (q.Count > 0)
        {
            var (k, ein) = q.Dequeue();
            if (k.Art == Art.Leitung)
                k.Anfang = zurWurzel ? k.Conn.FirstOrDefault(c => c.Id != ein.Id) ?? ein : ein;
            if (!Durchgang(k)) continue;
            foreach (var c in k.Conn.Where(c => c.Id != ein.Id))
                foreach (var r in Gegenueber(c))
                    if (knoten.TryGetValue(r.Owner.Id, out var n) && n.Reihe < 0)
                    {
                        n.Reihe = k.Reihe + 1;
                        if (Durchgang(n)) q.Enqueue((n, r));
                    }
        }
    }

    static bool Offen(Connector c) => !Gegenueber(c).Any();

    // ---------- KICAD-Projekt aufbauen ----------

    /// <summary>Befehl für die Übernahme vormerken (ausgeführt am Ende als ein Paket); Ablehnungen meldet die Befehlsfolge.</summary>
    bool Befehl(string name, JsonObject par)
    {
        folge.Befehle.Add((name, par));
        return true;
    }

    static JsonArray Punkt(XYZ p) => new(Math.Round(p.X * Mm, 1), Math.Round(p.Y * Mm, 1), Math.Round(p.Z * Mm, 1));

    readonly Dictionary<(ElementId, int), string> anschluss = [];   // Revit-Connector → «KZ.anschluss»

    void Uebertragen()
    {
        var systemtyp = new Dictionary<string, string> { ["KW"] = "Trinkwasser kalt", ["WW"] = "Trinkwasser warm", ["SW"] = "Schmutzwasser" };
        var medien = knoten.Values.Where(k => k.Art == Art.Leitung).Select(k => k.Medium!).Distinct().ToList();
        foreach (var m in medien)
        {
            Befehl("element_anlegen", new JsonObject { ["klasse"] = "System", ["kennzeichen"] = m, ["teilVon"] = "A-REVIT", ["eigenschaften"] = new JsonObject { ["systemtyp"] = systemtyp[m] } });
            Befehl("element_anlegen", new JsonObject { ["klasse"] = "Strang", ["kennzeichen"] = m + "-1", ["teilVon"] = m });
        }

        // Apparate und Wassererwärmer
        foreach (var k in knoten.Values.Where(k => k.Art is Art.Apparat or Art.Wassererwaermer))
        {
            if (!Befehl("element_anlegen", new JsonObject { ["klasse"] = k.Klasse, ["kennzeichen"] = k.Kz, ["geschoss"] = "EG" })) continue;
            Zuordnung[k.Kz] = k.E.Id;
            foreach (var c in k.Conn)
                if (Medium(c) is { } m && Anschluesse[k.Klasse!].Contains(m.ToLowerInvariant())) anschluss[(k.E.Id, c.Id)] = $"{k.Kz}.{m.ToLowerInvariant()}";
        }

        // Wurzeln und Fliessrichtung je Netzteil
        var wurzeln = new JsonArray();
        int ha = 0, ks = 0;
        foreach (var m in medien)
            foreach (var teil in Netzteile(m))
            {
                var enden = teil.Where(k => k.Art == Art.Leitung).SelectMany(k => k.Conn.Where(Offen).Select(c => (K: k, C: c))).ToList();
                var ids = teil.Select(k => k.E.Id).ToHashSet();
                var amAnschluss = gebaeudeanschluss.Where(c => ids.Contains(c.Owner.Id)).OrderBy(c => c.Origin.Z).ToList();
                Connector? wurzel = null; string? anschlussWurzel = null;
                if (amAnschluss.Count > 0 && m != "WW")
                {
                    // Gebäudeanschluss aus Revit: Kaltwasser ab dort, Schmutzwasser dorthin (bei mehreren der tiefste)
                    wurzel = amAnschluss[0];
                    var kz = m == "SW" ? $"KS-{++ks}" : $"HA-{++ha}";
                    var neu = m == "SW" ? new JsonObject { ["klasse"] = "Kontrollschacht", ["kennzeichen"] = kz, ["system"] = "SW", ["geschoss"] = "EG" }
                                        : new JsonObject { ["klasse"] = "Hausanschluss", ["kennzeichen"] = kz, ["system"] = "KW", ["geschoss"] = "EG" };
                    if (Befehl("element_anlegen", neu)) anschlussWurzel = kz + (m == "SW" ? ".ein" : ".aus");
                }
                else if (m == "SW")
                {
                    if (enden.Count > 0)
                    {
                        wurzel = enden.OrderBy(x => x.C.Origin.Z).ThenByDescending(x => Dn(x.K)).First().C;
                        var kz = $"KS-{++ks}";
                        if (Befehl("element_anlegen", new JsonObject { ["klasse"] = "Kontrollschacht", ["kennzeichen"] = kz, ["system"] = "SW", ["geschoss"] = "EG" })) anschlussWurzel = kz + ".ein";
                    }
                }
                else if (m == "WW" && teil.SelectMany(k => k.Conn).SelectMany(Gegenueber).FirstOrDefault(r => knoten.TryGetValue(r.Owner.Id, out var n) && n.Art == Art.Wassererwaermer && Medium(r) == "WW") is { } we)
                {
                    // Wurzel: der Connector im Netz, der am Wassererwärmer hängt
                    wurzel = Gegenueber(we).First(c => teil.Any(k => k.E.Id == c.Owner.Id));
                }
                else if (enden.Count > 0)
                {
                    wurzel = enden.OrderByDescending(x => Math.Round(Dn(x.K))).ThenBy(x => x.C.Origin.Z).First().C;
                    if (m == "KW")
                    {
                        var kz = $"HA-{++ha}";
                        if (Befehl("element_anlegen", new JsonObject { ["klasse"] = "Hausanschluss", ["kennzeichen"] = kz, ["system"] = "KW", ["geschoss"] = "EG" })) anschlussWurzel = kz + ".aus";
                    }
                }
                if (wurzel is null) { wurzeln.Add($"{m}: Netzteil mit {teil.Count} Elementen ohne Wurzel (kein offenes Ende) – Richtung zufällig"); continue; }
                Richten(wurzel, zurWurzel: m == "SW");
                wurzelAnschluss[(wurzel.Owner.Id, wurzel.Id)] = anschlussWurzel;
                wurzeln.Add($"{m}: {teil.Count} Elemente, Wurzel an {knoten[wurzel.Owner.Id].Kz} (z = {Math.Round(wurzel.Origin.Z * Mm)} mm){(anschlussWurzel is null ? "" : " → " + anschlussWurzel.Split('.')[0])}");
            }
        Statistik["netzteile"] = wurzeln;

        // Formteile: je Connector ein ungerichteter Anschluss
        foreach (var k in knoten.Values.Where(k => k.Art == Art.Formteil))
        {
            var an = new JsonArray(k.Conn.Select(c => (JsonNode)new JsonObject { ["name"] = $"c{c.Id}", ["medium"] = "*", ["fluss"] = "beide" }).ToArray());
            if (!Befehl("element_anlegen", new JsonObject { ["klasse"] = "TStueck", ["kennzeichen"] = k.Kz, ["teilVon"] = k.Medium + "-1", ["geschoss"] = "EG", ["anschluesse"] = an })) continue;
            foreach (var c in k.Conn) anschluss[(k.E.Id, c.Id)] = $"{k.Kz}.c{c.Id}";
        }
        // Wurzel an einem Formteil (Gebäudeanschluss direkt am Formstück): Hausanschluss bzw. Kontrollschacht einzeln verbinden
        foreach (var ((owner, cid), w) in wurzelAnschluss)
            if (w is not null && knoten[owner].Art == Art.Formteil && anschluss.TryGetValue((owner, cid), out var f))
                Befehl("verbinden", w.EndsWith(".ein", StringComparison.Ordinal) ? new JsonObject { ["von"] = f, ["nach"] = w } : new JsonObject { ["von"] = w, ["nach"] = f });

        // Leitungen in Fliessrichtung, mit den Anschlüssen an Formteilen, Apparaten und Wurzeln
        int ungerichtet = 0, umgedreht = 0;
        var erledigt = new HashSet<(ElementId, int)>();
        foreach (var k in knoten.Values.Where(k => k.Art == Art.Leitung))
        {
            if (k.Conn.Count < 2) { Meldungen.Add($"{k.Kz}: weniger als zwei Enden – übersprungen"); continue; }
            if (k.Anfang is null) { ungerichtet++; k.Anfang = k.Conn[0]; }
            var a = k.Anfang; var b = k.Conn.First(c => c.Id != a.Id);
            // Ein Apparat gibt die Richtung vor: am Anfang darf nur ein «raus», am Ende nur ein «rein» hängen – sonst Rohr umdrehen
            // (betrifft Netzteile ohne Wurzel bzw. Ringe; 05.12.2026: 12 Ablehnungen «Fliessrichtung widerspricht sich»)
            if (ApparatRaus(a) == false || ApparatRaus(b) == true) { (a, b) = (b, a); umgedreht++; }
            var par = new JsonObject { ["kennzeichen"] = k.Kz, ["strang"] = k.Medium + "-1", ["geschoss"] = "EG", ["punkte"] = new JsonArray(Punkt(a.Origin), Punkt(b.Origin)) };
            if (Math.Round(Dn(k)) is > 0 and var dn) par["dn"] = dn;
            if (k.E.get_Parameter(BuiltInParameter.RBS_PIPE_SLOPE)?.AsDouble() is > 0 and var s) par["eigenschaften"] = new JsonObject { ["gefaelle"] = Math.Round(s * 100, 2) };
            if (Ziel(a) is { } von) { par["von"] = von; erledigt.Add((k.E.Id, a.Id)); }
            if (Ziel(b) is { } nach) { par["nach"] = nach; erledigt.Add((k.E.Id, b.Id)); }
            if (!Befehl("leitung_ziehen", par)) continue;
            Zuordnung[k.Kz] = k.E.Id;
            anschluss[(k.E.Id, a.Id)] = k.Kz + ".anfang";
            anschluss[(k.E.Id, b.Id)] = k.Kz + ".ende";
        }
        Statistik["leitungenOhneRichtung"] = ungerichtet;
        Statistik["leitungenUmgedreht"] = umgedreht;

        // Übrige Verbindungen (Formteil–Formteil, Formteil–Apparat, Rohr–Rohr): stromauf → stromab
        int verbunden = 0;
        var paare = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in knoten.Values)
            foreach (var c in k.Conn)
            {
                if (erledigt.Contains((k.E.Id, c.Id)) || !anschluss.TryGetValue((k.E.Id, c.Id), out var x)) continue;
                foreach (var r in Gegenueber(c))
                {
                    if (erledigt.Contains((r.Owner.Id, r.Id)) || !anschluss.TryGetValue((r.Owner.Id, r.Id), out var y)) continue;
                    if (!paare.Add(string.CompareOrdinal(x, y) < 0 ? x + "|" + y : y + "|" + x)) continue;
                    var n = knoten[r.Owner.Id];
                    // An Apparaten und Wassererwärmern gibt der Anschluss die Richtung vor; sonst Reihe der Breitensuche
                    // (Trinkwasser: kleinere Reihe = näher an der Wurzel = stromauf; Abwasser umgekehrt).
                    bool kZuerst = Raus(k, c) ?? (Raus(n, r) is bool nr ? !nr
                        : (k.Medium ?? n.Medium) == "SW" ? k.Reihe >= n.Reihe : k.Reihe <= n.Reihe);
                    if (Befehl("verbinden", new JsonObject { ["von"] = kZuerst ? x : y, ["nach"] = kZuerst ? y : x })) verbunden++;
                }
            }
        Statistik["verbindungenEinzeln"] = verbunden;
    }

    readonly Dictionary<(ElementId, int), string?> wurzelAnschluss = [];

    /// <summary>Richtung des Apparats bzw. Wassererwärmers am Leitungsende c (über den verbundenen Anschluss); null ohne Apparat.</summary>
    bool? ApparatRaus(Connector c)
    {
        foreach (var r in Gegenueber(c))
            if (knoten.TryGetValue(r.Owner.Id, out var n) && anschluss.ContainsKey((r.Owner.Id, r.Id)) && Raus(n, r) is bool b) return b;
        return null;
    }

    /// <summary>Fliesst am Anschluss eines Apparats bzw. Wassererwärmers Wasser hinaus (true) oder hinein (false); null bei Leitung/Formteil.</summary>
    static bool? Raus(Knoten k, Connector c) => k.Art switch
    {
        Art.Apparat => Medium(c) == "SW",
        Art.Wassererwaermer => Medium(c) == "WW",
        _ => null,
    };

    /// <summary>Ziel eines Leitungsendes: Anschluss des gegenüberliegenden Formteils/Apparats oder der Wurzel (Hausanschluss, Kontrollschacht).</summary>
    string? Ziel(Connector c)
    {
        if (wurzelAnschluss.TryGetValue((c.Owner.Id, c.Id), out var w) && w is not null) return w;
        foreach (var r in Gegenueber(c))
            if (r.Owner is not MEPCurve && anschluss.TryGetValue((r.Owner.Id, r.Id), out var a)) return a;
        return null;
    }
}
