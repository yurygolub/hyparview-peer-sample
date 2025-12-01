using System.Net;
using System.Net.Http.Headers;
using DotNext;
using DotNext.Net;
using DotNext.Net.Cluster.Messaging.Gossip;
using DotNext.Net.Http;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;

namespace HyParViewPeer;

internal sealed class RumorSender : Disposable, IRumorSender
{
    private const string SenderAddressHeader = "X-Sender-Address";
    private const string SenderIdHeader = "X-Rumor-ID";

    internal const string RumorResource = "/rumor";
    internal const string BroadcastResource = "/broadcast";
    internal const string NeighborsResource = "/neighbors";

    private readonly IPeerMesh<HttpPeerClient> mesh;
    private readonly Uri senderAddress;
    private readonly RumorTimestamp senderId;

    internal RumorSender(IPeerMesh<HttpPeerClient> mesh, Uri sender, RumorTimestamp id)
    {
        this.mesh = mesh;
        this.senderAddress = sender;
        this.senderId = id;
    }

    private async Task SendAsync(HttpPeerClient client, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BroadcastResource);
        AddSenderAddress(request.Headers, this.senderAddress);
        AddRumorId(request.Headers, this.senderId);
        using HttpResponseMessage response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
    }

    Task IRumorSender.SendAsync(EndPoint peer, CancellationToken token)
    {
        HttpPeerClient? client = this.mesh.TryGetPeer(peer);
        return client is not null && !EndPointFormatter.UriEndPointComparer.Equals(new UriEndPoint(this.senderAddress), peer)
            ? this.SendAsync(client, token)
            : Task.CompletedTask;
    }

    public new ValueTask DisposeAsync()
    {
        return base.DisposeAsync();
    }

    private static void AddSenderAddress(HttpRequestHeaders headers, Uri address)
    {
        headers.Add(SenderAddressHeader, address.ToString());
    }

    internal static Uri ParseSenderAddress(HttpRequest request)
    {
        return new(request.Headers[SenderAddressHeader]!, UriKind.Absolute);
    }

    private static void AddRumorId(HttpRequestHeaders headers, in RumorTimestamp id)
    {
        headers.Add(SenderIdHeader, id.ToString());
    }

    internal static RumorTimestamp ParseRumorId(HttpRequest request)
    {
        return RumorTimestamp.TryParse(request.Headers[SenderIdHeader], out RumorTimestamp result)
            ? result
            : throw new FormatException("Invalid rumor ID");
    }

    public Task SendAsync(EndPoint peer, CancellationToken token)
    {
        throw new NotImplementedException();
    }
}
