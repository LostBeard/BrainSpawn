using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.Web;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Chat;
using BrainSpawn.Web.Device;
using BrainSpawn.Web.Pages;
using BrainSpawn.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.Hub;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.RazorRenderer;
using SpawnDev.SpawnJS.WebWorkers;

// The same program runs in the page and in every worker; root components only render in the page.
var builder = SpawnJSAppBuilder.CreateDefault(args, out var JS);
if (JS.IsWindow && TabWayBack.Take(JS) is { } answer)
{
    SignedIn.Query = answer;
    builder.RootComponents.Add<SignedIn>("#app");
}
else builder.RootComponents.Add<App>("#app");
builder.Services.AddRazorRenderer();
builder.Services.AddWebWorkerService();
builder.Services.AddSingleton<LocalStore>();
builder.Services.AddSingleton<AppNav>();
builder.Services.AddSingleton<SidebarPins>();
builder.Services.AddSingleton<ThemeService>();
builder.Services.AddSingleton<Shortcuts>();
builder.Services.AddSingleton<DeviceCheck>();
builder.Services.AddSingleton<DesktopClient>();

// The models: loaded and run by the worker's copy of these services, asked by the page's.
builder.Services.AddSingleton(_ => new HttpClient { BaseAddress = new Uri(JS.AppBaseUri) });
builder.Services.AddSingleton(services => new HubModelSource(services.GetRequiredService<SpawnJSRuntime>(), services.GetRequiredService<HttpClient>()));
builder.Services.AddSingleton<IModelSource>(services => services.GetRequiredService<HubModelSource>());
const string NoExperts = "BrainSpawnNoExperts", AllExperts = "BrainSpawnAllExperts"; // the names of shared engines that never or always bring the popular experts ahead
builder.Services.AddSpawnDevAI(options =>
{
    ModelCatalogue.Register(options);
    if (!JS.IsWindow) options.PopularExpertsFrom = JS.Get<string?>("self.name")?.Split(' ')[0] switch { NoExperts => 2, AllExperts => 0, _ => options.PopularExpertsFrom };
});
builder.Services.AddSingleton<SpawnDev.AI.Server.IAiVideoEncoder, VideoFile>(); // for the worker
builder.Services.AddSingleton<DeviceFit>();
builder.Services.AddSingleton<WorkerEngine>();
builder.Services.AddSingleton<DesktopEngine>();
builder.Services.AddSingleton<IEngine>(services => services.GetRequiredService<DesktopClient>().Available ? services.GetRequiredService<DesktopEngine>() : services.GetRequiredService<WorkerEngine>());
builder.Services.AddSingleton<IHive>(services => services.GetRequiredService<DesktopClient>().Available ? ActivatorUtilities.CreateInstance<DesktopHive>(services) : ActivatorUtilities.CreateInstance<PageHive>(services));
builder.Services.AddSingleton<BrainClient>();
builder.Services.AddSingleton<IWorkshop>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : new BrowserWorkshop(services.GetRequiredService<WorkerEngine>()) { Elsewhere = device => ((PageHive)services.GetRequiredService<IHive>()).MakerOn(device) });
builder.Services.AddSingleton(services => new Library(services.GetRequiredService<IWorkshop>(), services.GetRequiredService<IEngine>(), services.GetRequiredService<BrainClient>));
builder.Services.AddSingleton<Classroom>();
builder.Services.AddSingleton<HubSearch>();
builder.Services.AddSingleton<Favorites>();
builder.Services.AddSingleton<Translator>();
builder.Services.AddSingleton<Transcriber>();
builder.Services.AddSingleton<Kitchen>();
builder.Services.AddSingleton<ChatStore>();
builder.Services.AddSingleton<ChatImport>();
builder.Services.AddSingleton<FileShelf>();
builder.Services.AddSingleton<PictureShelf>();
builder.Services.AddSingleton<BackupDesk>();
builder.Services.AddSingleton<ProjectList>();
builder.Services.AddSingleton<IAssistantStore>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : new BrowserAssistants());
builder.Services.AddSingleton<AssistantList>();
builder.Services.AddSingleton<IMemoryStore>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : new BrowserMemories());
builder.Services.AddSingleton<MemoryBook>();
builder.Services.AddSingleton<ISkillStore>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : new BrowserSkills());
builder.Services.AddSingleton<SkillList>();
builder.Services.AddSingleton<SkillFinder>();
builder.Services.AddSingleton<FileFinder>();
builder.Services.AddSingleton<TaskList>();
builder.Services.AddSingleton<WayBack>();
builder.Services.AddSingleton<TabWayBack>();
builder.Services.AddSingleton<IToolServers>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop
    ? desktop : new McpTools(new BrowserToolServers(), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, programs: false, Console.WriteLine, WayBackHere(services)));
builder.Services.AddSingleton<IProviders>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : new Providers(new BrowserProviders(), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }));
builder.Services.AddSingleton<IWebSearch>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : services.GetRequiredService<HiveWeb>());
builder.Services.AddSingleton<IWebPages>(services => services.GetRequiredService<DesktopClient>() is { Available: true } desktop ? desktop : services.GetRequiredService<HiveWeb>());
builder.Services.AddSingleton(services => new HiveWeb(services.GetRequiredService<IHive>, new WebSearch(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, new BrowserSearch(services.GetRequiredService<LocalStore>()))));
builder.Services.AddSingleton<IToolBox>(services => new AllTools(new OwnTools(TimeProvider.System, services.GetRequiredService<Library>(), new Wikipedia(new HttpClient(), services.GetRequiredService<SpawnDev.SpawnJS.SpawnJSRuntime>().Get<string?>("navigator.language")), services.GetRequiredService<IWebPages>(), services.GetRequiredService<IWebSearch>(), user: true, code: services.GetRequiredService<CodeWorker>()), services.GetRequiredService<IToolServers>()));
builder.Services.AddSingleton<CodeWorker>();
builder.Services.AddSingleton<ICodeRunner>(services => services.GetRequiredService<CodeWorker>());
builder.Services.AddSingleton<Coaching>();
builder.Services.AddSingleton<ChatSettings>();
builder.Services.AddSingleton<ChatSession>();
builder.Services.AddSingleton<Reader>();
builder.Services.AddSingleton<NewerPage>();
builder.Services.AddSingleton<StayAwake>();
builder.Services.AddSingleton<InstallApp>();
builder.Services.AddSingleton<LocalFiles>();
builder.Services.AddSingleton<Dictation>();

static WayBack WayBackHere(IServiceProvider services)
{
    services.GetRequiredService<TabWayBack>(); // listens from now on
    return services.GetRequiredService<WayBack>();
}

if (JS.IsWindow) Console.WriteLine($"[brainspawn] {BuildInfo.Summary}; {BuildInfo.Libraries}");
var app = builder.Build();
if (JS.IsWindow && Asked("worker=dedicated"))
{
    app.Services.GetRequiredService<AiWorkerClient>().PreferSharedWorker = false;
    Console.WriteLine("[brainspawn] ?worker=dedicated: this tab has an engine of its own");
}
foreach (var (what, name, does) in new[] { ("experts=off", NoExperts, "not loaded ahead"), ("experts=on", AllExperts, "loaded ahead, however little room there is") })
{
    if (!JS.IsWindow || !Asked(what)) continue;
    app.Services.GetRequiredService<AiWorkerClient>().SharedWorkerName = name;
    Console.WriteLine(Asked("worker=dedicated") ? $"[brainspawn] ?{what} does nothing together with ?worker=dedicated" : $"[brainspawn] ?{what}: the experts that most texts use are {does}. Close the other tabs of BrainSpawn: they have an engine of their own");
}
if (JS.IsWindow && app.Services.GetRequiredService<AiWorkerClient>() is { } shared)
{
    shared.SharedWorkerName = BrainSpawn.Web.Chat.Underway.NameOf(shared.SharedWorkerName);
    shared.OnDeviceGone += BrainSpawn.Web.Chat.Underway.LeaveEngine;
}
if (JS.IsWindow && Asked("times=on"))
{
    Times.Wanted = true;
    Console.WriteLine("[brainspawn] ?times=on: the console tells where the time of each answer goes");
}
if (JS.IsWindow && Asked("warm=off"))
{
    app.Services.GetRequiredService<ChatSession>().WarmsUp = false;
    Console.WriteLine("[brainspawn] ?warm=off: a model is loaded with the first question, not before");
}
if (JS.IsWindow) ForgetQuery();
await app.RunAsync();

// The links in here are "#/models" and the like, and to the browser that is another page as long as something stands before the "#", as in links from social media: the first click would load the app again, and
// a message that is not sent yet or an answer under way would be gone. What the address asks for has been read by now, and holds until the page is loaded again.
void ForgetQuery()
{
    using var window = JS.Get<SpawnDev.SpawnJS.JSObjects.Window>("window");
    using var location = window.Location;
    if (string.IsNullOrEmpty(location.Search)) return;
    using var history = window.History;
    history.ReplaceState(null!, "", location.PathName + location.Hash);
}

// For measurements only, so they are no settings: ?worker=dedicated (every tab then loads a model of its own), ?experts=off or on, ?times=on, and ?warm=off in the address.
bool Asked(string what)
{
    using var window = JS.Get<SpawnDev.SpawnJS.JSObjects.Window>("window");
    using var location = window.Location;
    return location.Search is { } query && query.TrimStart('?').Split('&').Contains(what);
}
