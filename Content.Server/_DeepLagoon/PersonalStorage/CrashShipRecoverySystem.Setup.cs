using System.Threading.Tasks;
using Content.Server.Database;
using Content.Shared._NF.Shipyard.Prototypes;

namespace Content.Server._DeepLagoon.PersonalStorage;

public sealed partial class CrashShipRecoverySystem
{
    private sealed record SetupWork(IEnumerator<bool> Steps, TaskCompletionSource Completion);
    private readonly Queue<SetupWork> _setups = new();

    private Task Setup(EntityUid grid, EntityUid actor, EntityUid console, RecoveryShipModel model, VesselPrototype vessel)
    {
        var completion = new TaskCompletionSource();
        _setups.Enqueue(new(_shipyard.PrepareCrashCompensationSteps(grid, actor, console, model, vessel).GetEnumerator(), completion));
        return completion.Task;
    }

    private void UpdateSetups()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var count = 0; count < 16 && _setups.TryPeek(out var work) && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 1; count++)
        {
            try
            {
                if (work.Steps.MoveNext()) continue;
                work.Steps.Dispose(); _setups.Dequeue(); work.Completion.TrySetResult();
            }
            catch (Exception error) { work.Steps.Dispose(); _setups.Dequeue(); work.Completion.TrySetException(error); }
        }
    }
}
