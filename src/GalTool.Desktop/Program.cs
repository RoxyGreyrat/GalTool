using GalTool.Core.Services.Metadata;
using System.Text.Json;
using GalTool.Core.Data;
using GalTool.Core.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace GalTool.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var dataDir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data")).FullName;
        var devUrl = Environment.GetEnvironmentVariable("GALTOOL_DEV_URL");
        Uri? dev = !string.IsNullOrWhiteSpace(devUrl) ? new Uri(devUrl, UriKind.Absolute)
            : args.Contains("--dev") ? new Uri("http://localhost:5173") : null;

        using var form = new MainForm(dataDir);
        var app = BuildHost(dataDir, dev, form);
        try
        {
            Task.Run(() => app.StartAsync()).GetAwaiter().GetResult();
            var server = app.Services.GetRequiredService<IServer>();
            var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            form.StartUrl = dev ?? new Uri(address + "/");
            Application.Run(form);
        }
        finally
        {
            Task.Run(async () =>
            {
                try
                {
                    await app.StopAsync();
                    app.Services.GetRequiredService<ProcessTreeTracker>().FlushAll();
                }
                finally { await app.DisposeAsync(); }
            }).GetAwaiter().GetResult();
        }
    }

    internal static WebApplication BuildHost(string dataDir, Uri? dev, MainForm form)
    {
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, WebRootPath = webRoot
        });
        builder.WebHost.UseUrls(dev is null ? "http://127.0.0.1:0" : "http://127.0.0.1:19527");
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.PropertyNamingPolicy = JsonSerializerOptions.Web.PropertyNamingPolicy);
        builder.Services.AddSingleton(new GalToolDb(dataDir));
        builder.Services.AddSingleton<EngineDetector>();
        builder.Services.AddSingleton<LibraryScanner>();
        builder.Services.AddSingleton<ProcessTreeTracker>();
        builder.Services.AddSingleton<GameLauncher>();
        builder.Services.AddSingleton<RulePackService>();
        builder.Services.AddSingleton<UnpackService>();
        builder.Services.AddSingleton<MoeShelfImporter>();
        builder.Services.AddSingleton<MetadataHttpClient>();
        builder.Services.AddSingleton<VndbClient>();
        builder.Services.AddSingleton<BangumiClient>();
        builder.Services.AddSingleton<YmgalClient>();
        builder.Services.AddSingleton<CngalClient>();
        builder.Services.AddSingleton<MetadataService>();
        builder.Services.AddSingleton(new GameImages(dataDir));

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var origin = request.Headers.Origin.ToString();
            var local = $"http://127.0.0.1:{context.Connection.LocalPort}";
            if (request.Host.Host is not ("127.0.0.1" or "localhost")
                || (origin.Length != 0 && origin != local && origin != dev?.GetLeftPart(UriPartial.Authority)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.XFrameOptions = "DENY";
            try { await next(context); }
            catch (Exception ex) when (!context.Response.HasStarted && ex is ArgumentException
                or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                context.Response.StatusCode = ex is FileNotFoundException or DirectoryNotFoundException ? 404 : 400;
                await context.Response.WriteAsJsonAsync(new { error = ex.Message });
            }
        });

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        app.MapGalToolApi(form, dev is null ? "normal" : "dev");
        app.MapFallback("/{**path}", async context =>
        {
            var index = Path.Combine(webRoot, "index.html");
            if (context.Request.Path.StartsWithSegments("/api") || !File.Exists(index)
                || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(index);
        });
        return app;
    }
}
