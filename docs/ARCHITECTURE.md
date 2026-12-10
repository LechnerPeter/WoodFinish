# WoodFinish: architecture and contributor rules

WoodFinish is a desktop workflow app for a hobby woodworker, built with **Godot 4.7.2 (.NET), C# 12, net8.0**.

Workflow the app supports, in order:

1. Import a CAD model exported from SolidCraft (3MF, STL, OBJ, glTF, STEP) and show it in 3D.
2. Turn every solid into a **part** with measured length, width and thickness.
3. Assign a **material** to each part; parts are drawn with a matching wood look.
4. **Plan parts on boards** (cut plan), using boards already in stock before buying new ones.
5. Let **Claude** write the task list, shopping list and tools list, taking the user's tool and material stock into account.
6. Tick tasks off, attach **photos** of the work.
7. Let Claude write a page about the build (English and German) and **publish it to the user's Hugo website repo**.

## Module map

| Folder | Namespace | What it is |
|---|---|---|
| `src/Geometry` | `WoodFinish.Geometry` | `MeshData`, `BoxFit`, `MeshAnalysis` (weld, split, box fit, ray cast), `MeshIO` |
| `src/Import` | `WoodFinish.Import` | File readers (3MF, STL, OBJ, glTF, STEP through FreeCAD) behind `ModelImporter` |
| `src/Model` | `WoodFinish.Model` | Plain data classes saved as JSON: project, parts, materials, inventory, cut plan, tasks, photos |
| `src/Core` | `WoodFinish.Core` | `App` (global state and events), stores, settings, paths, formatting helpers |
| `src/Viewer` | `WoodFinish.Viewer` | 3D viewport, orbit camera, wood look, picking |
| `src/CutPlanning` | `WoodFinish.CutPlanning` | Board layout optimizer and cut plan statistics |
| `src/AI` | `WoodFinish.AI` | Claude calls through the official Anthropic C# SDK |
| `src/Website` | `WoodFinish.Website` | Hugo page writer, image export, git |
| `src/UI` | `WoodFinish.UI` | Shared widgets (`Ui`, `Dialogs`, `DataGrid`, `ImageUtil`), `AppTheme`, the tabs of the main window, `DevTour` |
| `shaders` | | `wood.gdshader` |
| `scenes` | | `Main.tscn` only. All other UI is built in code. |

## Rules for every contributor (human or agent)

1. **Build before you hand over.** `dotnet build WoodFinish.csproj` must finish without errors, and the developer run (last section) must end with `TOUR OK`.
2. **Public members are contracts.** Tabs and modules are written against each other's public signatures (see "Cross-module contracts"). Change one only together with everything that uses it.
3. **Secrets:** never write an API key, token or password into any file in this repo, never log one, never put one in an exception message.
4. **Units:** all lengths in data are millimetres (`float`). Money is EUR (`double`).
5. **Language:** UI text and code comments are English.
6. **Culture:** this machine runs a German locale (decimal comma). Always pass `CultureInfo.InvariantCulture` when parsing or formatting numbers for files, JSON, shader values, prompts or command lines (`float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)`, `x.ToString("0.###", CultureInfo.InvariantCulture)`). For text shown in the UI use the `WoodFinish.Core.Fmt` helpers.
7. Comments explain what the code does or why. No change-log style comments.
8. Fail loudly and readably: throw an exception with a message a woodworker can act on, rather than returning silently wrong data.

## Geometry conventions

- `MeshData` is an indexed triangle mesh in **mm**, model space, **counter-clockwise winding seen from outside** (right-hand rule gives the outward normal), like STL and 3MF.
- **Godot draws clockwise triangles as front faces.** When building a Godot `ArrayMesh` from `MeshData`, swap two indices of every triangle. When reading triangles back out of a Godot mesh, swap again.
- CAD models are usually **Z-up**; Godot is **Y-up**. Importers do not rotate anything. The viewer rotates its model root according to `Project.UpAxis`.
- A part's box is described by `Center` and three orthonormal axes `AxisLength`, `AxisWidth`, `AxisThickness` (right-handed: `AxisLength × AxisWidth = AxisThickness`) with sizes `Length`, `Width`, `Thickness`. **`Length` is the dimension along the grain.**

## Godot 4.7 C# notes (things that commonly break)

**Classes**
- A class deriving from any Godot type (`Node`, `Control`, `Resource`, ...) must be `partial`, non-generic, top-level, one per file, and the file must be named after the class (`ModelTab.cs` holds `public partial class ModelTab`).
- Plain C# classes (not deriving from a Godot type) have no such limits; generic helpers must be plain classes.
- Build child nodes in `public override void _Ready()`. Do not touch the scene tree in constructors.

**Usings and name clashes**
- There are no implicit usings. Add `using System; using System.Collections.Generic; using System.Linq; using System.IO; using System.Threading.Tasks; using Godot;` as needed.
- Never import `System.Numerics` (clashes with Godot's `Vector2/3`, `Quaternion`, `Plane`).
- With both `System` and `Godot` imported these names are ambiguous, so qualify them: `System.Environment` / `Godot.Environment`, `System.Range` / `Godot.Range`, `System.Threading.Thread`, `System.Threading.Mutex`, `System.Threading.Semaphore`, `System.Threading.Timer` / `Godot.Timer`, `System.IO.FileAccess` / `Godot.FileAccess`, `System.Net.Http.HttpClient` / `Godot.HttpClient`, `System.ComponentModel.Container` / `Godot.Container`, `System.Collections.Generic.Dictionary` vs `Godot.Collections.Dictionary`, `System.Array` vs `Godot.Collections.Array`.
- `WoodFinish.Model.Material`-like names are avoided on purpose: our material class is `MaterialDef` because Godot has `Material`. Our task class is `WorkTask` because of `System.Threading.Tasks.Task`.

**Files**
- Use `System.IO` (`File`, `Directory`, `Path`) with absolute OS paths for all data. Do not use `user://` or Godot's `FileAccess` for data files. `res://` is only for loading the shader: `GD.Load<Shader>("res://shaders/wood.gdshader")`.
- JSON: `System.Text.Json` through `WoodFinish.Core.Json` (shared options: indented, camelCase, enums as strings).

**Math types**
- `Vector2`, `Vector3`, `Basis`, `Transform3D`, `Color`, `Rect2`, `Aabb` are float structs. Members are PascalCase: `v.X`, `v.Length()`, `v.Normalized()`, `a.Dot(b)`, `a.Cross(b)`.
- `new Color(r, g, b, a)` takes 0..1 floats; `new Color("#c8a16e")` parses HTML colours; `color.ToHtml(false)` gives `"c8a16e"`.

**Signals are C# events**
- `button.Pressed += OnPressed;`
- `checkBox.Toggled += (bool on) => ...;`
- `lineEdit.TextChanged += (string text) => ...;` and `lineEdit.TextSubmitted`
- `textEdit.TextChanged += () => ...;` (no argument; read `textEdit.Text`)
- `spinBox.ValueChanged += (double v) => ...;` (also `HSlider`)
- `optionButton.ItemSelected += (long index) => ...;`
- `tabContainer.TabChanged += (long tab) => ...;`
- `tree.ItemSelected += () => ...;` `tree.MultiSelected += (TreeItem item, long column, bool selected) => ...;` `tree.ItemEdited += () => ...;` `tree.ItemActivated += () => ...;` `tree.ButtonClicked += (TreeItem item, long column, long id, long mouseButton) => ...;`
- `itemList.ItemSelected += (long index) => ...;`
- `fileDialog.FileSelected += (string path) => ...;` `FilesSelected += (string[] paths) => ...;` `DirSelected += (string dir) => ...;`
- `acceptDialog.Confirmed += () => ...;` `acceptDialog.Canceled += () => ...;` `window.CloseRequested += () => ...;`

**Layout**
- Containers: `VBoxContainer`, `HBoxContainer`, `GridContainer { Columns = n }`, `MarginContainer`, `PanelContainer`, `ScrollContainer`, `HSplitContainer`, `VSplitContainer`, `TabContainer`, `HFlowContainer`.
- `control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;` `control.SizeFlagsVertical = Control.SizeFlags.ExpandFill;` `control.CustomMinimumSize = new Vector2(w, h);`
- Full-rect: `control.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);`
- Separation: `box.AddThemeConstantOverride("separation", 8);` Margins: `margin.AddThemeConstantOverride("margin_left", 8);` (also `margin_top`, `margin_right`, `margin_bottom`).
- A `TabContainer` uses each child's `Name` as the tab title.
- `Label { Text = "...", AutowrapMode = TextServer.AutowrapMode.WordSmart }` for wrapping text.

**Tree** (tables)
- `tree.Columns = n; tree.ColumnTitlesVisible = true; tree.SetColumnTitle(i, "Name"); tree.HideRoot = true; tree.SelectMode = Tree.SelectModeEnum.Row;` (or `Multi`)
- `TreeItem root = tree.CreateItem(); TreeItem it = tree.CreateItem(root); it.SetText(col, "x"); it.SetMetadata(0, "id"); string id = it.GetMetadata(0).AsString();`
- Editable cells: `it.SetEditable(col, true);` check boxes: `it.SetCellMode(col, TreeItem.TreeCellMode.Check); it.SetChecked(col, true); it.IsChecked(col)`; numbers: `it.SetCellMode(col, TreeItem.TreeCellMode.Range); it.SetRangeConfig(col, min, max, step); it.SetRange(col, value); it.GetRange(col)`.
- After an edit: `tree.GetEdited()` and `tree.GetEditedColumn()` inside the `ItemEdited` handler.
- Multi-select iteration: `for (var it = tree.GetNextSelected(null); it != null; it = tree.GetNextSelected(it))`.
- `tree.Clear()` removes all items.

**Images**
- Loading from disk: `Image img = Image.LoadFromFile(path);` (null on failure) then `ImageTexture.CreateFromImage(img)`.
- `img.GetWidth()`, `img.GetHeight()`, `img.Resize(w, h, Image.Interpolation.Lanczos)`, `img.SaveJpg(path, 0.85f)`, `img.SaveJpgToBuffer(0.85f)`, `img.SavePng(path)`.
- Godot ignores EXIF orientation. Always load photos through `WoodFinish.UI.ImageUtil.LoadOriented`.

**Input and drawing**
- `public override void _GuiInput(InputEvent @event)` on Controls. `if (@event is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)`, `mb.Position`, `mb.CtrlPressed`, `mb.ShiftPressed`, `MouseButton.WheelUp`, `MouseButton.WheelDown`. `if (@event is InputEventMouseMotion mm)`, `mm.Relative`, `mm.Position`, `(mm.ButtonMask & MouseButtonMask.Middle) != 0`. Call `AcceptEvent()` when handled.
- Custom drawing: `public override void _Draw()`, `DrawRect(new Rect2(x, y, w, h), color);` `DrawRect(rect, color, false, 1.5f);` `DrawLine(a, b, color, width);` `DrawString(GetThemeDefaultFont(), pos, text, HorizontalAlignment.Left, -1, fontSize, color);` then `QueueRedraw()` when data changes.

**3D**
- `SubViewportContainer { Stretch = true }` with a `SubViewport` child; put `Camera3D`, lights and meshes inside the `SubViewport`.
- `var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max); arrays[(int)Mesh.ArrayType.Vertex] = vertices; arrays[(int)Mesh.ArrayType.Normal] = normals; arrays[(int)Mesh.ArrayType.Index] = indices; var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);` where `vertices`/`normals` are `Vector3[]` and `indices` is `int[]`.
- `shaderMaterial.SetShaderParameter("name", value);`
- Picking: `camera.ProjectRayOrigin(screenPos)`, `camera.ProjectRayNormal(screenPos)`.

**Threads and async**
- Touch nodes and `App` state only on the main thread.
- `await` inside a method that started on the main thread resumes on the main thread (Godot installs a synchronization context). So `var r = await Task.Run(() => Heavy()); label.Text = r;` is correct.
- Never use `.ConfigureAwait(false)` in code that later touches nodes or `App`. Never block with `.Result` or `.Wait()`.
- `async void` is acceptable only for UI event handlers, and the body must be wrapped in `try/catch` that reports the error to the user.

**Logging**
- `GD.Print(...)`, `GD.PushWarning(...)`, `GD.PushError(...)`.

## Cross-module contracts

The public surface of each module is defined by its skeleton file(s); read those rather than guessing:

- Geometry: `src/Geometry/MeshData.cs`, `BoxFit.cs`, `MeshAnalysis.cs`, `MeshIO.cs`
- Import: `src/Import/ModelImporter.cs`
- Model: every file in `src/Model`
- Core: `src/Core/App.cs` and the other files in `src/Core`
- Viewer: `src/Viewer/ModelViewport.cs`, `PartVisual.cs`
- Cut planning: `src/CutPlanning/CutOptimizer.cs`, `CutPlanStats.cs`
- AI: `src/AI/ClaudeService.cs`
- Website: `src/Website/HugoSite.cs`, `GitRunner.cs`
- UI kit: `src/UI/Ui.cs`, `Dialogs.cs`, `DataGrid.cs`, `ImageUtil.cs`

## Building a tab

Each tab of the main window is one class in `src/UI`, created by `Main` with `new XTab()` and added to the `TabContainer`:

```csharp
public partial class XTab : MarginContainer   // file src/UI/XTab.cs
{
    public override void _Ready() { /* build controls, subscribe to App events, call Refresh() */ }
}
```

- **State lives in `WoodFinish.Core.App`** (read `src/Core/App.cs` in full): `App.Project` (null when no project is open), `App.Materials`, `App.Inventory`, `App.Settings`, `App.SelectedPartIds`. Tabs hold no copies of that data.
- **No project open:** show a short hint ("Create or open a project with the Project menu.") and hide or disable the rest. Never dereference `App.Project` without a null check. The Workshop and Settings tabs work without a project.
- **Changing data:** change the objects in `App.Project` / `App.Materials` / `App.Inventory` directly, then call the matching `App.Notify…()` method once. That marks the project for autosave (or saves the library file at once) and raises the event. Do not call `App.SaveProject()` after ordinary edits; autosave runs every 20 seconds and on quit.
- **Staying up to date:** subscribe in `_Ready` to the `App` events for the data you show plus `App.ProjectChanged`, and refresh from `App` in the handler. Tabs live as long as the app, so they do not unsubscribe. A control that can be freed while the app runs (a row widget, a dialog) must unsubscribe in `_ExitTree`.
- **Feedback loops:** setting a control from code can fire its change signal (`SpinBox.Value`, `CheckBox.ButtonPressed`, `HSlider.Value`). While refreshing, either use the silent setters (`range.SetValueNoSignal(v)`, `button.SetPressedNoSignal(b)`; `OptionButton.Selected = i` and `LineEdit.Text = s` emit nothing) or guard your handlers with a `_refreshing` flag. Also ignore the event you just raised yourself when a refresh would destroy the control the user is typing in.
- **Selection of parts** is shared by all tabs: `App.SetSelection(ids)`, `App.SelectedPartIds`, `App.SelectionChanged`.
- **Long work** (import, planning, Claude, publishing): `await App.RunBusyAsync("Planning boards…", "Planning failed", async () => { … });` from an `async void` event handler. It shows the busy label, reports exceptions in a dialog and returns false on failure. Put CPU-heavy work inside `await Task.Run(() => …)` and touch `App` and nodes only outside of it.
- **Widgets:** build controls with `WoodFinish.UI.Ui`, tables with `DataGrid<T>`, dialogs with `Dialogs`, photos with `PhotosPanel`, thumbnails with `Ui.Thumb`. Read those files for the exact signatures. Short messages go to `App.Status("…")`, failures to `App.ReportError(title, exception)`.
- **Text:** sizes are shown in mm through `Fmt` (`Fmt.Mm`, `Fmt.Dims`, `Fmt.Eur`, `Fmt.Duration`). Wording is plain and addressed to a woodworker, not a programmer.
- **Layout:** the window is about 1600 × 950 but resizable; use split containers and `ExpandFill` so the tab uses the space, and put long content in a scroll container.

## Developer run

`src/UI/DevTour.cs` drives the app once without a person: it creates a project from a CAD file, gives the parts
materials, plans the boards, saves one screenshot per tab (and per inner page) and quits. It prints `TOUR OK` or
`TOUR FAILED` with the exception. It never calls Claude and never pushes.

```
set WOODFINISH_HOME=C:\scratch\wf-home
Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --tour samples\bookshelf.obj C:\scratch\wf-shots
```

- `WOODFINISH_HOME` moves the settings file and the data folder into that folder (see `AppPaths`), so the run does not
  touch real settings or projects. Always set it for a developer run.
- Adding `--site <folder>` also writes a sample page into that Hugo site and commits it there (no push). Point it
  only at a throwaway copy of the website, never at the working clone.
- The window must be visible: shaders are not compiled and nothing is drawn with `--headless`.
- After changing `shaders/wood.gdshader` look at the Model screenshot; shader errors appear only at run time, in the
  console output.
