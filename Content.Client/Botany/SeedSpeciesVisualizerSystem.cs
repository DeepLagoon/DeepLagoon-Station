using Content.Shared.Botany.Components;
using Content.Shared.Botany.Items.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Prototypes;

namespace Content.Client.Botany;

/// <summary>Seed genetics is authoritative; its packet keeps inventory UID and paper label.
/// Draw the canonical packet's seed layer whenever the networked species changes.</summary>
public sealed partial class SeedSpeciesVisualizerSystem : EntitySystem
{
    [Dependency] private SpriteSystem _sprites = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SeedComponent,ComponentStartup>(OnStartup);
        SubscribeLocalEvent<SeedComponent,AfterAutoHandleStateEvent>(OnState);
    }

    private void OnStartup(Entity<SeedComponent> ent,ref ComponentStartup args)=>UpdateSeed(ent);
    private void OnState(Entity<SeedComponent> ent,ref AfterAutoHandleStateEvent args)=>UpdateSeed(ent);

    private void UpdateSeed(Entity<SeedComponent> ent)
    {
        if (!TryComp<SpriteComponent>(ent.Owner, out var sprite) || sprite.LayerData.Count == 0 ||
            !ProtoMan.TryIndex<EntityPrototype>(ent.Comp.PlantProtoId.Id, out var plant) ||
            !plant.TryComp<PlantDataComponent>(out var data, Factory) ||
            !ProtoMan.TryIndex<EntityPrototype>(data.PacketPrototype.Id, out var packet))
            return;

        // Original packets need no override. This also prevents recursion when the native
        // icon helper spawns a temporary canonical packet in Nullspace on a cache miss.
        if (MetaData(ent.Owner).EntityPrototype?.ID == packet.ID)
        {
            // A previously transformed packet can return to its original native base RSI.
            if (sprite[0].Rsi is not null && sprite[0].RsiState.Name == "seed" &&
                sprite.BaseRSI?.TryGetState(new RSI.StateId("seed"), out var baseSeed) == true)
                _sprites.LayerSetRsi((ent.Owner, sprite), 0, (RSI?) null, baseSeed.StateId);
            return;
        }

        // Prototype runtime layers are empty when sprite preloading is disabled. The native
        // cached icon helper resolves an initialized packet instead; only replace layer zero.
        // Paper labels and any independent overlay remain untouched.
        if (_sprites.GetPrototypeIcon(packet) is RSI.State icon && icon.StateId.Name == "seed")
            _sprites.LayerSetRsi((ent.Owner, sprite), 0, icon.RSI, icon.StateId);
    }
}
