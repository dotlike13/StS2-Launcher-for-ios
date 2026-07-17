using System.Text;
using ProtoBuf.Serializers;
using SteamKit2;

namespace Sts2Apple.GodotIosGame.Steam;

internal static class SteamClientFactory
{
    private static readonly Type[] CloudUnusedHandlerTypes =
    [
        typeof(SteamFriends),
        typeof(SteamGameCoordinator),
        typeof(SteamGameServer),
        typeof(SteamUserStats),
        typeof(SteamMasterServer),
        typeof(SteamCloud),
        typeof(SteamWorkshop),
        typeof(SteamScreenshots),
        typeof(SteamMatchmaking),
        typeof(SteamNetworking),
        typeof(SteamContent),
        typeof(SteamAuthTicket),
    ];

    public static SteamClient Create(string identifier, Action<string>? diagnosticLog = null)
    {
        // protobuf-net discovers List<T> serializers with MakeGenericMethod.
        // NativeAOT cannot generate those closed generics at runtime, so retain
        // the exact integer serializers used by Steam's CM header/PICS paths.
        GC.KeepAlive(ProtobufNativeAotRoots.UInt32ListSerializer);
        GC.KeepAlive(ProtobufNativeAotRoots.Int32ListSerializer);

        diagnosticLog?.Invoke("SteamKit configuration: begin");
        var configuration = SteamConfiguration.Create(builder =>
            builder
                .WithProtocolTypes(ProtocolTypes.WebSocket)
                .WithDirectoryFetch(false)
                .WithMachineInfoProvider(IosMachineInfoProvider.Instance)
        );
        diagnosticLog?.Invoke("SteamKit configuration: complete");

        // Supplying an identifier avoids SteamClient's Guid initialization and
        // keeps all remaining constructor work on the dedicated caller thread.
        var client = new SteamClient(configuration, $"sts2-apple-ios-{identifier}");
        diagnosticLog?.Invoke("SteamKit client: complete");
        return client;
    }

    public static SteamClient CreateCloud(string identifier, Action<string>? diagnosticLog = null)
    {
        var client = Create(identifier, diagnosticLog);

        // SteamClient installs every desktop handler by default. This launcher
        // only needs logon, ownership, and Unified Cloud messages. In
        // particular, SteamFriends handles an unsolicited friends-list message
        // after logon and asks protobuf-net to construct List<ulong> serializers
        // dynamically, which iOS NativeAOT cannot do. Removing all unrelated
        // handlers also prevents equivalent unsolicited work from other
        // desktop-only features.
        foreach (var handlerType in CloudUnusedHandlerTypes)
            client.RemoveHandler(handlerType);

        diagnosticLog?.Invoke("SteamKit cloud handlers: SteamUser, SteamApps, SteamUnifiedMessages");
        return client;
    }

    // SteamKit's default provider probes desktop network and disk APIs. Those
    // probes are not useful inside the iOS sandbox and run as part of the
    // SteamClient initialization path. Stable, non-secret launcher identifiers
    // are sufficient for Steam's machine-id fields and avoid those probes.
    private sealed class IosMachineInfoProvider : IMachineInfoProvider
    {
        public static IosMachineInfoProvider Instance { get; } = new();

        public byte[] GetMachineGuid() => Bytes("sts2-apple-ios-machine-v1");

        public byte[] GetMacAddress() => Bytes("sts2-apple-ios-network-v1");

        public byte[] GetDiskId() => Bytes("sts2-apple-ios-storage-v1");

        private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    }

    private static class ProtobufNativeAotRoots
    {
        internal static readonly RepeatedSerializer<List<uint>, uint> UInt32ListSerializer =
            RepeatedSerializer.CreateList<uint>();

        internal static readonly RepeatedSerializer<List<int>, int> Int32ListSerializer =
            RepeatedSerializer.CreateList<int>();
    }
}
