using System.Linq;
using System.Threading.Tasks;
using Content.Server.Database;

namespace Content.Server._DeepLagoon.CrashRecovery;

public sealed partial class CrashRecoverySystem
{
    private sealed class Publication(Guid source, Guid user, int profile)
    {
        public readonly Guid Source = source, User = user;
        public readonly int Profile = profile;
        public readonly HashSet<EntityUid> Remaining = new();
        public Task? Acknowledgement;
        public TimeSpan Retry;
    }
    private readonly Dictionary<EntityUid, Publication> _publicationEntities = new();
    private readonly List<Publication> _publications = new();

    private void TrackPublication(RecoveryExternal delivery, EntityUid[] entities)
    {
        var first = delivery.Assets[0];
        var publication = new Publication(first.Identity, first.User, first.Profile);
        foreach (var uid in entities)
        {
            publication.Remaining.Add(uid);
            _publicationEntities[uid] = publication;
        }
    }

    private void MarkExternalPublished(EntityUid uid)
    {
        if (!_publicationEntities.Remove(uid, out var publication)) return;
        publication.Remaining.Remove(uid);
        if (publication.Remaining.Count != 0) return;
        _publications.Add(publication);
        BeginPublicationAcknowledgement(publication);
    }

    public void BoxDeliveryPublished(Guid claim, Guid user)
    {
        var publication = new Publication(claim, user, 0);
        _publications.Add(publication);
        BeginPublicationAcknowledgement(publication);
    }

    private void BeginPublicationAcknowledgement(Publication publication)
        => publication.Acknowledgement = _db.AcknowledgeCrashRecoveryDelivery(_scope, _run,
            publication.Source, publication.User, publication.Profile);

    private void PollPublicationAcknowledgements()
    {
        foreach (var publication in _publications.ToArray())
        {
            if (publication.Acknowledgement is { IsCompletedSuccessfully: true }) { _publications.Remove(publication); continue; }
            if (publication.Acknowledgement is { IsCompleted: false }) continue;
            if (publication.Acknowledgement != null)
            {
                Log.Warning($"External delivery publication acknowledgement deferred: {publication.Acknowledgement.Exception?.GetBaseException().Message}");
                publication.Acknowledgement = null;
                publication.Retry = _timing.RealTime + TimeSpan.FromSeconds(5);
            }
            if (_timing.RealTime >= publication.Retry) BeginPublicationAcknowledgement(publication);
        }
    }
}
