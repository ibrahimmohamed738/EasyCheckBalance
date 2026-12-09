using easyCheckBalance;
using easyCheckBalance.Core;
using Serilog;


var builder = Host.CreateApplicationBuilder(args);

// Adding serilog 
Log.Logger = new LoggerConfiguration()
    .ReadFrom
    .Configuration(builder.Configuration)
    .CreateLogger();

var host = Host.CreateDefaultBuilder(args)
    .UseWindowsService(options =>
    {
        options.ServiceName = "Short Way Balance Check USSD App";
    })
    .UseSerilog()
    .ConfigureServices((hostContext, services) =>
    {
        services.AddHttpClient<DahabAPI>();
        services.AddSingleton<SmppAccountRepository>();
        services.AddSingleton<BlacklistStore>();
        services.AddHostedService<BlacklistRefresher>();
        services.AddSingleton<AntiAbuseGuard>();
        services.AddTransient<Responder>();
        services.AddTransient<Repository>();
        services.Configure<Config>(builder.Configuration.GetSection("Config"));
        services.AddHostedService<Worker>();
    })
    .Build();

try
{
    host.Run();
}
finally
{
    // Send any log events still buffered for Seq/file before the process exits.
    Log.CloseAndFlush();
}
