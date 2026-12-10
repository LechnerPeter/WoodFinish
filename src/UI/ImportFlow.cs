using System.IO;
using WoodFinish.Core;
using WoodFinish.Import;

namespace WoodFinish.UI;

/// <summary>
/// The "Import CAD model" conversation: pick a file, ask for the unit where the format does not
/// say, confirm replacing an existing model, import, report. Used by the Project menu and the Model tab.
/// </summary>
public static class ImportFlow
{
    public static void Start()
    {
        if (App.Project == null)
        {
            Dialogs.Info("No project open", "Create or open a project first (Project menu), then import the model into it.");
            return;
        }
        Dialogs.OpenFile("Import CAD model", ModelImporter.FileDialogFilters, OnFilePicked);
    }

    private static void OnFilePicked(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".stl" or ".obj")
        {
            // STL and OBJ are bare numbers without a unit, so the user has to say what they mean.
            // The order matches the LengthUnit enum.
            string[] units = { "Millimetres (usual for CAD exports)", "Centimetres", "Metres", "Inches" };
            Dialogs.Choose("Which unit?", $"{Path.GetFileName(path)} does not say which unit its sizes are in.", units,
                index => ConfirmAndImport(path, (LengthUnit)index));
        }
        else
        {
            ConfirmAndImport(path, null);
        }
    }

    private static void ConfirmAndImport(string path, LengthUnit? unit)
    {
        if (App.Project == null) return;
        if (App.Project.Parts.Count == 0)
        {
            Run(path, unit);
            return;
        }
        Dialogs.Confirm("Replace the model?",
            "This project already has a model. Importing replaces its parts.\n\n" +
            "Parts that have the same name in the new file keep their material, kind and notes. " +
            "The cut plan is cleared because sizes may have changed.",
            () => Run(path, unit), "Replace");
    }

    private static async void Run(string path, LengthUnit? unit)
    {
        ImportSummary? summary = null;
        bool ok = await App.RunBusyAsync($"Importing {Path.GetFileName(path)}…", "The model could not be imported", async () =>
        {
            var options = new ImportOptions { Unit = unit, FreeCadPath = App.Settings.FreeCadPath };
            summary = await ProjectOps.ImportModelAsync(path, options);
        });
        if (!ok || summary == null) return;

        string kept = summary.KeptAssignments > 0 ? $", {summary.KeptAssignments} kept their settings" : "";
        App.Status($"Imported {summary.PartCount} parts from {summary.Format}{kept}.");
        if (summary.Warnings.Count > 0)
            Dialogs.Info("Imported, with notes", string.Join("\n", summary.Warnings));
    }
}
