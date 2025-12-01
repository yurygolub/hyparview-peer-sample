using System.Net;
using System.Text;
using DotNext.Net;
using DotNext.Net.Cluster.Discovery.HyParView;
using DotNext.Net.Cluster.Discovery.HyParView.Http;
using DotNext.Net.Cluster.Messaging.Gossip;
using DotNext.Net.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HyParViewPeer;

internal class Program
{
    private static async Task Main(string[] args)
    {
        int port;
        int? contactNodePort = null;

        switch (args.Length)
        {
            default:
                Console.WriteLine("Port number is not specified");
                return;
            case 1:
                port = int.Parse(args[0]);
                break;
            case 2:
                port = int.Parse(args[0]);
                contactNodePort = int.Parse(args[1]);
                break;
        }

        Console.WriteLine("Starting node...");

        var configuration = new Dictionary<string, string?>
        {
            {"lowerShufflePeriod", "1000"},
            {"upperShufflePeriod", "5000"},
            {"activeViewCapacity", "3"},
            {"passiveViewCapacity", "6"},
            {"requestTimeout", "00:00:30"},
            {"localNode", $"http://localhost:{port}/"}
        };

        if (contactNodePort.HasValue)
        {
            configuration.Add("contactNode", $"http://localhost:{contactNodePort.GetValueOrDefault()}");
        }

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(configuration);

        // web server
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenLocalhost(port);
        });

        // services
        builder.Services
            .AddSingleton<RumorSpreadingManager>(static sp => new RumorSpreadingManager(EndPointFormatter.UriEndPointComparer))
            .AddSingleton<IPeerLifetime, HyParViewPeerLifetime>()
            .AddSingleton<IHttpMessageHandlerFactory, HyParViewClientHandlerFactory>();

        // misc
        builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Information);
        builder.JoinMesh();

        await using WebApplication app = builder.Build();

        // endpoints
        app.UseHyParViewProtocolHandler().UseRouting().UseEndpoints(static endpoints =>
        {
            endpoints.MapGet(RumorSender.RumorResource, SendRumourAsync);
            endpoints.MapGet(RumorSender.NeighborsResource, PrintNeighborsAsync);
            endpoints.MapPost(RumorSender.BroadcastResource, BroadcastAsync);
        });

        await app.RunAsync();
    }

    static (Uri, RumorTimestamp) PrepareMessageId(IServiceProvider sp)
    {
        HttpPeerConfiguration config = sp.GetRequiredService<IOptions<HttpPeerConfiguration>>().Value;
        RumorSpreadingManager manager = sp.GetRequiredService<RumorSpreadingManager>();
        return (config.LocalNode!, manager.Tick());
    }

    static Task BroadcastAsync(HttpContext context)
    {
        Uri senderAddress = RumorSender.ParseSenderAddress(context.Request);
        RumorTimestamp senderId = RumorSender.ParseRumorId(context.Request);

        RumorSpreadingManager spreadingManager = context.RequestServices.GetRequiredService<RumorSpreadingManager>();
        if (!spreadingManager.CheckOrder(new UriEndPoint(senderAddress), senderId))
        {
            return Task.CompletedTask;
        }

        Console.WriteLine($"Spreading rumor from {senderAddress} with sequence number = {senderId}");

        return context.RequestServices
            .GetRequiredService<PeerController>()
            .EnqueueBroadcastAsync(controller => new RumorSender((IPeerMesh<HttpPeerClient>)controller, senderAddress, senderId))
            .AsTask();
    }

    static Task SendRumourAsync(HttpContext context)
    {
        (Uri sender, RumorTimestamp id) = PrepareMessageId(context.RequestServices);

        return context.RequestServices
            .GetRequiredService<PeerController>()
            .EnqueueBroadcastAsync(controller => new RumorSender((IPeerMesh<HttpPeerClient>)controller, sender, id))
            .AsTask();
    }

    static Task PrintNeighborsAsync(HttpContext context)
    {
        IPeerMesh<HttpPeerClient> mesh = context.RequestServices.GetRequiredService<IPeerMesh<HttpPeerClient>>();
        var sb = new StringBuilder();

        foreach (EndPoint peer in mesh.Peers)
        {
            sb.AppendLine(peer.ToString());
        }

        return context.Response.WriteAsync(sb.ToString(), context.RequestAborted);
    }
}
