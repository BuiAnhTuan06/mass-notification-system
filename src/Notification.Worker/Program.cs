using Notification.Worker.Extensions;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddNotificationWorkerServices(builder.Configuration);

IHost host = builder.Build();
await host.RunAsync();
