using System.Text;
using Content.Server.Speech;
using Content.Shared._DeepLagoon.Medical;
using Robust.Shared.Random;

namespace Content.Server._DeepLagoon.Medical;

public sealed class DeepLagoonJawSpeechSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeepLagoonJawFractureComponent, AccentGetEvent>(OnAccent);
    }

    private void OnAccent(EntityUid uid, DeepLagoonJawFractureComponent comp, AccentGetEvent args)
    {
        var sb = new StringBuilder(args.Message.Length);
        foreach (var ch in args.Message)
        {
            // Preserve whitespace, punctuation and digits, handle Russian/Ukrainian and Latin.
            if (!char.IsLetter(ch) || !_random.Prob(0.70f))
            {
                sb.Append(ch);
                continue;
            }
            var cyrillic = ch >= '\u0400' && ch <= '\u052f';
            sb.Append(cyrillic ? (_random.Prob(0.55f) ? 'м' : 'х') : (_random.Prob(0.55f) ? 'm' : 'h'));
        }
        args.Message = sb.ToString();
    }
}
