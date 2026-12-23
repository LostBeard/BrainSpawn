using BrainSpawn.Web;
using BrainSpawn.Web.Device;
using BrainSpawn.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.RazorRenderer;
using SpawnDev.SpawnJS.WebWorkers;

// The same program runs in the page and in every worker; root components only render in the page.
var builder = SpawnJSAppBuilder.CreateDefault(args, out var JS);
builder.RootComponents.Add<App>("#app");
builder.Services.AddRazorRenderer();
builder.Services.AddWebWorkerService();
builder.Services.AddSingleton<LocalStore>();
builder.Services.AddSingleton<AppNav>();
builder.Services.AddSingleton<ThemeService>();
builder.Services.AddSingleton<DeviceCheck>();
builder.Services.AddSingleton<DesktopClient>();

// TRIAL: the in-browser AI server of SpawnDev.AI.
builder.Services.AddSingleton(sp => new HttpClient { BaseAddress = new Uri(JS.AppBaseUri) });
builder.Services.AddSingleton(sp => new SpawnDev.ILGPU.ML.Hub.HubModelSource(sp.GetRequiredService<SpawnJSRuntime>(), sp.GetRequiredService<HttpClient>()));
builder.Services.AddSingleton<SpawnDev.ILGPU.ML.Hub.IModelSource>(sp => sp.GetRequiredService<SpawnDev.ILGPU.ML.Hub.HubModelSource>());
SpawnDev.AI.Server.SpawnDevAiServiceCollectionExtensions.AddSpawnDevAI(builder.Services, o =>
{
    o.MaxSeqLen = 2048;
    o.Models.Add(new("smollm2:360m-instruct-q8_0", "HuggingFaceTB/SmolLM2-360M-Instruct-GGUF", "smollm2-360m-instruct-q8_0.gguf", ApproxSizeBytes: 386_404_992, Description: "trial"));
});

if (JS.IsWindow) Console.WriteLine($"[brainspawn] {BuildInfo.Summary}; {BuildInfo.Libraries}");
await builder.Build().RunAsync();
