// Add-in-Einstieg der Machbarkeitsprobe: Register «KICAD» mit dem Knopf «Sanitär dimensionieren (Probe)» und ein unbeaufsichtigter Lauf für
// die Prüfung: Umgebungsvariable HK_REVIT_PROBE = Pfad einer .rvt-Datei → Revit öffnet sie beim ersten Leerlauf (ohne Arbeitsteilung, nur
// lesend), führt die Probe mit Schreiben aus, schliesst das Modell ohne Speichern und beendet Revit.

using System.Reflection;
using System.Text.Json.Nodes;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace Hlks.Revit;

public sealed class ProbeApp : IExternalApplication
{
    string? autolauf;

    public Result OnStartup(UIControlledApplication app)
    {
        try { app.CreateRibbonTab("KICAD"); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        var panel = app.CreateRibbonPanel("KICAD", "Kern (Probe)");
        panel.AddItem(new PushButtonData("KicadSanitaerProbe", "Sanitär\ndimensionieren", Assembly.GetExecutingAssembly().Location, typeof(ProbeBefehl).FullName)
        {
            ToolTip = "Machbarkeitsprobe: überträgt das Sanitärnetz (KW, WW, SW) in den KICAD-Kern, dimensioniert nach SN 592000 / SVGW W3 und schreibt das Ergebnis in den Kommentar der Rohre.",
        });

        autolauf = Environment.GetEnvironmentVariable("HK_REVIT_PROBE");
        if (autolauf is { Length: > 0 })
        {
            app.Idling += Leerlauf;
            app.DialogBoxShowing += Dialog;
        }
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;

    static readonly JsonArray dialoge = [];

    void Dialog(object? sender, DialogBoxShowingEventArgs e)
    {
        dialoge.Add(e.DialogId + (e is TaskDialogShowingEventArgs t ? ": " + t.Message : ""));
        e.OverrideResult(e is TaskDialogShowingEventArgs ? (int)TaskDialogResult.Close : 1);
    }

    void Leerlauf(object? sender, IdlingEventArgs e)
    {
        if (sender is not UIApplication ui || autolauf is null) return;
        ui.Idling -= Leerlauf;
        var pfad = autolauf; autolauf = null;
        JsonObject bericht;
        try
        {
            var mp = ModelPathUtils.ConvertUserVisiblePathToModelPath(pfad);
            var opt = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets, Audit = false };
            var doc = ui.Application.OpenDocumentFile(mp, opt);
            bericht = Probe.Ausfuehren(doc, schreiben: true);
            doc.Close(false);
        }
        catch (Exception ex)
        {
            bericht = new JsonObject { ["modell"] = pfad, ["fehler"] = ex.ToString() };
        }
        bericht["dialoge"] = dialoge.DeepClone();
        var ziel = Environment.GetEnvironmentVariable("HK_REVIT_PROBE_AUS") is { Length: > 0 } a ? a : Path.Combine(Probe.BerichtOrdner, "autolauf.json");
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        File.WriteAllText(ziel, bericht.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        ui.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit));
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class ProbeBefehl : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var doc = data.Application.ActiveUIDocument?.Document;
        if (doc is null) { message = "Kein Modell offen."; return Result.Failed; }
        var wahl = new TaskDialog("KICAD-Probe")
        {
            MainInstruction = "Sanitärnetz mit dem KICAD-Kern dimensionieren",
            MainContent = "Überträgt Trinkwasser kalt/warm und Schmutzwasser in ein KICAD-Projekt, rechnet nach SN 592000 bzw. SVGW W3 (Normtabellen im Büroordner) und schreibt das Ergebnis in den Kommentar der Rohre.",
            CommonButtons = TaskDialogCommonButtons.Cancel,
        };
        wahl.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Nur rechnen (Trockenlauf)", "Ergebnis im Bericht; das Modell bleibt unverändert.");
        wahl.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Rechnen und Kommentare schreiben", "Eine Transaktion, mit Rückgängig zurücknehmbar.");
        var r = wahl.Show();
        if (r is not (TaskDialogResult.CommandLink1 or TaskDialogResult.CommandLink2)) return Result.Cancelled;
        var b = Probe.Ausfuehren(doc, schreiben: r == TaskDialogResult.CommandLink2);
        var s = b["statistik"];
        var e = b["ergebnis"];
        TaskDialog.Show("KICAD-Probe", b["fehler"] is { } f ? "Fehler: " + f :
            $"Leitungen: {s?["leitungen"]?.ToJsonString()}\nApparate: {s?["apparate"]?.ToJsonString()}\nFormteile: {s?["formteile"]}\n" +
            $"Gerechnet: {e?["leitungenGerechnet"]}, mit Ergebnis: {e?["mitErgebnis"]}, gezeichnet zu klein: {e?["gezeichnetZuKlein"]}\n" +
            $"Rückschreiben: {b["rueckschreiben"]?["status"]} ({b["rueckschreiben"]?["geschrieben"]})\nZeit: {b["gesamt_ms"]} ms\n\nBericht: {b["datei"]}");
        return Result.Succeeded;
    }
}
