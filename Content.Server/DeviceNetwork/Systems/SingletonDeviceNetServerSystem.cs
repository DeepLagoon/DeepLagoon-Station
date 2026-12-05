using System.Diagnostics.CodeAnalysis;
using Content.Server.DeviceNetwork.Components;
using Content.Server.Medical.CrewMonitoring;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Power;
using Robust.Shared.Map;

namespace Content.Server.DeviceNetwork.Systems;

/// <summary>
/// Keeps one active server per device network and receive frequency. Broadcasts in this network span maps.
/// Server in this context means an entity that manages the devicenet packets like the <see cref="Content.Server.Medical.CrewMonitoring.CrewMonitoringServerSystem"/>
/// </summary>
public sealed partial class SingletonDeviceNetServerSystem : EntitySystem
{
    [Dependency] private DeviceNetworkSystem _deviceNetworkSystem = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SingletonDeviceNetServerComponent, PowerChangedEvent>(OnPowerChanged);
    }

    /// <summary>
    /// Returns whether the given entity is an active server or not
    /// </summary>
    public bool IsActiveServer(EntityUid serverId, SingletonDeviceNetServerComponent? serverComponent = default)
    {
        return Resolve(serverId, ref serverComponent) && serverComponent.Active && serverComponent.Available &&
            TryComp<DeviceNetworkComponent>(serverId, out var device) && _deviceNetworkSystem.IsDeviceConnected(serverId, device);
    }

    /// <summary>
    /// Returns the active server for a network, preferring the caller's map when electing a replacement.<br/>
    /// What kind of server you're trying to get the active instance of is determined by the component type parameter TComp.<br/>
    /// <br/>
    /// Setting TComp to <see cref="CrewMonitoringServerComponent"/>, for example, gives you the address of an entity containing the crew monitoring server component.<br/>
    /// </summary>
    /// <param name="map">Preferred map when no connected active server remains</param>
    /// <param name="address">The address of the active server if it exists</param>
    /// <typeparam name="TComp">The component type that determines what type of server you're getting the address of</typeparam>
    /// <returns>True if there is an active serve. False otherwise</returns>
    public bool TryGetActiveServerAddress<TComp>(MapId map, [NotNullWhen(true)] out string? address,
        int? networkId = null, uint? receiveFrequency = null) where TComp : IComponent
    {
        var servers = EntityQueryEnumerator<
            SingletonDeviceNetServerComponent,
            DeviceNetworkComponent,
            TComp,
            TransformComponent // Frontier
        >();

        var candidates = new List<(EntityUid Id, SingletonDeviceNetServerComponent Server, DeviceNetworkComponent Device, MapId Map)>();
        EntityUid? selected = null;

        while (servers.MoveNext(out var uid, out var server, out var device, out _, out var xform))
        {
            if (networkId != null && device.DeviceNetId != networkId ||
                receiveFrequency != null && device.ReceiveFrequency != receiveFrequency)
                continue;
            candidates.Add((uid, server, device, xform.MapID));
            if (selected == null && server.Available && server.Active && _deviceNetworkSystem.IsDeviceConnected(uid, device))
                selected = uid;
        }

        // A server arriving from another map may still have its old active flag and network connection.
        // Keep one live primary and disconnect every competing sender, including restored legacy servers.
        if (selected == null)
        {
            foreach (var preferLocal in new[] { true, false })
            {
                foreach (var candidate in candidates)
                {
                    if (!candidate.Server.Available || preferLocal && candidate.Map != map)
                        continue;
                    if (!ConnectServer(candidate.Id, candidate.Server, candidate.Device))
                        continue;
                    selected = candidate.Id;
                    break;
                }
                if (selected != null) break;
            }
        }

        address = null;
        foreach (var candidate in candidates)
        {
            if (candidate.Id == selected)
                address = candidate.Device.Address;
            else if (candidate.Server.Active || _deviceNetworkSystem.IsDeviceConnected(candidate.Id, candidate.Device))
                DisconnectServer(candidate.Id, candidate.Server, candidate.Device);
        }
        return !string.IsNullOrEmpty(address);
    }

    /// <summary>
    /// Disconnects the server losing power
    /// </summary>
    private void OnPowerChanged(EntityUid uid, SingletonDeviceNetServerComponent component, ref PowerChangedEvent args)
    {
        component.Available = args.Powered;

        if (!args.Powered && component.Active)
            DisconnectServer(uid, component);
    }

    private bool ConnectServer(EntityUid uid, SingletonDeviceNetServerComponent? server = null, DeviceNetworkComponent? device = null)
    {
        if (!Resolve(uid, ref server, ref device))
            return false;

        if (!_deviceNetworkSystem.IsDeviceConnected(uid, device) && !_deviceNetworkSystem.ConnectDevice(uid, device))
        {
            server.Active = false;
            return false;
        }

        server.Active = true;

        var connectedEvent = new DeviceNetServerConnectedEvent();
        RaiseLocalEvent(uid, ref connectedEvent);

        return true;
    }

    /// <summary>
    /// Disconnects a server from the device network and clears the currently active server
    /// </summary>
    private void DisconnectServer(EntityUid uid, SingletonDeviceNetServerComponent? server = null, DeviceNetworkComponent? device = null)
    {
        if (!Resolve(uid, ref server, ref device))
            return;

        server.Active = false;

        var disconnectedEvent = new DeviceNetServerDisconnectedEvent();
        RaiseLocalEvent(uid, ref disconnectedEvent);

        _deviceNetworkSystem.DisconnectDevice(uid, device, false);
    }
}

/// <summary>
/// Raised when a server gets activated and connected to the device net
/// </summary>
[ByRefEvent]
public record struct DeviceNetServerConnectedEvent;

/// <summary>
/// Raised when a server gets disconnected
/// </summary>
[ByRefEvent]
public record struct DeviceNetServerDisconnectedEvent;
