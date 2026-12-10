namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    private readonly long[] _inMessages = new long[256];
    private readonly long[] _inBytes = new long[256];
    private readonly long[] _outMessages = new long[256];
    private readonly long[] _outBytes = new long[256];
    private int _emptyConnections;

    private void RecordTraffic(byte type, int bytes, bool incoming)
    {
        (incoming ? _inMessages : _outMessages)[type]++;
        (incoming ? _inBytes : _outBytes)[type] += bytes;
    }

    private void ResetTraffic()
    {
        Array.Clear(_inMessages);
        Array.Clear(_inBytes);
        Array.Clear(_outMessages);
        Array.Clear(_outBytes);
    }

    internal IReadOnlyList<MessageTypeStats> GetMessageStatistics()
    {
        var list = new List<MessageTypeStats>();
        for (int type = 0; type < 256; type++)
        {
            if (_inMessages[type] + _outMessages[type] == 0)
                continue;
            string name = Enum.IsDefined((MsgType)type) ? ((MsgType)type).ToString() : "Unknown" + type;
            list.Add(new MessageTypeStats(name, _inMessages[type], _inBytes[type], _outMessages[type], _outBytes[type]));
        }
        return list;
    }

    private static readonly ConnectionStats Unmeasured = new() { Ping = -1 };

    internal ConnectionStats GetStats(Connection connection)
    {
        if (_transport is not MeteredTransport transport)
            return Unmeasured;
        if (connection == LocalConnection || (IsHost && connection == HostConnection))
            return transport.GetTotals();
        return IsHost ? transport.GetStats(connection.PeerId) : connection == HostConnection ? transport.GetStats(1) : Unmeasured;
    }

    internal Connection AddEmptyConnection(string? name)
    {
        var connection = new Connection(this, Guid.NewGuid());
        connection.Info = new ConnectionInfo
        {
            Name = string.IsNullOrEmpty(name) ? $"Empty-{++_emptyConnections}" : name,
            ConnectionTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            JoinOrder = NextJoinOrder(),
            State = ConnectionState.Connected,
            Permissions = (Config.ClientsCanSpawnObjects ? ConnectionPermissions.SpawnObjects : 0)
                | (Config.ClientsCanRefreshObjects ? ConnectionPermissions.RefreshObjects : 0)
                | (Config.ClientsCanDestroyObjects ? ConnectionPermissions.DestroyObjects : 0),
        };
        connection.IsEmpty = true;
        AddConnection(connection);
        _activated.Add(connection.Id);
        NotifyListeners(l => l.OnConnected(connection));
        NotifyListeners(l => l.OnActive(connection));
        return connection;
    }
}
