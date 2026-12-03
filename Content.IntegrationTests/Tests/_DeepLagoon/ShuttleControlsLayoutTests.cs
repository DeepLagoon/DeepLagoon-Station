using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Content.Client._DeepLagoon.WebUI;
using Content.Client.Shuttles.UI;
using Content.Shared.Shuttles.UI.MapObjects;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._DeepLagoon;

[TestFixture, NonParallelizable]
public sealed class ShuttleControlsLayoutTests
{
    private static IEnumerable<Control> Descendants(Control root)
    {
        yield return root;
        foreach (var child in root.Children)
        foreach (var nested in Descendants(child)) yield return nested;
    }

    [Test]
    public async Task NativeControlsStayOutsideScrollingListsAndSearchDoesNotRevealDisguisedDestinations()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Destructive = true, InLobby = true });
        await pair.Client.WaitAssertion(() =>
        {
            using var nav = new NavScreen { Visible = true };
            nav.FireControlPanel.Visible = true;
            nav.Measure(new Vector2(1000, 620));
            nav.Arrange(UIBox2.FromDimensions(Vector2.Zero, new Vector2(1000, 620)));
            Assert.That(nav.FireControlPanel.GetPositionInParent(), Is.Zero);
            var navigationScroll = Descendants(nav).Single(c => c.Name == "NavigationScroll");
            Assert.That(Descendants(navigationScroll).Any(c => c.Name == "DampenerModeButtons" || c.Name == "WeaponControlsToggle"), Is.False);
            using var map = new MapScreen { Visible = true };
            map.Measure(new Vector2(1000, 620));
            map.Arrange(UIBox2.FromDimensions(Vector2.Zero, new Vector2(1000, 620)));
            foreach (var scroll in Descendants(map).OfType<ScrollContainer>())
                Assert.That(Descendants(scroll).Any(c => c.Name == "MapAutopilotButton" || c.Name == "MapFTLButton"), Is.False);
            Assert.That(Descendants(map).OfType<LineEdit>().Any(), Is.True);

            var e = pair.Client.EntMan;
            var known = e.SpawnEntity(null, MapCoordinates.Nullspace);
            var hidden = e.SpawnEntity(null, MapCoordinates.Nullspace);
            e.System<MetaDataSystem>().SetEntityName(known, "Колосс-Централ");
            e.System<MetaDataSystem>().SetEntityName(hidden, "Секретный корабль");
            var destinations = (Dictionary<string, (Button Button, IMapObject Object)>)typeof(MapScreen)
                .GetField("_tguiDestinations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(map)!;
            destinations["known"] = (new Button(), new GridMapObject { Entity = known, Name = "Колосс-Централ" });
            destinations["hidden"] = (new Button(), new GridMapObject { Entity = hidden, Name = "Small Unknown" });
            var places = (Dictionary<EntityUid, string>)typeof(MapScreen)
                .GetField("_destinationPlaces", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(map)!;
            places[known] = "Госпиталь"; places[hidden] = "Госпиталь";
            Assert.That(TguiActionData.TryParse("{\"id\":\"search\",\"value\":\"МЦ\"}", out var request), Is.True);
            map.TguiAction(request!);
            using var state = JsonDocument.Parse(map.TguiState().ToString());
            var found = state.RootElement.GetProperty("destinations");
            Assert.That(found.GetArrayLength(), Is.EqualTo(1));
            Assert.That(found[0].GetProperty("id").GetString(), Is.EqualTo("known"));
            e.DeleteEntity(known); e.DeleteEntity(hidden);
        });
        await pair.CleanReturnAsync();
    }
}
