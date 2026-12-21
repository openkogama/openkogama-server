using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

public sealed class PostChatMsg(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.PostChatMsg;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        if (session.For(peer) is not Player sender) return;

        int type = request[(byte)ParameterKey.GameMsgType] is { } value ? Convert.ToInt32(value) : 0;
        ChatKind kind = ServerChat.KindOf(sender, type);

        if (AntiCheat.Chat(sender, PhotonValues.Table(request[(byte)ParameterKey.GameMsgData])) is not { } data
            || !Plugins.PluginHost.Chat(session, sender, data, kind)) return;

        ServerChat.Relay(session, sender, kind, data);
        Console.WriteLine($"{sender.Username}: {data.GetValueOrDefault(Legacy.SendChatMsg.Text)}");
    }
}
