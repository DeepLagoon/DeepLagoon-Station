using Content.Server.Atmos.Components;
using Content.Shared.Atmos;

namespace Content.Server.Atmos.EntitySystems;

/// <summary>
/// Device inputs are debited immediately. Outputs cannot be consumed until every device
/// on this grid has run, even when the atmos pass spans several server frames.
/// </summary>
internal sealed class PipeTransferBatch
{
    // GasMixture equality is value-based and its contents change during the pass.
    private readonly Dictionary<GasMixture, GasMixture> _incoming = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<GasMixture> _pool = new();

    internal GasMixture? Get(GasMixture pipe) => _incoming.GetValueOrDefault(pipe);

    internal GasMixture Buffer(GasMixture pipe)
    {
        if (_incoming.TryGetValue(pipe, out var gas))
            return gas;

        gas = _pool.TryPop(out var spare) ? spare : new GasMixture();
        gas.Volume = pipe.Volume;
        _incoming.Add(pipe, gas);
        return gas;
    }

    internal void Redistribute(AtmosphereSystem atmos, GasMixture oldPipe, List<GasMixture> pipes)
    {
        if (!_incoming.Remove(oldPipe, out var pending))
            return;

        atmos.DivideInto(pending, pipes.ConvertAll(Buffer));
        pending.Clear();
        _pool.Push(pending);
    }

    internal void Commit(AtmosphereSystem atmos)
    {
        foreach (var (pipe, gas) in _incoming)
        {
            atmos.Merge(pipe, gas);
            gas.Clear();
            _pool.Push(gas);
        }

        _incoming.Clear();
    }
}

public sealed partial class AtmosphereSystem
{
    private PipeTransferBatch? _pipeTransfers;
    private readonly GasMixture _trialPipe = new();
    private readonly GasMixture _trialIncoming = new();
    private readonly GasMixture _trialPortion = new();

    internal readonly struct PipeTransferScope(AtmosphereSystem atmos, PipeTransferBatch? previous) : IDisposable
    {
        public void Dispose() => atmos._pipeTransfers = previous;
    }

    internal PipeTransferScope BeginPipeTransfers(PipeTransferBatch batch)
    {
        var scope = new PipeTransferScope(this, _pipeTransfers);
        _pipeTransfers = batch;
        return scope;
    }

    internal void RemapPipeTransfers(Entity<GridAtmosphereComponent?> grid, GasMixture oldPipe, List<GasMixture> pipes)
    {
        if (_atmosQuery.Resolve(grid, ref grid.Comp, false))
            grid.Comp.PipeTransfers.Redistribute(this, oldPipe, pipes);
    }

    // Only the share arriving from the container is new. Withholding the pipe's
    // own share as well would starve any pump ordered after a connected canister.
    internal void ExchangePipeGas(GasMixture pipe, GasMixture container)
    {
        var volume = pipe.Volume + container.Volume;
        if (volume <= 0)
            return;

        var fromPipe = pipe.RemoveRatio(container.Volume / volume);
        var fromContainer = container.RemoveRatio(pipe.Volume / volume);
        Merge(container, fromPipe);
        QueuePipeGas(pipe, fromContainer);
    }

    internal void QueuePipeGas(GasMixture pipe, GasMixture gas)
    {
        if (gas.TotalMoles <= 0)
            return;

        if (_pipeTransfers == null)
        {
            Merge(pipe, gas);
            return;
        }

        var pending = _pipeTransfers.Buffer(pipe);
        if (pending.TotalMoles == 0)
        {
            pending.CopyFrom(gas);
            pending.Volume = pipe.Volume;
        }
        else
            Merge(pending, gas);
    }

    // Preview the same heat-capacity-weighted merges used at commit. A simple PV=nRT
    // calculation using only the source temperature can overshoot with mixed gases.
    private float ProjectedPressure(GasMixture pipe, GasMixture? portion = null)
    {
        var pending = _pipeTransfers?.Get(pipe);
        if (pending == null && portion == null)
            return pipe.Pressure;

        _trialPipe.CopyFrom(pipe);
        if (pending != null)
        {
            _trialIncoming.CopyFrom(pending);
            if (portion != null)
                Merge(_trialIncoming, portion);
        }
        else
            _trialIncoming.CopyFrom(portion!);

        _trialIncoming.Volume = pipe.Volume;
        Merge(_trialPipe, _trialIncoming);
        // A later consumer may drain the entire original (possibly colder) mixture.
        return MathF.Max(_trialPipe.Pressure, _trialIncoming.Pressure);
    }

    internal float PipeOutputPressure(GasMixture pipe) => ProjectedPressure(pipe);

    internal float AllowedPipeFraction(GasMixture pipe, GasMixture gas, float limit)
    {
        if (pipe.Volume <= 0 || gas.TotalMoles <= 0 || ProjectedPressure(pipe) >= limit)
            return 0f;

        if (ProjectedPressure(pipe, gas) <= limit)
            return 1f;

        var low = 0f;
        var high = 1f;
        for (var i = 0; i < 24; i++)
        {
            var mid = (low + high) * 0.5f;
            _trialPortion.CopyFrom(gas);
            _trialPortion.Multiply(mid);
            if (ProjectedPressure(pipe, _trialPortion) <= limit)
                low = mid;
            else
                high = mid;
        }

        return low;
    }

    internal float TransferPipeGas(GasMixture source, GasMixture pipe, GasMixture removed, float limit)
    {
        var fraction = ReferenceEquals(source, pipe) ? 0f : AllowedPipeFraction(pipe, removed, limit);
        if (fraction < 1f)
        {
            _trialPortion.CopyFrom(removed);
            _trialPortion.Multiply(1f - fraction);
            Merge(source, _trialPortion);
            removed.Multiply(fraction);
        }

        QueuePipeGas(pipe, removed);
        return removed.TotalMoles;
    }
}
