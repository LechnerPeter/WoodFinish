using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using WoodFinish.Core;
using WoodFinish.CutPlanning;
using WoodFinish.Import;
using WoodFinish.Model;
using WoodFinish.Website;

namespace WoodFinish.UI;

/// <summary>
/// Developer aid, off unless asked for on the command line:
/// <c>godot --path . -- --tour &lt;cad file&gt; &lt;output folder&gt;</c>
/// creates a project from the CAD file, gives the parts materials, plans the boards, saves one
/// screenshot per tab into the output folder and quits. It never talks to Claude and never pushes.
/// With <c>--site &lt;folder&gt;</c> added it also writes a sample page into that Hugo site and commits it
/// there: only ever point this at a throwaway copy of the website.
/// Set WOODFINISH_HOME to a scratch folder for the run so real settings and projects are not touched.
/// </summary>
public static class DevTour
{
    public static bool Requested(out string cadFile, out string outDir)
    {
        cadFile = "";
        outDir = "";
        string[] args = OS.GetCmdlineUserArgs();
        int at = Array.IndexOf(args, "--tour");
        if (at < 0 || at + 2 >= args.Length) return false;
        cadFile = Path.GetFullPath(args[at + 1]);
        outDir = Path.GetFullPath(args[at + 2]);
        return true;
    }

    public static async void Run(Control host, TabContainer tabs, string cadFile, string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            App.NewProject("Tour " + Path.GetFileNameWithoutExtension(cadFile));
            Project project = App.Project!;

            await ProjectOps.ImportModelAsync(cadFile, new ImportOptions
            {
                Unit = LengthUnit.Millimeter,
                FreeCadPath = App.Settings.FreeCadPath,
            });

            // The first material whose thickness matches, so every tab has something to show.
            foreach (Part part in project.Parts)
            {
                MaterialDef? match = App.Materials.FirstOrDefault(m => Math.Abs(m.Thickness - part.Thickness) < 0.5f);
                if (match != null) part.MaterialId = match.Id;
            }
            App.NotifyPartsChanged();

            project.CutPlan = CutOptimizer.Run(project.Parts, App.Materials, App.Inventory.Boards, project.Cut, project.Quantity);
            App.NotifyCutPlanChanged();

            project.Tasks.Add(new WorkTask
            {
                Id = Ids.New("t"),
                Title = "Cut the parts to size",
                Phase = "Milling",
                EstimatedMinutes = 90,
                Source = PlanSource.Manual,
            });
            App.NotifyPlanChanged();

            // The last part is selected so the inspector has content while most of the model keeps its plain look.
            if (project.Parts.Count > 0) App.SetSelection(new[] { project.Parts[^1].Id });

            for (int i = 0; i < tabs.GetTabCount(); i++)
            {
                tabs.CurrentTab = i;
                await Wait(host, 0.8);
                Image shot = host.GetViewport().GetTexture().GetImage();
                shot.SavePng(Path.Combine(outDir, $"{i + 1}-{AppPaths.SafeName(tabs.GetTabTitle(i))}.png"));

                // Pages inside a tab (Tasks / Shopping list / Tools, the workshop lists, the two languages).
                TabContainer? inner = FindTabs(tabs.GetTabControl(i));
                for (int j = 1; inner != null && j < inner.GetTabCount(); j++)
                {
                    inner.CurrentTab = j;
                    await Wait(host, 0.5);
                    host.GetViewport().GetTexture().GetImage().SavePng(
                        Path.Combine(outDir, $"{i + 1}.{j}-{AppPaths.SafeName(inner.GetTabTitle(j))}.png"));
                }
            }

            string[] args = OS.GetCmdlineUserArgs();
            int siteAt = Array.IndexOf(args, "--site");
            if (siteAt >= 0 && siteAt + 1 < args.Length)
            {
                tabs.CurrentTab = 1;   // the 3D view must be on screen to take its picture
                await Wait(host, 0.8);
                await WriteSamplePage(project, Path.GetFullPath(args[siteAt + 1]));
            }

            GD.Print($"TOUR OK: {project.Parts.Count} parts, {project.CutPlan.Boards.Count} boards, " +
                $"{project.CutPlan.UnplacedPartIds.Count} unplaced, {project.CutPlan.Warnings.Count} warnings");
        }
        catch (Exception e)
        {
            GD.PrintErr("TOUR FAILED: " + e);
        }

        host.GetTree().Quit();
    }

    private static async Task WriteSamplePage(Project project, string siteRepo)
    {
        string section = App.Settings.WebsiteSection;
        string slug = HugoSite.Slugify(project.Name);
        string? render = ProjectOps.SaveRender();
        var request = new PageWriteRequest
        {
            RepoPath = siteRepo,
            Section = section,
            Slug = slug,
            TitleEn = project.Name,
            TitleDe = project.Name + " (DE)",
            DateIso = Ids.Today(),
            Weight = HugoSite.NextWeight(siteRepo, section),
            BodyEn = "## Goals\n\nA sample page written by the developer tour.\n",
            BodyDe = "## Ziele\n\nEine Beispielseite der Entwickler-Tour.\n",
        };
        if (render != null)
        {
            string web = HugoSite.WebImagePath(slug, "render.png");
            request.Images.Add(new PageImage { SourcePath = render, FileName = "render.png" });
            request.HeroImageWebPath = web;
            request.BodyEn += $"\n<img src=\"{web}\" alt=\"3D view\" style=\"width: 100%; border-radius: 8px;\">\n";
        }

        PageWriteResult written = HugoSite.WritePage(request);
        GD.Print("SITE wrote: " + string.Join(", ", written.WrittenFiles));
        foreach (string warning in written.Warnings) GD.Print("SITE warning: " + warning);

        GitResult commit = await GitRunner.CommitPathsAsync(siteRepo, written.WrittenFiles, "Tour: sample page");
        GD.Print($"SITE commit ok={commit.Ok}: {commit.Text}");
    }

    private static TabContainer? FindTabs(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is TabContainer found) return found;
            TabContainer? deeper = FindTabs(child);
            if (deeper != null) return deeper;
        }
        return null;
    }

    private static async Task Wait(Node host, double seconds)
    {
        await host.ToSignal(host.GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }
}
