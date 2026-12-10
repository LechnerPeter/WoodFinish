using System;
using System.Collections.Generic;
using Godot;
using WoodFinish.Core;

namespace WoodFinish.UI;

/// <summary>What a column shows and how it is edited.</summary>
public enum GridCol
{
    /// <summary>Text the user can edit in place.</summary>
    Text,

    /// <summary>A number the user edits as text; both "," and "." are accepted as decimal separator.</summary>
    Number,

    /// <summary>A check box.</summary>
    Check,

    /// <summary>A drop-down of the labels returned by <see cref="GridColumn{T}.Choices"/>.</summary>
    Choice,

    /// <summary>Text that cannot be edited.</summary>
    ReadOnly,
}

/// <summary>One column of a <see cref="DataGrid{T}"/>. Set the accessors that match <see cref="Kind"/>.</summary>
public sealed class GridColumn<T> where T : class
{
    public string Title = "";
    public GridCol Kind = GridCol.Text;

    /// <summary>Minimum width in pixels.</summary>
    public int Width = 100;

    /// <summary>True: the column takes up the remaining width.</summary>
    public bool Expand;

    /// <summary>Text shown in the cell. Used by Text, ReadOnly and Choice (the label of the current choice).</summary>
    public Func<T, string>? Text;

    /// <summary>Stores edited text (Text) or the label the user picked (Choice).</summary>
    public Action<T, string>? SetText;

    /// <summary>Value of a Number cell.</summary>
    public Func<T, double>? Number;

    public Action<T, double>? SetNumber;

    /// <summary>How a Number is displayed, e.g. v => Fmt.Num(v). Default: up to two decimals.</summary>
    public Func<double, string>? Format;

    public double Min = 0;
    public double Max = 1_000_000;

    public Func<T, bool>? Check;
    public Action<T, bool>? SetCheck;

    /// <summary>Labels offered by a Choice cell for this row. Labels must not contain commas.</summary>
    public Func<T, IReadOnlyList<string>>? Choices;

    /// <summary>Optional text colour of the cell for this row; null for the default colour.</summary>
    public Func<T, Color?>? TextColor;

    public string Tooltip = "";
}

/// <summary>
/// An editable table bound to a list of objects, built on Godot's Tree control.
/// A plain C# class (Godot node classes cannot be generic): add <see cref="Root"/> to the scene.
///
/// Typical use:
/// <code>
/// var grid = new DataGrid&lt;ToolItem&gt;(new[] {
///     new GridColumn&lt;ToolItem&gt; { Title = "Name", Expand = true, Text = t => t.Name, SetText = (t, v) => t.Name = v },
///     new GridColumn&lt;ToolItem&gt; { Title = "Category", Width = 140, Text = t => t.Category, SetText = (t, v) => t.Category = v },
/// });
/// grid.RowEdited += _ => App.NotifyInventoryChanged();
/// parent.AddChild(grid.Root);
/// grid.SetRows(App.Inventory.Tools);
/// </code>
/// </summary>
public sealed class DataGrid<T> where T : class
{
    private readonly IReadOnlyList<GridColumn<T>> _columns;
    private readonly bool _multi;
    private readonly MarginContainer _root;
    private readonly Tree _tree;
    private readonly Label _emptyLabel;
    private readonly List<T> _rows = new();
    private readonly List<TreeItem> _items = new();
    private string _emptyText = "";

    // True while code changes rows or selection, so Godot's selection signals are not reported as user actions.
    private bool _suppress;
    private bool _selectionPending;

    /// <summary>The control to add to the scene. Fills the available space.</summary>
    public Control Root => _root;

    /// <summary>The underlying Tree, for needs the grid does not cover.</summary>
    public Tree Tree => _tree;

    /// <summary>Text shown in place of rows while the grid is empty.</summary>
    public string EmptyText
    {
        get => _emptyText;
        set
        {
            _emptyText = value ?? "";
            UpdateEmptyLabel();
        }
    }

    /// <summary>The user changed which rows are selected (not raised by Select / SetRows).</summary>
    public event Action? SelectionChanged;

    /// <summary>The user edited a cell. The column's setter has already been applied to the row object.</summary>
    public event Action<T>? RowEdited;

    /// <summary>The user double-clicked a row or pressed Enter on it.</summary>
    public event Action<T>? RowActivated;

    public DataGrid(IReadOnlyList<GridColumn<T>> columns, bool multiSelect = false)
    {
        _columns = columns;
        _multi = multiSelect;

        _root = new MarginContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };

        _tree = new Tree
        {
            Columns = columns.Count,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = multiSelect ? Tree.SelectModeEnum.Multi : Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        for (int i = 0; i < columns.Count; i++)
        {
            GridColumn<T> c = columns[i];
            _tree.SetColumnTitle(i, c.Title);
            _tree.SetColumnCustomMinimumWidth(i, c.Width);
            _tree.SetColumnExpand(i, c.Expand);
            // Expanding columns share the spare width in proportion to their widths.
            if (c.Expand) _tree.SetColumnExpandRatio(i, Math.Max(1, c.Width));
            _tree.SetColumnClipContent(i, true);
        }
        _root.AddChild(_tree);

        _emptyLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        _emptyLabel.AddThemeColorOverride("font_color", Ui.Dim);
        _root.AddChild(_emptyLabel);

        _tree.ItemEdited += OnItemEdited;
        _tree.ItemActivated += OnItemActivated;
        if (multiSelect)
        {
            _tree.MultiSelected += (item, column, selected) => RaiseSelectionCoalesced();
        }
        else
        {
            _tree.ItemSelected += () =>
            {
                if (!_suppress) SelectionChanged?.Invoke();
            };
        }
        _tree.NothingSelected += RaiseSelectionCoalesced;

        // Tree.Clear() in SetRows creates the hidden root again; create it now so the tree is valid when empty.
        _tree.CreateItem();
    }

    /// <summary>The rows currently shown, in display order.</summary>
    public IReadOnlyList<T> Rows => _rows;

    /// <summary>T at tree item, or null.</summary>
    private T? RowOf(TreeItem? item)
    {
        if (item == null) return null;
        int index = item.GetMetadata(0).AsInt32();
        return index >= 0 && index < _rows.Count ? _rows[index] : null;
    }

    private void RaiseSelectionCoalesced()
    {
        if (_suppress || _selectionPending) return;
        _selectionPending = true;
        Callable.From(() =>
        {
            _selectionPending = false;
            SelectionChanged?.Invoke();
        }).CallDeferred();
    }

    private void UpdateEmptyLabel()
    {
        _emptyLabel.Text = _emptyText;
        _emptyLabel.Visible = _rows.Count == 0 && _emptyText.Length > 0;
    }

    private string FormatNumber(GridColumn<T> c, double value)
    {
        return c.Format != null ? c.Format(value) : Fmt.Num(value);
    }

    /// <summary>
    /// Shows these rows. Keeps the selection (by object reference) and the scroll position where possible.
    /// Does not raise SelectionChanged.
    /// </summary>
    public void SetRows(IEnumerable<T> rows)
    {
        var keep = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (T row in SelectedRows) keep.Add(row);

        VScrollBar? bar = FindVScrollBar();
        double scroll = bar?.Value ?? 0;

        _suppress = true;
        try
        {
            _tree.Clear();
            TreeItem root = _tree.CreateItem();
            _rows.Clear();
            _items.Clear();
            _rows.AddRange(rows);
            for (int i = 0; i < _rows.Count; i++)
            {
                TreeItem item = _tree.CreateItem(root);
                item.SetMetadata(0, i);
                FillItem(item, _rows[i]);
                _items.Add(item);
                if (keep.Contains(_rows[i])) SelectItem(item);
            }
        }
        finally
        {
            _suppress = false;
        }

        UpdateEmptyLabel();

        if (bar != null && scroll > 0)
        {
            // The scroll range is only updated after the tree has been laid out again.
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(bar)) bar.Value = scroll;
            }).CallDeferred();
        }
    }

    private VScrollBar? FindVScrollBar()
    {
        foreach (Node child in _tree.GetChildren(true))
        {
            if (child is VScrollBar bar) return bar;
        }
        return null;
    }

    private void SelectItem(TreeItem item)
    {
        if (_multi)
        {
            for (int c = 0; c < _columns.Count; c++) item.Select(c);
        }
        else
        {
            item.Select(0);
        }
    }

    /// <summary>Re-reads all cell texts from the row objects without rebuilding the rows.</summary>
    public void Refresh()
    {
        _suppress = true;
        try
        {
            for (int i = 0; i < _items.Count; i++) FillItem(_items[i], _rows[i]);
        }
        finally
        {
            _suppress = false;
        }
    }

    private void FillItem(TreeItem item, T row)
    {
        for (int col = 0; col < _columns.Count; col++)
        {
            GridColumn<T> c = _columns[col];
            switch (c.Kind)
            {
                case GridCol.Text:
                    item.SetCellMode(col, TreeItem.TreeCellMode.String);
                    item.SetText(col, c.Text?.Invoke(row) ?? "");
                    item.SetEditable(col, c.SetText != null);
                    break;

                case GridCol.Number:
                    item.SetCellMode(col, TreeItem.TreeCellMode.String);
                    if (c.Number != null) item.SetText(col, FormatNumber(c, c.Number(row)));
                    else item.SetText(col, c.Text?.Invoke(row) ?? "");
                    item.SetEditable(col, c.Number != null && c.SetNumber != null);
                    break;

                case GridCol.Check:
                    item.SetCellMode(col, TreeItem.TreeCellMode.Check);
                    item.SetText(col, "");
                    item.SetChecked(col, c.Check?.Invoke(row) ?? false);
                    item.SetEditable(col, c.Check != null && c.SetCheck != null);
                    break;

                case GridCol.Choice:
                    FillChoice(item, col, c, row);
                    break;

                default:
                    item.SetCellMode(col, TreeItem.TreeCellMode.String);
                    item.SetText(col, c.Text?.Invoke(row) ?? "");
                    item.SetEditable(col, false);
                    break;
            }

            Color? color = c.TextColor?.Invoke(row);
            if (color.HasValue) item.SetCustomColor(col, color.Value);
            else item.ClearCustomColor(col);

            if (c.Tooltip.Length > 0) item.SetTooltipText(col, c.Tooltip);
            // Hovering shows the whole text of a cell that is cut off.
            else if (c.Kind is GridCol.Text or GridCol.ReadOnly) item.SetTooltipText(col, item.GetText(col));
        }
    }

    private static void FillChoice(TreeItem item, int col, GridColumn<T> c, T row)
    {
        string current = c.Text?.Invoke(row) ?? "";
        if (c.SetText == null || c.Choices == null)
        {
            item.SetCellMode(col, TreeItem.TreeCellMode.String);
            item.SetText(col, current);
            item.SetEditable(col, false);
            return;
        }

        var labels = new List<string>(c.Choices(row));
        int index = labels.IndexOf(current);
        if (index < 0)
        {
            // The stored value is not on offer: keep it visible as the first option so nothing changes silently.
            labels.Insert(0, current);
            index = 0;
        }
        item.SetCellMode(col, TreeItem.TreeCellMode.Range);
        item.SetText(col, string.Join(",", labels));
        item.SetRange(col, index);
        item.SetEditable(col, true);
    }

    private void OnItemEdited()
    {
        TreeItem? item = _tree.GetEdited();
        int col = _tree.GetEditedColumn();
        T? row = RowOf(item);
        if (item == null || row == null || col < 0 || col >= _columns.Count) return;
        GridColumn<T> c = _columns[col];

        _suppress = true;
        try
        {
            switch (c.Kind)
            {
                case GridCol.Text:
                    if (c.SetText == null) return;
                    c.SetText(row, item.GetText(col));
                    break;

                case GridCol.Number:
                    if (c.SetNumber == null) return;
                    if (!Fmt.TryParse(item.GetText(col), out double value))
                    {
                        // Unreadable input: put the old value back and report nothing.
                        item.SetText(col, c.Number != null ? FormatNumber(c, c.Number(row)) : "");
                        return;
                    }
                    value = Math.Clamp(value, c.Min, c.Max);
                    c.SetNumber(row, value);
                    break;

                case GridCol.Check:
                    if (c.SetCheck == null) return;
                    c.SetCheck(row, item.IsChecked(col));
                    break;

                case GridCol.Choice:
                    if (c.SetText == null) return;
                    string[] labels = item.GetText(col).Split(',');
                    int picked = (int)item.GetRange(col);
                    if (picked < 0 || picked >= labels.Length) return;
                    c.SetText(row, labels[picked]);
                    break;

                default:
                    return;
            }

            // Show what the row object now holds (clamped numbers, changed choice lists).
            FillItem(item, row);
        }
        finally
        {
            _suppress = false;
        }

        RowEdited?.Invoke(row);
    }

    private void OnItemActivated()
    {
        T? row = RowOf(_tree.GetSelected());
        if (row != null) RowActivated?.Invoke(row);
    }

    /// <summary>First selected row, or null.</summary>
    public T? Selected => RowOf(_tree.GetNextSelected(null!));

    /// <summary>All selected rows in display order.</summary>
    public List<T> SelectedRows
    {
        get
        {
            var result = new List<T>();
            for (TreeItem? it = _tree.GetNextSelected(null!); it != null; it = _tree.GetNextSelected(it))
            {
                T? row = RowOf(it);
                if (row != null) result.Add(row);
            }
            return result;
        }
    }

    /// <summary>Selects exactly these rows and scrolls the first into view. Does not raise SelectionChanged.</summary>
    public void Select(IEnumerable<T> rows)
    {
        var wanted = new HashSet<T>(ReferenceEqualityComparer.Instance);
        foreach (T row in rows) wanted.Add(row);

        _suppress = true;
        try
        {
            _tree.DeselectAll();
            TreeItem? first = null;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!wanted.Contains(_rows[i])) continue;
                if (first != null && !_multi) break;
                SelectItem(_items[i]);
                first ??= _items[i];
            }
            if (first != null) _tree.ScrollToItem(first);
        }
        finally
        {
            _suppress = false;
        }
    }
}
