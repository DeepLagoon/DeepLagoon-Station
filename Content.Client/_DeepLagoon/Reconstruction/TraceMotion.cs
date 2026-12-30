using System.Numerics;
using Content.Shared._DeepLagoon.Reconstruction;

namespace Content.Client._DeepLagoon.Reconstruction;

/// <summary>Visual poses only. Never change the authoritative markers or extrapolate past a sample.</summary>
internal sealed class TraceMotion
{
    internal readonly record struct Pose(Vector2 Position, float Angle);
    private readonly record struct Track(int Index, Vector2 Start, Vector2 End, float Angle, float Turn, int Basis);
    private readonly List<Track> _tracks = new();
    private readonly Dictionary<int, TraceMarker> _old = new();
    private readonly Dictionary<int, int> _bases = new();
    private readonly HashSet<int> _cuts = new();
    private Pose[] _poses = [];
    private TraceMarker[] _markers = [];
    private float _elapsed, _duration;

    internal Pose this[int index] => _poses[index];
    internal bool Moving => _tracks.Count != 0;

    private static Vector2 Pos(TraceMarker m) => new(m.X, m.Y);
    private static float Turn(float angle) => MathF.IEEERemainder(angle, 2 * MathF.PI);
    private static Vector2 Rotate(Vector2 p, float angle)
    {
        var c = MathF.Cos(angle);
        var s = MathF.Sin(angle);
        return new(p.X * c - p.Y * s, p.X * s + p.Y * c);
    }

    private static bool Complete(TraceFrame frame) =>
        frame.Preview || frame.Status is "Шаг маршрута ≈ 1 с" or "";

    internal void SetFrame(TraceFrame? before, TraceFrame? frame)
    {
        if (frame is { Playing: true } && before != null && frame.At == before.At &&
            frame.Round == before.Round && frame.Map == before.Map && frame.Preview == before.Preview &&
            ReferenceEquals(frame.Markers, before.Markers) && Complete(frame))
            return; // A room/permissions update carries no new sample.

        _tracks.Clear();
        _old.Clear();
        _bases.Clear();
        _cuts.Clear();
        _markers = frame?.Markers ?? [];
        if (_poses.Length < _markers.Length) _poses = new Pose[_markers.Length];
        for (var i = 0; i < _markers.Length; i++)
            _poses[i] = new(Pos(_markers[i]), _markers[i].Angle);

        if (before == null || frame is not { Playing: true } || frame.Round != before.Round ||
            frame.Map != before.Map || frame.Preview != before.Preview || frame.Radius != before.Radius ||
            !ContinuousCamera(before, frame) || !Complete(frame) || !Complete(before) ||
            frame.At - before.At is <= 0 or > 1000)
            return;

        foreach (var e in frame.Scene)
        {
            if (e.Time <= before.At || e.Time > frame.At) continue;
            if (e.Kind is TraceKind.Gap or TraceKind.Resume) return;
            if (e.Kind is TraceKind.End or TraceKind.Insert or TraceKind.Remove or TraceKind.Store or TraceKind.Restore)
                _cuts.Add(e.Subject);
        }

        _duration = (frame.At - before.At) / 1000f;
        _elapsed = 0;
        foreach (var m in before.Markers)
            if (m.Id > 0) _old[m.Id] = m;

        // Prefer the actual grid pivot. A wall attached in both samples also works
        // as a rigid reference when the ship's origin is outside the viewport.
        for (var i = 0; i < _markers.Length; i++)
        {
            var m = _markers[i];
            if (m.Shape == TraceShape.Grid) _bases[m.Id] = i;
            else if (m.Shape == TraceShape.Wall && m.Parent > 0 && Match(m, out _))
                _bases.TryAdd(m.Parent, i);
        }

        // Bases must be evaluated before their children, regardless of packet order.
        foreach (var (id, index) in _bases)
        {
            var m = _markers[index];
            if (!Match(m, out var from) || _cuts.Contains(id) ||
                Vector2.DistanceSquared(Pos(from), Pos(m)) > 2500f) continue;
            Add(index, Pos(from), Pos(m), from.Angle, m.Angle, -1);
        }

        for (var i = 0; i < _markers.Length; i++)
        {
            var m = _markers[i];
            if (m.Shape == TraceShape.Grid || _cuts.Contains(m.Id) || _cuts.Contains(m.Parent)) continue;
            var basis = -1;
            if (m.Parent > 0 && _bases.TryGetValue(m.Parent, out var pivot))
            {
                if (pivot == i) continue;
                var grid = _markers[pivot];
                if (!Match(grid, out var oldGrid) || Vector2.DistanceSquared(Pos(oldGrid), Pos(grid)) > 2500f) continue;
                basis = pivot;
                // Floors have no entity ID. Transform the tile in its grid's coordinates.
                var local = Rotate(Pos(m) - Pos(grid), -grid.Angle);
                if (m.Shape == TraceShape.Floor)
                {
                    if (Pos(oldGrid) != Pos(grid) || oldGrid.Angle != grid.Angle)
                        Add(i, local, local, m.Angle - grid.Angle, m.Angle - grid.Angle, pivot);
                    continue;
                }
                if (!Match(m, out var old)) continue;
                var start = Rotate(Pos(old) - Pos(oldGrid), -oldGrid.Angle);
                if (Vector2.DistanceSquared(start, local) > 144f) continue;
                if (Pos(old) != Pos(m) || old.Angle != m.Angle || Pos(oldGrid) != Pos(grid) || oldGrid.Angle != grid.Angle)
                    Add(i, start, local, old.Angle - oldGrid.Angle, m.Angle - grid.Angle, basis);
            }
            else if (m.Shape is TraceShape.Person or TraceShape.Body or TraceShape.Ghost or TraceShape.Npc or TraceShape.Item or TraceShape.Equipment &&
                     Match(m, out var old) && Vector2.DistanceSquared(Pos(old), Pos(m)) <= 144f)
                Add(i, Pos(old), Pos(m), old.Angle, m.Angle, -1);
        }
        Advance(0);
    }

    private static bool ContinuousCamera(TraceFrame before, TraceFrame frame) =>
        frame.X == before.X && frame.Y == before.Y ||
        !frame.Inspecting && !before.Inspecting && frame.Selected != 0 && frame.Selected == before.Selected &&
        frame.Focus == before.Focus && frame.Action == TraceAction.Advance;

    private bool Match(TraceMarker current, out TraceMarker previous) =>
        _old.TryGetValue(current.Id, out previous!) && previous.Shape == current.Shape &&
        previous.Parent == current.Parent && !_cuts.Contains(current.Id);

    private void Add(int index, Vector2 a, Vector2 b, float angle, float end, int basis)
    {
        if (basis < 0 && a == b && angle == end) return;
        _tracks.Add(new(index, a, b, angle, Turn(end - angle), basis));
    }

    internal void Advance(float seconds)
    {
        if (!Moving) return;
        _elapsed += seconds;
        if (_elapsed >= _duration)
        {
            foreach (var t in _tracks)
                _poses[t.Index] = new(Pos(_markers[t.Index]), _markers[t.Index].Angle);
            _tracks.Clear();
            return;
        }
        var fraction = _elapsed / _duration;
        foreach (var t in _tracks)
        {
            var p = Vector2.Lerp(t.Start, t.End, fraction);
            var angle = t.Angle + t.Turn * fraction;
            if (t.Basis >= 0)
            {
                var parent = _poses[t.Basis];
                p = parent.Position + Rotate(p, parent.Angle);
                angle += parent.Angle;
            }
            _poses[t.Index] = new(p, angle);
        }
    }
}
