using System.Reflection;
using Justina.Api.Features.Leads;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;

namespace Justina.UnitTests.Leads;

public sealed class LeadCrmRealtimePublisherTests
{
    [Fact]
    public async Task Realtime_refresh_targets_only_internal_group_without_lead_data()
    {
        var probe = new RealtimeProbe();
        var hub = DispatchProxy.Create<IHubContext<LeadCrmHub>, RealtimeProxy>();
        ((RealtimeProxy)(object)hub).Probe = probe;
        var publisher = new LeadCrmRealtimePublisher(hub, NullLogger<LeadCrmRealtimePublisher>.Instance);

        await publisher.PublishChangedAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LeadCrmHub.InternalGroup, probe.Group);
        Assert.Equal("crmChanged", probe.Method);
        Assert.Empty(probe.Arguments!);
    }

    public sealed class RealtimeProbe
    {
        public string? Group { get; set; }
        public string? Method { get; set; }
        public object?[]? Arguments { get; set; }
    }

    public class RealtimeProxy : DispatchProxy
    {
        public RealtimeProbe Probe { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case "get_Clients":
                    var clients = Create<IHubClients, RealtimeProxy>();
                    ((RealtimeProxy)(object)clients).Probe = Probe;
                    return clients;
                case "Group":
                    Probe.Group = (string)args![0]!;
                    var group = Create<IClientProxy, RealtimeProxy>();
                    ((RealtimeProxy)(object)group).Probe = Probe;
                    return group;
                case "SendCoreAsync":
                    Probe.Method = (string)args![0]!;
                    Probe.Arguments = (object?[])args[1]!;
                    return Task.CompletedTask;
                default:
                    throw new InvalidOperationException($"Unexpected SignalR call: {targetMethod.Name}");
            }
        }
    }
}
