using System.Text.Json.Nodes;
using static Hlks.Kern.Tests.ArchitekturHilfe;

namespace Hlks.Kern.Tests;

/// <summary>kataloge/revit_zuordnung.json (Revit-Erweiterung, src/Hlks.Revit): jede Sanitärart und jede Klasse der Tabelle gibt es im Katalog,
/// die Anschlüsse sind kw/ww/sw. Das Add-in prüft dasselbe erst in Revit; hier fällt ein Tippfehler schon beim Testlauf auf.</summary>
public class RevitZuordnungKatalogTests
{
    [Fact]
    public void Sanitaerarten_Klassen_und_Anschluesse_gibt_es_im_Katalog()
    {
        var j = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Kat.Ordner, "revit_zuordnung.json")))!;
        var arten = Kat.Sanitaer!.Arten.Select(a => a.Schluessel).ToHashSet();
        foreach (var a in j["apparate"]!.AsArray().OfType<JsonObject>())
        {
            Assert.True(Kat.Klassen.TryGetValue((string)a["klasse"]!, out var kd) && kd.IstArt("Apparat"), $"Klasse {a["klasse"]} ist kein Apparat");
            if ((string?)a["sanitaerArt"] is { } s) Assert.Contains(s, arten);
            foreach (var an in a["anschluesse"]?.AsArray() ?? []) Assert.Contains((string)an!, new[] { "kw", "ww", "sw" });
        }
        foreach (var b in j["bodenablaufNachDn"]!.AsArray()) Assert.Contains((string)b!["sanitaerArt"]!, arten);
    }
}
