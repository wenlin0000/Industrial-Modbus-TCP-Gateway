using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging; // 確保有引入此命名空間
using Modbus;
using Serilog;
using Serilog.Events;
using System;
using System.IO;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);

string logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("System", LogEventLevel.Warning)
    .WriteTo.File(
        path: Path.Combine(logDirectory, "gateway-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30,
        fileSizeLimitBytes: 50 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        shared: true,
        flushToDiskInterval: TimeSpan.FromSeconds(3),
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

try
{
    Log.Information("=== 啟動 Industrial Modbus Gateway 背景服務 ===");

    var builder = Host.CreateApplicationBuilder(args);

    // 相容所有版本的 Serilog 掛載方式
    builder.Logging.ClearProviders();
    builder.Logging.AddSerilog(Log.Logger, dispose: true);

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "IndustrialModbusGatewayService";
    });

    builder.Services.AddHostedService<ModbusGatewayWorker>();

    var host = builder.Build();
    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "服務發生致命錯誤並意外終止！");
}
finally
{
    Log.CloseAndFlush();
}
