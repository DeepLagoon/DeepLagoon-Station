using System.Numerics;

namespace Content.Client.Botany.UI;

/// <summary>
/// A plan is edited locally, immediately. If the second click is on the same node,
/// roll back the temporary single-click toggle before asking the controller to study its path.
/// </summary>
internal sealed class SelectorMapClickGesture
{
    private string? _lastId;
    private double _lastTime;
    private Vector2 _lastPosition;
    private Action? _undoToggle;
    private int _revision;

    public void Click(
        string id, bool wasPlanned, double time, Vector2 position, double delay, float range,
        Func<string, bool, Action?>? click, Action<string>? doubleClick, Func<int> revision)
    {
        var same = _lastId == id && time >= _lastTime && time - _lastTime <= delay
            && Vector2.DistanceSquared(_lastPosition, position) <= range * range;
        if (same)
        {
            var undo = _undoToggle;
            Clear();
            var before = revision();
            undo?.Invoke();
            if (before == revision())
                doubleClick?.Invoke(id);
            return;
        }

        Clear();
        var generation = _revision;
        var view = revision();
        // Both addition and removal are provisional until a second click.
        var rollback = click?.Invoke(id, wasPlanned);
        if (generation != _revision || view != revision())
            return;

        _lastId = id;
        _lastTime = time;
        _lastPosition = position;
        _undoToggle = rollback;
    }

    public void Expire(double time, double delay)
    {
        if (_lastId != null && time - _lastTime > delay)
            Clear();
    }

    public void Clear()
    {
        _lastId = null;
        _undoToggle = null;
        unchecked { _revision++; }
    }
}
