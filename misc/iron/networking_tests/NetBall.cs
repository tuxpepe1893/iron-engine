using System.Collections.Generic;
using Godot;
using Iron.Networking;

/// <summary>The networked object every process watches. The host drives the test through <see cref="Phase"/>.</summary>
public partial class NetBall : Node3D
{
    [HostSync] public int Phase { get; set; }
    [Sync] public int Health { get; set; } = 100;
    [Sync(SyncFlags.Interpolate)] public float Speed { get; set; }

    public readonly List<string> Received = new();

    [Rpc.Broadcast]
    public void Hello(string from) => Received.Add($"hello:{from}:{Networking.Caller.Name}");

    [Rpc.Owner]
    public void ToOwner(string from) => Received.Add($"owner:{from}:{Networking.Caller.Name}");

    // Generic RPCs send their generic arguments with the call.
    [Rpc.Broadcast]
    public void Tagged<T>(T value) => Received.Add($"tagged:{typeof(T).Name}:{value}:{Networking.Caller.Name}");

    [Rpc.Host]
    public void ToHost(string report) => NetTest.Instance?.OnReport(Networking.Caller, report);
}
