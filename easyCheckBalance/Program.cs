using easyCheckBalance;
using easyCheckBalance.Core;
using Serilog;


var builder = Host.CreateApplicationBuilder(args);

// Serilog's own problems (e.g. Seq unreachable, sink not loaded) go to logs/serilog-selflog.txt.
var selfLogDir = Path.Combine(AppContext.BaseDirectory, "logs");
Directory.CreateDirectory(selfLogDir);
var selfLogWriter = TextWriter.Synchronized(new StreamWriter(Path.Combine(selfLogDir, "serilog-selflog.txt"), append: true) { AutoFlush = true });
Serilog.Debugging.SelfLog.Enable(selfLogWriter);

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
        services.AddSingleton<StatisticsRecorder>();
        services.AddHostedService<StatisticsWriter>();
        services.AddHostedService<SessionSweeper>();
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
