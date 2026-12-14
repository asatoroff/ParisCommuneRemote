using ParisCommune.Host;
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Paris Commune Remote Host");
builder.Services.AddSingleton<HostWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HostWorker>());
builder.Services.AddHostedService<RelayInboxWorker>();
builder.Services.AddHostedService<MobileControlApi>();
await builder.Build().RunAsync();
