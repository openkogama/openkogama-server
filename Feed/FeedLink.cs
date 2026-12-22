using OpenKogama.Game;
using OpenKogama.Hosting;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

public sealed class FeedLink : IMessageTranslator
{
    const string PlaysAs = "2.30.63";
    const byte ClientHint = 255;
    const int WorldQuery = 1;
    static readonly HashSet<EventCode> Taken = [EventCode.SetupUserPlayMode, EventCode.NotificationEvent, EventCode.ForceDetachWorldObjectFromVehicle];

    readonly object _sync = new();
    readonly PhotonPeer _peer;
    readonly Action<byte[]> _send;
    readonly List<EventData> _early = [];
    FeedView? _view;

    internal FeedLink(PhotonPeer peer, Action<byte[]> send)
    {
        _peer = peer;
        _send = send;
        peer.Translator = this;
    }

    public static bool Takes(EventCode code) => Taken.Contains(code);

    internal bool Join(SessionHost host, string token, int world, int mode)
    {
        Ask(host, OperationCode.Join, (ParameterKey.Token, token), (ParameterKey.PlanetID, world), (ParameterKey.GameMode, mode), ((ParameterKey)ClientHint, PlaysAs));
        if (host.Sessions().SelectMany(session => session.Players).FirstOrDefault(player => player.Peer == _peer) is not { } me || !_peer.Connected) return false;

        Ask(host, OperationCode.RequestMaterials, (ParameterKey.ProfileID, me.ProfileId));
        Ask(host, OperationCode.CreateGameSnapshot);
        Ask(host, OperationCode.GetNextGameBatch, (ParameterKey.QueryId, WorldQuery));
        Ask(host, OperationCode.SetActorReady);
        _send([(byte)FeedMessage.Ready]);
        return true;
    }

    internal void Handle(SessionHost host, FeedReader message)
    {
        switch ((FeedAction)message.Byte())
        {
            case FeedAction.Ping:
                using (var writer = new FeedWriter(FeedMessage.Pong))
                {
                    writer.Write(message.Int());
                    writer.Write(_peer.ServerTime);
                    _send(writer.ToArray());
                }
                break;
        }
    }

    public void Show(Session session, Player me, Snapshot world)
    {
        HashSet<int> unpowered = session.Logic.Unpowered();
        lock (_sync)
        {
            _view = new FeedView(session, me, _send);
            _view.Open(world, unpowered);
            foreach (EventData data in _early) Translate(_view, data);
            _early.Clear();
        }
    }

    public OperationResponse? Outgoing(OperationResponse response) => null;

    public EventData? Outgoing(EventData data)
    {
        lock (_sync)
        {
            if (_view is { } view) Translate(view, data);
            else _early.Add(data);
        }
        return null;
    }

    static void Translate(FeedView view, EventData data) => TickErrors.Guard("feed", () => view.Translate(data));

    void Ask(SessionHost host, OperationCode code, params (ParameterKey Key, object Value)[] parameters)
    {
        var request = new OperationRequest { OperationCode = (byte)code };
        foreach ((ParameterKey key, object value) in parameters) request.Parameters[(byte)key] = value;
        host.Handle(_peer, request);
    }
}
