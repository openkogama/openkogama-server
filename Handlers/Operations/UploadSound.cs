using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

// Regama sends music for sound emitters under the number that KoGaMa has for item categories.
public sealed class UploadSound(Session session, IOperationHandler categories) : IOperationHandler
{
    const byte FileName = 0;
    const byte FileData = 1;
    const byte RequestId = 2;

    public byte Code => categories.Code;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        if (request[FileName] is not string name || request[FileData] is not byte[] data)
        {
            categories.Handle(peer, request);
            return;
        }

        var response = new OperationResponse(request) { Parameters = { [RequestId] = request[RequestId] } };
        (PlayerSounds.Sound? sound, string? error) = session.Play || session.For(peer) is not { } player
            ? (null, "Music can only be added in build mode.")
            : PlayerSounds.Add(player.ProfileId, name, data);
        if (sound is null)
        {
            response.ReturnCode = -1;
            response.DebugMessage = error;
        }
        else
        {
            StreamingAsset asset = PlayerSounds.Listing(sound);
            PhotonDictionary entry = asset.Describe();
            entry.Add((byte)DBQueryKey.StreamingAssetID, asset.Id);
            response.Parameters[FileName] = entry;
            Console.WriteLine($"peer {peer.Id}: sound {sound.Id} added ({data.Length} bytes)");
        }
        peer.Send(response);
    }
}
