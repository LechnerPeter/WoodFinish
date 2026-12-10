using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using WoodFinish.Core;
using WoodFinish.CutPlanning;
using WoodFinish.Model;

namespace WoodFinish.UI;

/// <summary>
/// Scale drawing of one board with its pieces. Board X (length) runs left to right, board Y (width) top to bottom.
/// Click selects a part, dragging moves a piece (snapping to whole millimetres, board edges and other pieces).
/// </summary>
public partial class BoardDiagram : Control
{
    /// <summary>Tallest the drawing gets, in pixels.</summary>
    public const float MaxHeight = 420f;

    private const float SnapPixels = 8f;
    private const float DragStartPixels = 3f;
    private const float Eps = 0.01f;

    /// <summary>A piece was clicked (or null when empty board space was clicked). Raised after the app selection changed.</summary>
    public event Action<BoardLayout, Placement?>? PieceSelected;

    private static readonly Dictionary<string, (long Ticks, Texture2D? Texture)> PhotoCache = new();

    private BoardLayout? _board;
    private MaterialDef? _material;
    private Texture2D? _photo;
    private float _scale = 1f;

    private Placement? _drag;
    private Vector2 _pressPos;
    private Vector2 _grabMm;
    private float _startX;
    private float _startY;
    private bool _moved;

    public BoardDiagram()
    {
        MouseFilter = MouseFilterEnum.Stop;
        ClipContents = true;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
    }

    public override void _Ready()
    {
        Resized += UpdateHeight;
        UpdateHeight();
    }

    /// <summary>Shows this layout. The layout object is edited in place when the user drags pieces.</summary>
    public void SetBoard(BoardLayout board)
    {
        _board = board;
        _material = App.FindMaterial(board.MaterialId);
        _photo = null;
        if (board.Source == BoardSource.Stock && !string.IsNullOrEmpty(board.StockBoardId))
        {
            StockBoard? stock = App.Inventory.Boards.FirstOrDefault(s => s.Id == board.StockBoardId);
            if (stock != null) _photo = LoadPhoto(stock.PhotoPath);
        }
        UpdateHeight();
        QueueRedraw();
    }

    private static Texture2D? LoadPhoto(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        long ticks = File.GetLastWriteTimeUtc(path).Ticks;
        if (PhotoCache.TryGetValue(path, out var cached) && cached.Ticks == ticks) return cached.Texture;

        Texture2D? texture = null;
        try
        {
            Image? img = ImageUtil.LoadOriented(path);
            if (img != null)
            {
                ImageUtil.FitWithin(img, 2048);
                texture = ImageTexture.CreateFromImage(img);
            }
        }
        catch (Exception e)
        {
            GD.PushWarning($"Board photo '{path}' could not be loaded: {e.Message}");
        }
        PhotoCache[path] = (ticks, texture);
        return texture;
    }

    private float ScaleFor(float availableWidth)
    {
        if (_board == null || !(_board.Length > 0f) || !(_board.Width > 0f)) return 1f;
        float avail = availableWidth > 1f ? availableWidth : 800f;
        return Math.Min(avail / _board.Length, MaxHeight / _board.Width);
    }

    private void UpdateHeight()
    {
        if (_board == null) return;
        _scale = ScaleFor(Size.X);
        float h = Math.Max(24f, _board.Width * _scale);
        if (Math.Abs(CustomMinimumSize.Y - h) > 0.5f) CustomMinimumSize = new Vector2(0, h);
        QueueRedraw();
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        return !string.IsNullOrEmpty(hex) && Color.HtmlIsValid(hex) ? Color.FromHtml(hex) : fallback;
    }

    // ---- drawing ------------------------------------------------------------------------------

    private Rect2 ToScreen(float x, float y, float w, float h) => new(x * _scale, y * _scale, w * _scale, h * _scale);

    private Rect2 ToScreen(Placement p) => ToScreen(p.X, p.Y, p.SizeX, p.SizeY);

    public override void _Draw()
    {
        if (_board == null) return;
        BoardLayout board = _board;
        _scale = ScaleFor(Size.X);
        CutSettings cut = App.Project?.Cut ?? new CutSettings();
        float trim = Math.Max(0f, cut.EdgeTrim);
        float kerf = Math.Max(0f, cut.Kerf);

        Color baseColor = ParseColor(_material?.ColorHex, new Color(0.79f, 0.64f, 0.42f));
        Color light = baseColor.Lerp(Colors.White, 0.55f);
        Color frame = light.Darkened(0.2f);

        Rect2 boardRect = ToScreen(0, 0, board.Length, board.Width);
        float uw = Math.Max(0f, board.Length - 2 * trim);
        float uh = Math.Max(0f, board.Width - 2 * trim);
        Rect2 usable = ToScreen(trim, trim, uw, uh);

        if (_photo != null)
        {
            DrawTextureRect(_photo, boardRect, false);
            if (trim > 0f)
            {
                var shade = new Color(0, 0, 0, 0.35f);
                DrawRect(new Rect2(boardRect.Position, new Vector2(boardRect.Size.X, usable.Position.Y)), shade);
                DrawRect(new Rect2(boardRect.Position.X, usable.End.Y, boardRect.Size.X, boardRect.End.Y - usable.End.Y), shade);
                DrawRect(new Rect2(boardRect.Position.X, usable.Position.Y, usable.Position.X - boardRect.Position.X, usable.Size.Y), shade);
                DrawRect(new Rect2(usable.End.X, usable.Position.Y, boardRect.End.X - usable.End.X, usable.Size.Y), shade);
            }
        }
        else
        {
            DrawRect(boardRect, frame);
            DrawRect(usable, light);
        }
        DrawRect(boardRect, frame.Darkened(0.45f), false, 1.5f);

        HashSet<string> selected = App.SelectedPartIds.ToHashSet();
        foreach (Placement p in board.Placements)
        {
            if (p != _drag) DrawPiece(board, p, selected.Contains(p.PartId), trim, kerf, baseColor);
        }
        if (_drag != null) DrawPiece(board, _drag, selected.Contains(_drag.PartId), trim, kerf, baseColor);
    }

    private void DrawPiece(BoardLayout board, Placement p, bool selected, float trim, float kerf, Color boardColor)
    {
        Part? part = App.FindPart(p.PartId);
        MaterialDef? mat = App.FindMaterial(part?.MaterialId) ?? _material;
        Color fill = ParseColor(mat?.ColorHex, boardColor);
        Color grain = ParseColor(mat?.GrainColorHex, fill.Darkened(0.3f));

        bool bad = p.X < trim - Eps || p.Y < trim - Eps
            || p.X + p.SizeX > board.Length - trim + Eps || p.Y + p.SizeY > board.Width - trim + Eps;
        if (!bad)
        {
            foreach (Placement o in board.Placements)
            {
                if (o != p && CutPlanStats.TooClose(p, o, kerf)) { bad = true; break; }
            }
        }

        Rect2 r = ToScreen(p);
        if (bad) fill = fill.Lerp(Ui.Bad, 0.55f);
        fill.A = 0.92f;
        DrawRect(r, fill);

        // Grain lines run along the part's length: along X when not turned, along Y when turned.
        if (mat != null && mat.HasGrain && r.Size.X > 12f && r.Size.Y > 12f)
        {
            Color gc = new Color(grain.R, grain.G, grain.B, 0.35f);
            if (!p.Rotated)
            {
                for (float y = r.Position.Y + 5f; y < r.End.Y - 3f; y += 6f)
                    DrawLine(new Vector2(r.Position.X + 3f, y), new Vector2(r.End.X - 3f, y), gc, 1f);
            }
            else
            {
                for (float x = r.Position.X + 5f; x < r.End.X - 3f; x += 6f)
                    DrawLine(new Vector2(x, r.Position.Y + 3f), new Vector2(x, r.End.Y - 3f), gc, 1f);
            }
        }

        Color outline = bad ? Ui.Bad : fill.Darkened(0.6f);
        DrawRect(r, outline, false, bad ? 2.5f : 1.5f);
        if (selected) DrawRect(r.Grow(1.5f), new Color(0.25f, 0.65f, 1f), false, 3f);

        string name = part?.Name ?? App.PartName(p.PartId);
        string dims = Fmt.Dims(p.SizeX, p.SizeY);
        if (p.StripCount > 1) dims += $"  strip {p.Strip + 1}/{p.StripCount}";
        Color text = fill.Luminance > 0.5f ? new Color(0.1f, 0.08f, 0.06f) : new Color(0.97f, 0.95f, 0.92f);
        DrawPieceText(r, new[] { name, dims }, text);
    }

    /// <summary>Draws the name and size, or only one of them, or nothing: whatever fits in the rectangle.</summary>
    private void DrawPieceText(Rect2 r, string[] lines, Color color)
    {
        Font font = GetThemeDefaultFont();
        // Try both lines, then the name alone, then the size alone.
        string[][] attempts = { lines, new[] { lines[0] }, new[] { lines[1] } };
        foreach (string[] attempt in attempts)
        {
            for (int size = 13; size >= 8; size--)
            {
                float lh = font.GetHeight(size);
                float widest = 0f;
                foreach (string line in attempt)
                    widest = Math.Max(widest, font.GetStringSize(line, HorizontalAlignment.Left, -1, size).X);
                float totalH = lh * attempt.Length;
                if (widest > r.Size.X - 6f || totalH + 2f > r.Size.Y) continue;

                float top = r.Position.Y + (r.Size.Y - totalH) / 2f;
                for (int i = 0; i < attempt.Length; i++)
                {
                    float w = font.GetStringSize(attempt[i], HorizontalAlignment.Left, -1, size).X;
                    var pos = new Vector2(r.Position.X + (r.Size.X - w) / 2f, top + i * lh + font.GetAscent(size));
                    DrawString(font, pos, attempt[i], HorizontalAlignment.Left, -1, size, color);
                }
                return;
            }
        }
    }

    // ---- mouse --------------------------------------------------------------------------------

    private Vector2 ToMm(Vector2 screen) => screen / _scale;

    private Placement? HitTest(Vector2 screen)
    {
        if (_board == null) return null;
        for (int i = _board.Placements.Count - 1; i >= 0; i--)
        {
            if (ToScreen(_board.Placements[i]).HasPoint(screen)) return _board.Placements[i];
        }
        return null;
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_board == null) return;

        if (@event is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed) OnPress(mb);
            else OnRelease();
            AcceptEvent();
        }
        else if (@event is InputEventMouseMotion mm && _drag != null)
        {
            OnDrag(mm.Position);
            AcceptEvent();
        }
    }

    private void OnPress(InputEventMouseButton mb)
    {
        BoardLayout board = _board!;
        Placement? hit = HitTest(mb.Position);
        bool add = mb.CtrlPressed || mb.ShiftPressed;

        if (hit == null)
        {
            if (!add) App.SetSelection(Array.Empty<string>());
            PieceSelected?.Invoke(board, null);
            return;
        }

        if (add) App.SetSelection(App.SelectedPartIds.Concat(new[] { hit.PartId }).ToList());
        else App.SetSelection(new[] { hit.PartId });
        PieceSelected?.Invoke(board, hit);

        _drag = hit;
        _pressPos = mb.Position;
        _grabMm = ToMm(mb.Position) - new Vector2(hit.X, hit.Y);
        _startX = hit.X;
        _startY = hit.Y;
        _moved = false;
    }

    private void OnRelease()
    {
        Placement? piece = _drag;
        _drag = null;
        if (piece == null) return;

        bool changed = _moved && (Math.Abs(piece.X - _startX) > Eps || Math.Abs(piece.Y - _startY) > Eps);
        _moved = false;
        if (changed)
        {
            piece.Manual = true;
            App.NotifyCutPlanChanged();
        }
        else
        {
            piece.X = _startX;
            piece.Y = _startY;
            QueueRedraw();
        }
    }

    private void OnDrag(Vector2 mouse)
    {
        if (_drag == null || _board == null) return;
        if (!_moved && mouse.DistanceTo(_pressPos) < DragStartPixels) return;
        _moved = true;

        Placement p = _drag;
        Vector2 mm = ToMm(mouse) - _grabMm;
        float x = Math.Clamp(MathF.Round(mm.X), 0f, Math.Max(0f, _board.Length - p.SizeX));
        float y = Math.Clamp(MathF.Round(mm.Y), 0f, Math.Max(0f, _board.Width - p.SizeY));

        CutSettings cut = App.Project?.Cut ?? new CutSettings();
        float trim = Math.Max(0f, cut.EdgeTrim);
        float kerf = Math.Max(0f, cut.Kerf);
        float threshold = SnapPixels / _scale;

        var xs = new List<float> { trim, _board.Length - trim - p.SizeX };
        var ys = new List<float> { trim, _board.Width - trim - p.SizeY };
        foreach (Placement o in _board.Placements)
        {
            if (o == p) continue;
            xs.Add(o.X + o.SizeX + kerf);
            xs.Add(o.X - kerf - p.SizeX);
            xs.Add(o.X);
            xs.Add(o.X + o.SizeX - p.SizeX);
            ys.Add(o.Y + o.SizeY + kerf);
            ys.Add(o.Y - kerf - p.SizeY);
            ys.Add(o.Y);
            ys.Add(o.Y + o.SizeY - p.SizeY);
        }

        p.X = Snap(x, xs, threshold);
        p.Y = Snap(y, ys, threshold);
        QueueRedraw();
    }

    private static float Snap(float value, List<float> candidates, float threshold)
    {
        float best = value;
        float bestDistance = threshold;
        foreach (float c in candidates)
        {
            float d = Math.Abs(c - value);
            if (d <= bestDistance)
            {
                bestDistance = d;
                best = c;
            }
        }
        return best;
    }
}
