using ParisCommune.Relay;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Paris Commune Remote Relay");
builder.Services.AddHostedService<RelayWorker>();
await builder.Build().RunAsync();
