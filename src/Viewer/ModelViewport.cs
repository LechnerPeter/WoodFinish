using System;
using System.Collections.Generic;
using Godot;
using WoodFinish.Geometry;
using WoodFinish.Model;

namespace WoodFinish.Viewer;

public enum ViewPreset
{
    Iso,
    Front,
    Back,
    Left,
    Right,
    Top,
    Bottom,
}

/// <summary>
/// 3D view of the model: orbit camera, parts drawn with their wood look, picking, selection highlight,
/// exploded view. Add it to a container and give it size flags; it creates its own SubViewport,
/// camera, lights and environment in _Ready.
/// </summary>
public partial class ModelViewport : SubViewportContainer
{
    /// <summary>
    /// A click (press and release without dragging) on a part or on empty space.
    /// First argument: the part id, or null for empty space. Second: true when Ctrl or Shift was held
    /// (the caller then adds to or toggles the selection instead of replacing it).
    /// The viewport does not change the selection itself: the owner calls <see cref="SetSelection"/>.
    /// </summary>
    public event Action<string?, bool>? PartClicked;

    private const float ModelScale = 0.001f;
    private const float FovDegrees = 40f;
    private const float ExplodeFactor = 0.7f;

    private sealed class Entry
    {
        public PartVisual Visual = null!;
        public MeshInstance3D? Node;
        public ShaderMaterial Mat = null!;
        public Aabb Bounds;
        public Vector3 Offset;
        public MeshInstance3D? Overlay;
    }

    private SubViewport? _vp;
    private Node3D? _modelRoot;
    private Camera3D? _cam;
    private DirectionalLight3D? _key;
    private StandardMaterial3D? _overlayMat;
    private bool _ready;
    private bool _rendered;
    private int _processFrames;

    private List<PartVisual> _parts = new();
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, Entry> _byId = new();
    private HashSet<string> _selection = new();
    private UpAxis _up = UpAxis.Z;
    private float _explode;
    private bool _hadParts;

    private Vector3 _modelCenter;
    private Vector3 _boundsCenter;
    private float _boundsRadius = 1000f;

    // Camera state in world space (metres).
    private Vector3 _target = Vector3.Zero;
    private float _yaw = Mathf.DegToRad(35f);
    private float _pitch = Mathf.DegToRad(25f);
    private float _dist = 2f;
    private float _radiusM = 1f;

    private bool _pressing;
    private bool _dragging;
    private Vector2 _pressPos;

    public override void _Ready()
    {
        Stretch = true;

        _vp = new SubViewport
        {
            OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        AddChild(_vp);

        _modelRoot = new Node3D();
        _vp.AddChild(_modelRoot);

        _cam = new Camera3D { Fov = FovDegrees, Current = true };
        _vp.AddChild(_cam);

        _key = new DirectionalLight3D
        {
            LightEnergy = 1.0f,
            ShadowEnabled = true,
            ShadowBlur = 2f,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Orthogonal,
            RotationDegrees = new Vector3(-50f, 35f, 0f),
        };
        _vp.AddChild(_key);

        var fill = new DirectionalLight3D
        {
            LightEnergy = 0.35f,
            ShadowEnabled = false,
            RotationDegrees = new Vector3(-25f, -125f, 0f),
        };
        _vp.AddChild(fill);

        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.16f, 0.17f, 0.19f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.78f, 0.8f, 0.84f),
            AmbientLightEnergy = 0.55f,
        };
        _vp.AddChild(new WorldEnvironment { Environment = env });

        _overlayMat = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            NoDepthTest = true,
            AlbedoColor = new Color(1f, 0.62f, 0.1f),
            RenderPriority = 100,
        };

        _ready = true;
        SetProcess(true);
        ApplyUpAxis();
        RebuildParts();
        ApplyCamera();
    }

    public override void _Process(double delta)
    {
        if (_processFrames < 3) _processFrames++;
        if (_processFrames >= 2) _rendered = true;
    }

    /// <summary>
    /// Replaces everything that is drawn. Keeps the camera where it is, except the first time parts
    /// arrive (or when the previous set was empty): then the camera frames the whole model.
    /// Safe to call before the node is in the tree; the parts are then built in _Ready.
    /// </summary>
    public void SetParts(IReadOnlyList<PartVisual> parts)
    {
        _parts = new List<PartVisual>(parts);
        if (_ready) RebuildParts();
    }

    /// <summary>Highlights these parts and shows their box outline with an arrow along the grain.</summary>
    public void SetSelection(IReadOnlyCollection<string> partIds)
    {
        _selection = new HashSet<string>(partIds);
        if (_ready) ApplySelection();
    }

    /// <summary>Which model axis is drawn pointing up.</summary>
    public void SetUpAxis(UpAxis up)
    {
        if (up == _up && _ready) return;
        _up = up;
        if (!_ready) return;
        ApplyUpAxis();
        FrameAll();
    }

    /// <summary>0 = assembled, 1 = fully exploded (parts pushed away from the model centre).</summary>
    public void SetExplode(float amount)
    {
        _explode = Mathf.Clamp(amount, 0f, 1f);
        if (_ready) ApplyExplode();
    }

    /// <summary>Moves the camera so the whole model is visible.</summary>
    public void FrameAll()
    {
        if (!_ready) return;
        Frame();
    }

    /// <summary>Looks at the model from a standard direction and frames it.</summary>
    public void SetView(ViewPreset preset)
    {
        switch (preset)
        {
            case ViewPreset.Iso: _yaw = Mathf.DegToRad(35f); _pitch = Mathf.DegToRad(25f); break;
            case ViewPreset.Front: _yaw = 0f; _pitch = 0f; break;
            case ViewPreset.Back: _yaw = Mathf.Pi; _pitch = 0f; break;
            case ViewPreset.Left: _yaw = -Mathf.Pi / 2f; _pitch = 0f; break;
            case ViewPreset.Right: _yaw = Mathf.Pi / 2f; _pitch = 0f; break;
            case ViewPreset.Top: _yaw = 0f; _pitch = Mathf.Pi / 2f; break;
            case ViewPreset.Bottom: _yaw = 0f; _pitch = -Mathf.Pi / 2f; break;
        }
        if (_ready) Frame();
    }

    /// <summary>
    /// Picture of what the viewport currently shows, for use as the render on the web page.
    /// Null when nothing has been drawn yet.
    /// </summary>
    public Image? Capture()
    {
        if (!_ready || _vp == null || !_rendered) return null;
        if (_vp.Size.X <= 0 || _vp.Size.Y <= 0) return null;

        // The picture goes on the web page, so it is drawn once without the selection highlight.
        var highlighted = new List<Entry>();
        foreach (Entry e in _entries)
        {
            if (_selection.Contains(e.Visual.PartId)) highlighted.Add(e);
        }
        foreach (Entry e in highlighted)
        {
            e.Mat.SetShaderParameter("selected", 0f);
            if (e.Overlay != null && GodotObject.IsInstanceValid(e.Overlay)) e.Overlay.Visible = false;
        }
        if (highlighted.Count > 0) RenderingServer.ForceDraw(false);

        Image? img = _vp.GetTexture()?.GetImage();

        foreach (Entry e in highlighted)
        {
            e.Mat.SetShaderParameter("selected", 1f);
            if (e.Overlay != null && GodotObject.IsInstanceValid(e.Overlay)) e.Overlay.Visible = true;
        }
        if (highlighted.Count > 0) Redraw();

        if (img == null || img.IsEmpty()) return null;
        return img;
    }

    // ---------------------------------------------------------------- scene building

    private void ApplyUpAxis()
    {
        if (_modelRoot == null) return;
        Basis rot = _up == UpAxis.Z ? new Basis(Vector3.Right, -Mathf.Pi / 2f) : Basis.Identity;
        _modelRoot.Transform = new Transform3D(rot.Scaled(new Vector3(ModelScale, ModelScale, ModelScale)), Vector3.Zero);
        Redraw();
    }

    private void RebuildParts()
    {
        if (_modelRoot == null) return;

        foreach (Entry e in _entries)
        {
            if (e.Node != null && GodotObject.IsInstanceValid(e.Node)) e.Node.QueueFree();
        }
        _entries.Clear();
        _byId.Clear();

        bool hasBounds = false;
        Vector3 min = Vector3.Zero, max = Vector3.Zero;
        foreach (PartVisual pv in _parts)
        {
            var entry = new Entry { Visual = pv };
            ArrayMesh? mesh = MeshBuilder.Build(pv.Mesh);
            entry.Mat = WoodMaterials.Create(pv);
            if (mesh != null)
            {
                entry.Node = new MeshInstance3D { Mesh = mesh, MaterialOverride = entry.Mat };
                _modelRoot.AddChild(entry.Node);
                entry.Bounds = pv.Mesh.Bounds();
                Vector3 bmin = entry.Bounds.Position, bmax = entry.Bounds.End;
                if (!hasBounds) { min = bmin; max = bmax; hasBounds = true; }
                else
                {
                    min = new Vector3(Mathf.Min(min.X, bmin.X), Mathf.Min(min.Y, bmin.Y), Mathf.Min(min.Z, bmin.Z));
                    max = new Vector3(Mathf.Max(max.X, bmax.X), Mathf.Max(max.Y, bmax.Y), Mathf.Max(max.Z, bmax.Z));
                }
            }
            _entries.Add(entry);
            if (!string.IsNullOrEmpty(pv.PartId)) _byId[pv.PartId] = entry;
        }

        _modelCenter = hasBounds ? (min + max) * 0.5f : Vector3.Zero;
        ApplyExplode(false);
        ApplySelection();

        bool nowHas = hasBounds;
        if (nowHas && !_hadParts) Frame();
        else if (nowHas) UpdateBoundsAndClip();
        _hadParts = nowHas;
        Redraw();
    }

    private void ApplyExplode(bool redraw = true)
    {
        foreach (Entry e in _entries)
        {
            e.Offset = (e.Visual.Center - _modelCenter) * _explode * ExplodeFactor;
            if (e.Node != null) e.Node.Position = e.Offset;
        }
        if (redraw) Redraw();
    }

    private void ApplySelection()
    {
        foreach (Entry e in _entries)
        {
            bool sel = _selection.Contains(e.Visual.PartId);
            e.Mat.SetShaderParameter("selected", sel ? 1f : 0f);
            if (e.Overlay != null)
            {
                if (GodotObject.IsInstanceValid(e.Overlay)) e.Overlay.QueueFree();
                e.Overlay = null;
            }
            if (sel && e.Node != null && _overlayMat != null)
            {
                e.Overlay = BuildOverlay(e.Visual, _overlayMat);
                e.Node.AddChild(e.Overlay);
            }
        }
        Redraw();
    }

    private static MeshInstance3D BuildOverlay(PartVisual pv, Material mat)
    {
        var pts = new List<Vector3>();
        Vector3 c = pv.Center;
        Vector3 hl = pv.AxisLength * (pv.Length * 0.5f);
        Vector3 hw = pv.AxisWidth * (pv.Width * 0.5f);
        Vector3 ht = pv.AxisThickness * (pv.Thickness * 0.5f);

        Vector3 Corner(int sl, int sw, int st) => c + hl * sl + hw * sw + ht * st;
        for (int a = -1; a <= 1; a += 2)
        {
            for (int b = -1; b <= 1; b += 2)
            {
                pts.Add(Corner(-1, a, b)); pts.Add(Corner(1, a, b));
                pts.Add(Corner(a, -1, b)); pts.Add(Corner(a, 1, b));
                pts.Add(Corner(a, b, -1)); pts.Add(Corner(a, b, 1));
            }
        }

        // Arrow along the grain, a little longer than the part.
        float head = Mathf.Max(8f, Mathf.Min(pv.Length * 0.08f, Mathf.Max(pv.Width, pv.Thickness) * 0.8f));
        Vector3 tail = c - hl * 1.0f;
        Vector3 tip = c + hl * 1.0f + pv.AxisLength * head;
        pts.Add(tail); pts.Add(tip);
        Vector3 back = tip - pv.AxisLength * head;
        float spread = head * 0.45f;
        pts.Add(tip); pts.Add(back + pv.AxisWidth * spread);
        pts.Add(tip); pts.Add(back - pv.AxisWidth * spread);
        pts.Add(tip); pts.Add(back + pv.AxisThickness * spread);
        pts.Add(tip); pts.Add(back - pv.AxisThickness * spread);

        return new MeshInstance3D
        {
            Mesh = MeshBuilder.BuildLines(pts),
            MaterialOverride = mat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    // ---------------------------------------------------------------- camera

    private void UpdateBounds()
    {
        bool has = false;
        Vector3 min = Vector3.Zero, max = Vector3.Zero;
        foreach (Entry e in _entries)
        {
            if (e.Node == null) continue;
            Vector3 bmin = e.Bounds.Position + e.Offset, bmax = e.Bounds.End + e.Offset;
            if (!has) { min = bmin; max = bmax; has = true; }
            else
            {
                min = new Vector3(Mathf.Min(min.X, bmin.X), Mathf.Min(min.Y, bmin.Y), Mathf.Min(min.Z, bmin.Z));
                max = new Vector3(Mathf.Max(max.X, bmax.X), Mathf.Max(max.Y, bmax.Y), Mathf.Max(max.Z, bmax.Z));
            }
        }
        if (!has) return;
        _boundsCenter = (min + max) * 0.5f;
        _boundsRadius = Mathf.Max((max - min).Length() * 0.5f, 1f);
        _radiusM = _boundsRadius * ModelScale;
    }

    private void UpdateBoundsAndClip()
    {
        UpdateBounds();
        ApplyCamera();
    }

    private void Frame()
    {
        if (_modelRoot == null || _cam == null) return;
        UpdateBounds();
        _target = _modelRoot.Transform * _boundsCenter;

        float vHalf = Mathf.DegToRad(FovDegrees) * 0.5f;
        float aspect = 1f;
        if (_vp != null && _vp.Size.Y > 0) aspect = (float)_vp.Size.X / _vp.Size.Y;
        float hHalf = Mathf.Atan(Mathf.Tan(vHalf) * Mathf.Max(aspect, 0.1f));
        float half = Mathf.Min(vHalf, hHalf);
        _dist = _radiusM / Mathf.Sin(half) * 1.1f;
        ApplyCamera();
    }

    private void ApplyCamera()
    {
        if (_cam == null) return;
        _dist = Mathf.Clamp(_dist, _radiusM * 0.05f, _radiusM * 40f);
        Basis b = Basis.FromEuler(new Vector3(-_pitch, _yaw, 0f));
        _cam.Transform = new Transform3D(b, _target + b * new Vector3(0f, 0f, _dist));
        _cam.Near = Mathf.Max(0.0005f, _radiusM * 0.01f);
        _cam.Far = Mathf.Max(10f, _radiusM * 200f + _dist * 2f);
        if (_key != null) _key.DirectionalShadowMaxDistance = Mathf.Max(0.5f, _dist + _radiusM * 1.5f);
        Redraw();
    }

    private void Redraw()
    {
        QueueRedraw();
        if (_vp != null) _vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
    }

    // ---------------------------------------------------------------- input

    public override void _GuiInput(InputEvent @event)
    {
        if (!_ready) return;

        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed)
                {
                    if (mb.DoubleClick)
                    {
                        _pressing = false;
                        _dragging = false;
                        FrameAll();
                    }
                    else
                    {
                        _pressing = true;
                        _dragging = false;
                        _pressPos = mb.Position;
                    }
                }
                else if (_pressing)
                {
                    _pressing = false;
                    if (!_dragging && (mb.Position - _pressPos).Length() < 5f)
                        HandleClick(mb.Position, mb.CtrlPressed || mb.ShiftPressed);
                    _dragging = false;
                }
                AcceptEvent();
            }
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelUp)
            {
                _dist *= 0.88f;
                ApplyCamera();
                AcceptEvent();
            }
            else if (mb.Pressed && mb.ButtonIndex == MouseButton.WheelDown)
            {
                _dist /= 0.88f;
                ApplyCamera();
                AcceptEvent();
            }
        }
        else if (@event is InputEventMouseMotion mm)
        {
            if ((mm.ButtonMask & MouseButtonMask.Left) != 0 && _pressing)
            {
                if (!_dragging)
                {
                    if ((mm.Position - _pressPos).Length() >= 5f) _dragging = true;
                }
                else
                {
                    _yaw -= mm.Relative.X * 0.006f;
                    _pitch = Mathf.Clamp(_pitch + mm.Relative.Y * 0.006f, -Mathf.Pi * 0.4999f, Mathf.Pi * 0.4999f);
                    ApplyCamera();
                }
                AcceptEvent();
            }
            else if ((mm.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0)
            {
                float h = Mathf.Max(_vp != null ? _vp.Size.Y : 1, 1);
                float k = 2f * Mathf.Tan(Mathf.DegToRad(FovDegrees) * 0.5f) * _dist / h;
                Basis b = Basis.FromEuler(new Vector3(-_pitch, _yaw, 0f));
                _target += (-b.X * mm.Relative.X + b.Y * mm.Relative.Y) * k;
                ApplyCamera();
                AcceptEvent();
            }
        }
    }

    private void HandleClick(Vector2 pos, bool additive)
    {
        string? id = Pick(pos);
        PartClicked?.Invoke(id, additive);
    }

    private string? Pick(Vector2 screenPos)
    {
        if (_cam == null || _modelRoot == null) return null;
        Vector3 o = _cam.ProjectRayOrigin(screenPos);
        Vector3 n = _cam.ProjectRayNormal(screenPos);
        Transform3D inv = _modelRoot.GlobalTransform.AffineInverse();
        Vector3 a = inv * o;
        Vector3 b = inv * (o + n);
        Vector3 dir = b - a;
        if (dir.LengthSquared() < 1e-20f) return null;
        dir = dir.Normalized();

        string? best = null;
        float bestDist = float.MaxValue;
        foreach (Entry e in _entries)
        {
            if (e.Node == null) continue;
            Vector3 origin = a - e.Offset;
            if (!RayHitsBox(origin, dir, e.Bounds)) continue;
            float? hit = MeshAnalysis.RayCast(e.Visual.Mesh, origin, dir);
            if (hit.HasValue && hit.Value < bestDist)
            {
                bestDist = hit.Value;
                best = e.Visual.PartId;
            }
        }
        return best;
    }

    private static bool RayHitsBox(Vector3 o, Vector3 d, Aabb box)
    {
        Vector3 mn = box.Position - new Vector3(0.01f, 0.01f, 0.01f);
        Vector3 mx = box.End + new Vector3(0.01f, 0.01f, 0.01f);
        float tmin = float.NegativeInfinity, tmax = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : (i == 1 ? o.Y : o.Z);
            float di = i == 0 ? d.X : (i == 1 ? d.Y : d.Z);
            float lo = i == 0 ? mn.X : (i == 1 ? mn.Y : mn.Z);
            float hi = i == 0 ? mx.X : (i == 1 ? mx.Y : mx.Z);
            if (Mathf.Abs(di) < 1e-12f)
            {
                if (oi < lo || oi > hi) return false;
            }
            else
            {
                float t1 = (lo - oi) / di, t2 = (hi - oi) / di;
                if (t1 > t2) (t1, t2) = (t2, t1);
                tmin = Mathf.Max(tmin, t1);
                tmax = Mathf.Min(tmax, t2);
                if (tmin > tmax) return false;
            }
        }
        return tmax >= 0f;
    }
}
