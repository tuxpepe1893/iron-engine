using Godot;
using Iron.Networking;

public partial class RpcMethods : GodotObject
{
    [Rpc.Broadcast]
    public void Shout(string text)
    {
    }

    [Rpc.Host]
    public static void Report(int value, Vector3 where)
    {
    }

    public void NotAnRpc(int value)
    {
    }
}
