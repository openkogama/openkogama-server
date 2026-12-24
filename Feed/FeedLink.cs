using System.Numerics;
using OpenKogama.Content;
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
    const long SkyEveryMs = 1000;
    static readonly HashSet<EventCode> Taken = [EventCode.SetupUserPlayMode, EventCode.NotificationEvent, EventCode.ForceDetachWorldObjectFromVehicle];

    readonly object _sync = new();
    readonly SessionHost _host;
    readonly PhotonPeer _peer;
    readonly Action<byte[]> _send;
    readonly FeedSelf _self = new();
    readonly List<EventData> _early = [];
    readonly TaskCompletionSource _moving = new(TaskCreationOptions.RunContinuationsAsynchronously);
    string _token = "";
    long _skyAt;
    int _trip;
    OperationResponse? _answer;
    FeedView? _view;
    FeedControls? _controls;

    internal FeedLink(SessionHost host, PhotonPeer peer, Action<byte[]> send)
    {
        _host = host;
        _peer = peer;
        _send = send;
        peer.Translator = this;
    }

    internal FeedPose? Pose => _self.Pose;

    internal Task Moving => _moving.Task;

    public static bool Takes(EventCode code) => Taken.Contains(code);

    internal bool Join(string token, int world, int mode)
    {
        _token = token;
        Ask(OperationCode.Join, (ParameterKey.Token, token), (ParameterKey.PlanetID, world), (ParameterKey.GameMode, mode), ((ParameterKey)ClientHint, PlaysAs));
        if (_host.Sessions().FirstOrDefault(session => session.For(_peer) is not null) is not { } session || session.For(_peer) is not { } me || !_peer.Connected) return false;

        Ask(OperationCode.RequestMaterials, (ParameterKey.ProfileID, me.ProfileId));
        Ask(OperationCode.CreateGameSnapshot);
        Ask(OperationCode.GetNextGameBatch, (ParameterKey.QueryId, WorldQuery));
        _controls = new FeedControls(Ask, session, me, _self, Show);
        ScriptMessages.Listen(token, message => Show(view => view.Script(message)));
        Ask(OperationCode.SetActorReady);
        _controls.Side();
        _send([(byte)FeedMessage.Ready]);
        return true;
    }

    internal void Handle(FeedReader message)
    {
        var action = (FeedAction)message.Byte();
        if (action == FeedAction.Script)
        {
            ScriptMessages.Receive(_token, new ScriptMessages.Message(message.Text(), System.Text.Encoding.UTF8.GetString(message.Take(message.Int()))));
            return;
        }
        if (action != FeedAction.Ping)
        {
            _controls?.Handle(action, message);
            return;
        }
        using var writer = new FeedWriter(FeedMessage.Pong);
        writer.Write(message.Int());
        writer.Write(_peer.ServerTime);
        _trip = message.Done ? 0 : message.Count();
        _send(writer.ToArray());
    }

    internal void Close() => ScriptMessages.Forget(_token);

    public void Redress(int actor) => Show(view => view.Redress(actor));

    public static void Tick(Session session)
    {
        List<FeedLink> links = [.. session.Players.Select(player => player.Feed).OfType<FeedLink>()];
        if (links.Count == 0) return;
        HashSet<int> unpowered = session.Logic.Unpowered();
        var (rays, touches, fell) = session.Play ? session.Foes.Tick(unpowered, session.Players.Where(player => player.Feed is { Alive: true }).ToDictionary(player => player.Actor, player => player.Feed!.Late)) : ([], [], []);
        List<int> doors = session.Play ? session.Doors.Tick(unpowered) : [];
        foreach (FeedLink link in links) link.Tick(unpowered, rays, touches, fell, doors);
    }

    bool Alive => _controls is { Dead: false } && _self.Pose is not null;

    int Late => Math.Min(_trip + FeedView.FoeStepMs, Session.MaxLateMs);

    void Tick(HashSet<int> unpowered, List<Foes.Ray> rays, List<Foes.Touch> touches, List<Vector3> fell, List<int> doors)
    {
        List<Vector3> blasts = [];
        Show(view =>
        {
            blasts = view.Power(unpowered);
            view.Foes(rays, fell);
            view.Swung(doors);
            view.Restock();
        });
        foreach (Vector3 blast in blasts) _controls?.Blast(blast);
        foreach (Vector3 burst in fell) _controls?.Burst(burst);
        foreach (Foes.Ray ray in rays) _controls?.Rayed(ray);
        foreach (Foes.Touch touch in touches) _controls?.Bumped(touch);
        long now = Environment.TickCount64;
        if (now - _skyAt >= SkyEveryMs)
        {
            _skyAt = now;
            Show(view => view.Sky());
        }
        _controls?.Tick();
    }

    public void Open(Session session, Player me, Snapshot world)
    {
        HashSet<int> unpowered = session.Logic.Unpowered();
        lock (_sync)
        {
            _view = new FeedView(session, me, _self, _send);
            _view.Open(world, unpowered);
            foreach (EventData data in _early) Translate(_view, data);
            _early.Clear();
        }
    }

    public OperationResponse? Outgoing(OperationResponse response)
    {
        if (response is { OperationCode: (byte)OperationCode.Join, ReturnCode: Reauths.ReauthCode }) _moving.TrySetResult();
        _answer = response;
        return null;
    }

    public EventData? Outgoing(EventData data)
    {
        lock (_sync)
        {
            if (_view is { } view) Translate(view, data);
            else _early.Add(data);
        }
        return null;
    }

    void Translate(FeedView view, EventData data) => TickErrors.Guard("feed", () =>
    {
        view.Translate(data);
        foreach ((int actor, Interaction hit) in view.Hits(data)) _controls?.Hit(actor, hit);
    });

    void Show(Action<FeedView> act)
    {
        lock (_sync)
            if (_view is { } view) act(view);
    }

    OperationResponse? Ask(OperationCode code, params (ParameterKey Key, object Value)[] parameters)
    {
        var request = new OperationRequest { OperationCode = (byte)code };
        foreach ((ParameterKey key, object value) in parameters) request.Parameters[(byte)key] = value;
        _answer = null;
        _host.Handle(_peer, request);
        return _answer is { } answer && answer.OperationCode == (byte)code ? answer : null;
    }
}
