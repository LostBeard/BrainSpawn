using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>
/// Shows a GLB file on a canvas with three.js (wwwroot/three), which is loaded when the first one is opened. It turns once by itself, and then draws only when somebody moves it.
/// </summary>
public sealed class ObjectScene : IDisposable
{
    const double Nearest = 0.8, Farthest = 5, TurnsPerSecond = 0.08;

    static Task<SpawnJSObjectReference[]>? _library;

    readonly SpawnJSRuntime _js;
    readonly HTMLCanvasElement _canvas;
    readonly List<IDisposable> _ours = [];
    readonly ActionCallback<double> _onFrame;
    readonly ActionCallback _onResize;
    readonly ResizeObserver _sizes;
    SpawnJSObjectReference _scene = null!, _camera = null!, _place = null!, _turned = null!, _renderer = null!;
    double _yaw = 0.6, _pitch = 0.35, _away = 1.8, _left, _last;
    (double X, double Y)? _held;
    bool _asked, _gone;

    public int Triangles { get; private set; }

    /// <param name="canvas">Is disposed with the scene.</param>
    /// <param name="address">Of the file.</param>
    public static async Task<ObjectScene> OpenAsync(SpawnJSRuntime js, HTMLCanvasElement canvas, string address)
    {
        var scene = new ObjectScene(js, canvas);
        try { await scene.LoadAsync(address); }
        catch { scene.Dispose(); throw; }
        return scene;
    }

    ObjectScene(SpawnJSRuntime js, HTMLCanvasElement canvas)
    {
        (_js, _canvas) = (js, canvas);
        _onFrame = new(OnFrame);
        _onResize = new(Ask);
        _sizes = new(_onResize);
    }

    static async Task<SpawnJSObjectReference[]> LoadLibraryAsync(SpawnJSRuntime js)
    {
        var home = js.Get<string>("document.baseURI");
        return await Task.WhenAll(new[] { "three.module.min.js", "addons/loaders/GLTFLoader.js", "addons/environments/RoomEnvironment.js" }.Select(file => js.Import<SpawnJSObjectReference>(new Uri(new Uri(home), "three/" + file).ToString())!));
    }

    async Task LoadAsync(string address)
    {
        SpawnJSObjectReference[] parts;
        try { parts = await (_library ??= LoadLibraryAsync(_js)); }
        catch { _library = null; throw; } // perhaps it works the next time
        var (three, loaders, rooms) = (parts[0], parts[1], parts[2]);

        using var answer = await _js.Fetch(address);
        if (!answer.Ok) throw new IOException($"its file could not be read ({answer.Status}).");
        using var file = await answer.ArrayBuffer();
        using var loader = loaders.New("GLTFLoader");
        using var read = await loader.CallAsync<ArrayBuffer, string, SpawnJSObjectReference>("parseAsync", file, "");
        if (_gone) return;

        _renderer = Keep(three.New("WebGLRenderer", new { canvas = _canvas, antialias = true, alpha = true }));
        _renderer.Set("toneMapping", three.Get<int>("ACESFilmicToneMapping"));
        _renderer.Set("toneMappingExposure", 1.05);
        _renderer.Set("shadowMap.enabled", true);
        _renderer.Set("shadowMap.type", three.Get<int>("PCFSoftShadowMap"));

        // The light of a room, from all sides.
        _scene = Keep(three.New("Scene"));
        using (var prepare = three.New("PMREMGenerator", _renderer))
        using (var room = rooms.New("RoomEnvironment"))
        using (var light = prepare.Call<SpawnJSObjectReference, double, SpawnJSObjectReference>("fromScene", room, 0.04))
        {
            _scene.Set("environment", light.Get("texture"));
            prepare.CallVoid("dispose");
        }

        // The object, in the middle and one unit large, whatever its size is.
        using var model = read.Get<SpawnJSObjectReference>("scene");
        using var each = new ActionCallback<SpawnJSObjectReference>(part =>
        {
            using (part)
            {
                if (!part.Get<bool?>("isMesh").GetValueOrDefault()) return;
                part.Set("castShadow", true);
                part.Set("receiveShadow", true);
                Triangles += (part.Get<int?>("geometry.index.count") ?? part.Get<int>("geometry.attributes.position.count")) / 3;
            }
        });
        model.CallVoid("traverse", each);
        using var box = three.New("Box3");
        box.CallVoid("setFromObject", model);
        using var size = three.New("Vector3");
        using var middle = three.New("Vector3");
        box.CallVoid("getSize", size);
        box.CallVoid("getCenter", middle);
        var scale = 1 / Math.Max(1e-6, Math.Max(size.Get<double>("x"), Math.Max(size.Get<double>("y"), size.Get<double>("z"))));
        using var holder = three.New("Group");
        holder.CallVoid("scale.setScalar", scale);
        holder.CallVoid("position.set", -scale * middle.Get<double>("x"), -scale * middle.Get<double>("y"), -scale * middle.Get<double>("z"));
        holder.CallVoid("add", model);
        _turned = Keep(three.New("Group"));
        _turned.CallVoid("add", holder);
        _scene.CallVoid("add", _turned);

        // Its shadow on the ground.
        using var plane = three.New("PlaneGeometry", 12, 12);
        using var dark = three.New("ShadowMaterial", new { opacity = 0.38 });
        using var ground = three.New("Mesh", plane, dark);
        ground.Set("rotation.x", -Math.PI / 2);
        ground.Set("position.y", -size.Get<double>("y") * scale / 2 - 0.002);
        ground.Set("receiveShadow", true);
        _scene.CallVoid("add", ground);
        using var sun = three.New("DirectionalLight", 0xffffff, 2.3);
        sun.CallVoid("position.set", 1.4, 2.6, 1.8);
        sun.Set("castShadow", true);
        sun.CallVoid("shadow.mapSize.set", 2048, 2048);
        sun.Set("shadow.bias", -0.0004);
        sun.Set("shadow.normalBias", 0.004);
        foreach (var (side, at) in new[] { ("left", -1.2), ("right", 1.2), ("top", 1.2), ("bottom", -1.2), ("near", 0.1), ("far", 8) }) sun.Set("shadow.camera." + side, at);
        _scene.CallVoid("add", sun);

        _camera = Keep(three.New("PerspectiveCamera", 46, 1, 0.05, 60));
        _place = Keep(_camera.Get<SpawnJSObjectReference>("position"));
        _canvas.OnPointerDown += OnDown;
        _canvas.OnPointerMove += OnMove;
        _canvas.OnPointerUp += OnUp;
        _canvas.OnPointerCancel += OnUp;
        _canvas.OnWheel += OnWheel;
        _canvas.OnKeyDown += OnKey;
        _sizes.Observe(_canvas);
        using var still = _js.Call<string, MediaQueryList>("matchMedia", "(prefers-reduced-motion: reduce)");
        _left = still.Matches ? 0 : 2 * Math.PI;
        Ask();
    }

    SpawnJSObjectReference Keep(SpawnJSObjectReference one)
    {
        _ours.Add(one);
        return one;
    }

    /// <summary>Draws it soon.</summary>
    void Ask()
    {
        if (_asked || _gone) return;
        _asked = true;
        _js.CallVoid("requestAnimationFrame", _onFrame);
    }

    void OnFrame(double now)
    {
        _asked = false;
        if (_gone) return;
        var (width, height, dots) = (_canvas.ClientWidth, _canvas.ClientHeight, Math.Min(_js.Get<double>("devicePixelRatio"), 2));
        if (width < 1 || height < 1) return;
        if (_canvas.Width != (int)(width * dots) || _canvas.Height != (int)(height * dots))
        {
            _renderer.CallVoid("setPixelRatio", dots);
            _renderer.CallVoid("setSize", width, height, false);
            _camera.Set("aspect", (double)width / height);
            _camera.CallVoid("updateProjectionMatrix");
        }
        if (_left > 0)
        {
            var turn = Math.Min(_left, Math.Clamp((now - _last) / 1000, 0, 0.1) * TurnsPerSecond * 2 * Math.PI);
            (_yaw, _left) = (_yaw + turn, _left - turn);
            Ask();
        }
        _last = now;
        _turned.Set("rotation.y", _yaw);
        var away = _away / Math.Min(1, (double)width / height); // on a tall canvas its sides would be cut off
        _place.CallVoid("set", 0, away * Math.Sin(_pitch), away * Math.Cos(_pitch));
        _camera.CallVoid("lookAt", 0, 0, 0);
        _renderer.CallVoid("render", _scene, _camera);
    }

    void Turn(double yaw, double pitch)
    {
        (_yaw, _pitch, _left) = (_yaw + yaw, Math.Clamp(_pitch + pitch, -1.5, 1.5), 0);
        Ask();
    }

    /// <param name="by">Below 1: nearer.</param>
    public void Zoom(double by)
    {
        _away = Math.Clamp(_away * by, Nearest, Farthest);
        Ask();
    }

    void OnDown(PointerEvent e)
    {
        (_held, _left) = ((e.ClientX, e.ClientY), 0);
        _canvas.SetPointerCapture((int)e.PointerId);
    }

    void OnMove(PointerEvent e)
    {
        if (_held is not { } from) return;
        Turn((e.ClientX - from.X) * 0.01, (e.ClientY - from.Y) * 0.01);
        _held = (e.ClientX, e.ClientY);
    }

    void OnUp(PointerEvent e) => _held = null;

    void OnWheel(WheelEvent e)
    {
        e.PreventDefault();
        Zoom(e.DeltaY > 0 ? 1.1 : 0.9);
    }

    void OnKey(KeyboardEvent e)
    {
        const double step = 0.15;
        switch (e.Key)
        {
            case "ArrowLeft": Turn(-step, 0); break;
            case "ArrowRight": Turn(step, 0); break;
            case "ArrowUp": Turn(0, -step); break;
            case "ArrowDown": Turn(0, step); break;
            case "+": Zoom(0.9); break;
            case "-": Zoom(1.1); break;
            default: return;
        }
        e.PreventDefault();
    }

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        _canvas.OnPointerDown -= OnDown;
        _canvas.OnPointerMove -= OnMove;
        _canvas.OnPointerUp -= OnUp;
        _canvas.OnPointerCancel -= OnUp;
        _canvas.OnWheel -= OnWheel;
        _canvas.OnKeyDown -= OnKey;
        _sizes.Disconnect();
        _sizes.Dispose();
        _onResize.Dispose();
        _onFrame.Dispose();
        if (_renderer is not null)
        {
            _renderer.CallVoid("dispose");
            _renderer.CallVoid("forceContextLoss"); // its memory on the chip is free at once, and not when the browser gets to it
        }
        foreach (var one in _ours) one.Dispose();
        _canvas.Dispose();
    }
}
