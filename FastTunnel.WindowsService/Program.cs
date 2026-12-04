using FastTunnel.Core.P2P;
using FastTunnel.Desktop;
using FastTunnel.WindowsService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Environment.CurrentDirectory = AppContext.BaseDirectory;
if (args is ["--remove-installed-firewall-rules"])
{
    Environment.ExitCode = WindowsTun.RemoveInstalledFirewallRules();
    return;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    ContentRootPath = AppContext.BaseDirectory,
    DisableDefaults = true,
});
builder.Services.AddWindowsService(options => options.ServiceName = MeshServiceProtocol.ServiceName);
builder.Services.AddHostedService<MeshWorker>();
await builder.Build().RunAsync();
