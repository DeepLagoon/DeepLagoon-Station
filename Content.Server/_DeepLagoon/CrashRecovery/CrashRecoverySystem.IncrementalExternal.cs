using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.Markdown.Mapping;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Content.Server._DeepLagoon.CrashRecovery;

public sealed partial class CrashRecoverySystem
{
    /// <summary>Ends only the temporary delivery bridge. World objects acquire ordinary worn-gear
    /// protection again only through the existing owner/container discovery path.</summary>
    public void ExternalDeliveryPublished(EntityUid uid)
    {
        MarkExternalPublished(uid);
        if (!_enabled) return;
        if (!_open || _closing || !_assets.TryGetValue(uid, out var previous)) return;
        var owner = FindOwner(uid);
        var current = previous with { Revision = ++_revision, Location = owner == null ? RecoveryLocation.Loose : RecoveryLocation.Carried,
            User = owner?.User ?? previous.User, Profile = owner?.Profile ?? previous.Profile,
            BodyPath = owner?.Path ?? [], Data = "" };
        _assets[uid] = current; Stage(current);
        if (owner == null) Retire(uid);
        else { _captureAfter.Remove(uid); _discover.Enqueue(uid, 65536); _dirty.Enqueue(uid, 65536); }
    }

    /// <summary>
    /// Build the acknowledgement bridge for a private staged graph one entity at a time. Temporary
    /// reference dictionaries never replace live recovery tracking across a yield. Call AcceptExternalDelivery
    /// only after storage consumption and ImportExternal have committed together.
    /// </summary>
    public IEnumerable<bool> CaptureExternalDeliverySteps(Guid user, int profile, IReadOnlyCollection<EntityUid> entities,
        Action<RecoveryExternal> complete)
    {
        if (!ExternalDeliveriesReady || entities.Count is < 1 or > PersonalStorageOperations.MaximumEntities)
            throw new InvalidOperationException("recovery_unavailable");
        var states = new Dictionary<EntityUid, RecoveryAsset>();
        var byIdentity = new Dictionary<Guid, EntityUid>();
        var serializer = new EntitySerializer(_dependencies, new SerializationOptions
        { Category = FileCategory.Save, MissingEntityBehaviour = MissingEntityBehaviour.Ignore, ErrorOnOrphan = false });
        serializer.SerializerProvider.RegisterSerializer(typeof(RecoveryDictionaryWriter<,>));
        serializer.OnIsSerializeable += (Entity<MetaDataComponent> entity, ref bool serialize) => serialize &= states.ContainsKey(entity.Owner);
        foreach (var uid in entities)
        {
            if (TerminatingOrDeleted(uid)) throw new InvalidOperationException("storage_graph_changed");
            var identity = EnsureComp<RecoveryIdentityComponent>(uid); identity.Identity = Guid.NewGuid();
            var state = new RecoveryAsset(identity.Identity, ++_revision, user, profile, ++_nextYaml,
                MetaData(uid).EntityPrototype?.ID ?? "", RecoveryLocation.Carried, null, [], "", Insured: _enabled);
            states.Add(uid, state); byIdentity.Add(state.Identity, uid);
            serializer.YamlUidMap.Add(uid, state.YamlId); serializer.YamlIds.Add(state.YamlId);
            yield return true;
        }
        var references = new ReferenceContext(this, states);
        var approved = states.Keys.ToHashSet();
        var captured = new List<(RecoveryAsset Asset, MappingDataNode Node)>();
        foreach (var uid in entities)
        {
            var parent = Transform(uid).ParentUid;
            var state = states[uid];
            if (states.TryGetValue(parent, out var owner))
                state = state with { Parent = owner.Identity,
                    BodyPath = _containers.TryGetContainingContainer(uid, out var container) ? [container.ID] : [] };
            states[uid] = state;
            SaveImplantState(uid);
            EntityManager.System<Content.Server._DeepLagoon.PersonalStorage.PersonalStorageSystem>().SaveMechState(uid);
#if DEEPLAGOON_ENGINE_INCREMENTAL_ENTITY_LOAD
            if (HasComp<Content.Shared.Mech.Components.MechComponent>(uid)) serializer.SerializeRuntimeEntity(uid, approved);
            else serializer.SerializeEntity(uid);
#else
            serializer.SerializeEntity(uid);
#endif
            if (serializer.ErroringEntities.Count > 0 || !serializer.EntityData.TryGetValue(state.YamlId, out var data))
                throw new InvalidOperationException("storage_serialization_failed");
            MarkReferences(uid, data.Node, states, byIdentity, references);
            captured.Add((state, data.Node));
            yield return true;
        }
        var scope = _scope; var run = _run;
        var encode = Task.Run(() =>
        {
            var assets = new RecoveryAsset[captured.Count];
            for (var i = 0; i < captured.Count; i++)
            {
                using var writer = new StringWriter();
                new YamlStream(new YamlDocument(captured[i].Node.ToYaml())).Save(new YamlMappingFix(new Emitter(writer)), false);
                assets[i] = captured[i].Asset with { Data = writer.ToString() };
            }
            return new RecoveryExternal(scope, run, assets);
        });
        _ = encode.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        while (!encode.IsCompleted) yield return true;
        if (!ExternalDeliveriesReady || _run != run) throw new InvalidOperationException("storage_run_closed");
        complete(encode.GetAwaiter().GetResult());
    }
}
