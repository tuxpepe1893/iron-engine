using Godot;

public partial class RuntimeProbe : Node
{
    [Export] public int Health { get; set; } = 37;
    [Signal] public delegate void PingEventHandler(int value);

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = true)]
    public void Receive(int value) => Health = value;

    public int InstanceEcho(int value) => value + 1;
    public static int StaticEcho(int value) => value + 2;
}
