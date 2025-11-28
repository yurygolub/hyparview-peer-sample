using System.Reflection;
using System.Security.Cryptography.X509Certificates;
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

        //args = new string[] { "1234" };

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
            {"localNode", $"https://localhost:{port}/"}
        };

        if (contactNodePort.HasValue)
            configuration.Add("contactNode", $"https://localhost:{contactNodePort.GetValueOrDefault()}");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(configuration);

        // web server
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenLocalhost(port, static listener => listener.UseHttps(LoadCertificate()));
        });

        // services
        builder.Services
            .AddSingleton<RumorSpreadingManager>(static sp => new RumorSpreadingManager(EndPointFormatter.UriEndPointComparer))
            .AddSingleton<IPeerLifetime, HyParViewPeerLifetime>()
            .AddSingleton<IHttpMessageHandlerFactory, HyParViewClientHandlerFactory>();

        // misc
        builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Information);
        builder.JoinMesh();

        await using var app = builder.Build();

        // endpoints
        app.UseHyParViewProtocolHandler().UseRouting().UseEndpoints(static endpoints =>
        {
            endpoints.MapGet(RumorSender.RumorResource, SendRumourAsync);
            endpoints.MapGet(RumorSender.NeighborsResource, PrintNeighborsAsync);
            endpoints.MapPost(RumorSender.BroadcastResource, BroadcastAsync);
        });

        await app.RunAsync();
    }

    static X509Certificate2 LoadCertificate()
    {
        using var rawCertificate = Assembly.GetCallingAssembly().GetManifestResourceStream(typeof(Program), "node.pfx");
        using var ms = new MemoryStream(1024);
        rawCertificate?.CopyTo(ms);
        ms.Seek(0, SeekOrigin.Begin);
        return new X509Certificate2(ms.ToArray(), "1234");
    }

    static (Uri, RumorTimestamp) PrepareMessageId(IServiceProvider sp)
    {
        var config = sp.GetRequiredService<IOptions<HttpPeerConfiguration>>().Value;
        var manager = sp.GetRequiredService<RumorSpreadingManager>();
        return (config.LocalNode!, manager.Tick());
    }

    static Task BroadcastAsync(HttpContext context)
    {
        var senderAddress = RumorSender.ParseSenderAddress(context.Request);
        var senderId = RumorSender.ParseRumorId(context.Request);

        var spreadingManager = context.RequestServices.GetRequiredService<RumorSpreadingManager>();
        if (!spreadingManager.CheckOrder(new UriEndPoint(senderAddress), senderId))
            return Task.CompletedTask;

        Console.WriteLine($"Spreading rumor from {senderAddress} with sequence number = {senderId}");

        return context.RequestServices
            .GetRequiredService<PeerController>()
            .EnqueueBroadcastAsync(controller => new RumorSender((IPeerMesh<HttpPeerClient>)controller, senderAddress, senderId))
            .AsTask();
    }

    static Task SendRumourAsync(HttpContext context)
    {
        var (sender, id) = PrepareMessageId(context.RequestServices);

        return context.RequestServices
            .GetRequiredService<PeerController>()
            .EnqueueBroadcastAsync(controller => new RumorSender((IPeerMesh<HttpPeerClient>)controller, sender, id))
            .AsTask();
    }

    static Task PrintNeighborsAsync(HttpContext context)
    {
        var mesh = context.RequestServices.GetRequiredService<IPeerMesh<HttpPeerClient>>();
        var sb = new StringBuilder();

        foreach (var peer in mesh.Peers)
            sb.AppendLine(peer.ToString());

        return context.Response.WriteAsync(sb.ToString(), context.RequestAborted);
    }
}
