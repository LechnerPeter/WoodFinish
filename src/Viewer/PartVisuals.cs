using System;
using System.Collections.Generic;
using Godot;
using WoodFinish.Core;
using WoodFinish.Geometry;
using WoodFinish.Model;

namespace WoodFinish.Viewer;

/// <summary>
/// Turns the project state into what the viewport draws.
/// </summary>
public static class PartVisuals
{
    /// <summary>
    /// One <see cref="PartVisual"/> per part of the project, in the project's part order.
    /// Look: the part's material when it has one, else <see cref="WoodLook.Unassigned"/> with the part's import colour.
    /// Dimmed for parts of kind Ignored.
    /// Board data: from the first placement of the part in the project's cut plan (strip 0): BoardOffset = (X, Y),
    /// BoardRotated = Rotated, BoardSeed from a stable hash of the board id. Without a placement:
    /// offset zero and a seed from a stable hash of the part id. Use WoodFinish.Core.Ids.StableHash.
    /// </summary>
    public static List<PartVisual> Build(Project project, IReadOnlyList<MaterialDef> materials, Func<Part, MeshData> meshOf)
    {
        var matById = new Dictionary<string, MaterialDef>();
        foreach (MaterialDef m in materials)
        {
            if (!string.IsNullOrEmpty(m.Id)) matById[m.Id] = m;
        }

        var placements = new Dictionary<string, (BoardLayout Board, Placement Placement)>();
        if (project.CutPlan != null)
        {
            foreach (BoardLayout board in project.CutPlan.Boards)
            {
                foreach (Placement p in board.Placements)
                {
                    if (p.Strip == 0 && !placements.ContainsKey(p.PartId))
                        placements[p.PartId] = (board, p);
                }
            }
        }

        var result = new List<PartVisual>(project.Parts.Count);
        foreach (Part part in project.Parts)
        {
            var pv = new PartVisual
            {
                PartId = part.Id,
                Mesh = meshOf(part),
                Center = part.CenterV,
                AxisLength = part.AxisLengthV,
                AxisWidth = part.AxisWidthV,
                AxisThickness = part.AxisThicknessV,
                Length = part.Length,
                Width = part.Width,
                Thickness = part.Thickness,
                Dimmed = part.Kind == PartKind.Ignored,
            };

            if (part.MaterialId != null && matById.TryGetValue(part.MaterialId, out MaterialDef? mat))
                pv.Look = WoodLook.From(mat);
            else
                pv.Look = WoodLook.Unassigned(part.ImportColor);

            string seedKey = part.Id;
            if (placements.TryGetValue(part.Id, out var found))
            {
                pv.BoardOffset = new Vector2(found.Placement.X, found.Placement.Y);
                pv.BoardRotated = found.Placement.Rotated;
                seedKey = found.Board.Id;
            }
            pv.BoardSeed = (float)(Ids.StableHash(seedKey) / 4294967295.0 * 1000.0);

            result.Add(pv);
        }
        return result;
    }
}
