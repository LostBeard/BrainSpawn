using System.Diagnostics;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;
using SpawnDev.SpawnJS.WebWorkers;

namespace BrainSpawn.Web.Device;

public sealed partial class DeviceCheck
{
    (StepState, string) Browser()
    {
        using var window = _js.Get<Window>("window");
        using var navigator = new Navigator();
        using var screen = window.Screen;
        var memory = _js.Get<float?>("navigator.deviceMemory");
        var lines = new List<string>
        {
            navigator.UserAgent,
            $"{navigator.HardwareConcurrency ?? 0} processor threads" + (memory is { } gb ? $", {gb:0.##} GB of memory or more" : ", memory size not reported"),
            $"Screen {screen.Width} x {screen.Height}, touch points {navigator.MaxTouchPoints}",
            $"Secure page: {YesNo(window.IsSecureContext)}, isolated for threads: {YesNo(window.CrossOriginIsolated == true)}",
        };
        return (StepState.Passed, string.Join('\n', lines));
    }

    /// <summary>Starts a second copy of the app in a worker, as the browser's Brain will run, and lets it compute.</summary>
    async Task<(StepState, string)> WorkerAsync()
    {
        var shared = $"Shared worker (one for all tabs): {(_workers.SharedWebWorkerSupported ? "available" : "not in this browser")}";
        if (!_workers.WebWorkerSupported) return (StepState.Missing, shared);
        var watch = Stopwatch.StartNew();
        using var worker = await _workers.GetWebWorker() ?? throw new InvalidOperationException("The browser didn't start a worker.");
        var answer = await worker.Run(() => SumInWorker(100_000));
        var time = Ms(watch);
        if (answer != "DedicatedWorkerGlobalScope 5000050000") throw new InvalidOperationException($"The worker answered '{answer}'.");
        return (StepState.Passed, $".NET started in a worker and answered in {time}\n{shared}");
    }

    static string SumInWorker(int count)
    {
        long sum = 0;
        for (var i = 1; i <= count; i++) sum += i;
        return $"{SpawnJSRuntime.Instance.GlobalScopeName} {sum}";
    }

    async Task<(StepState, string)> GpuAsync()
    {
        using var adapter = await AdapterAsync();
        if (adapter is null) return (StepState.Missing, NoGpu());
        using var info = adapter.Info;
        using var limits = adapter.Limits;
        using var features = adapter.Features;
        var name = string.Join(' ', new[] { info.Vendor, info.Architecture, info.Device, info.Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var lines = new List<string>
        {
            name.Length > 0 ? name : "The browser doesn't say which graphics card",
            $"Largest buffer {Size(limits.MaxBufferSize ?? 0)}, largest binding {Size(limits.MaxStorageBufferBindingSize ?? 0)}, {limits.MaxStorageBuffersPerShaderStage} storage buffers a shader",
            $"16-bit floats: {YesNo(features.Has("shader-f16"))}, subgroups: {YesNo(features.Has("subgroups"))}",
        };
        return (StepState.Passed, string.Join('\n', lines));
    }

    string NoGpu() => _js.Get<SpawnJSObject?>("navigator.gpu") is null ? "This browser has no WebGPU." : "This browser has WebGPU, but offers no graphics chip for it.";

    async Task<GPUAdapter?> AdapterAsync()
    {
        using var navigator = new Navigator();
        using var gpu = navigator.Gpu;
        return gpu is null ? null : await gpu.RequestAdapter();
    }

    /// <summary>Runs a real compute shader and checks every number it returns.</summary>
    async Task<(StepState, string)> ComputeAsync()
    {
        using var adapter = await AdapterAsync();
        if (adapter is null) return (StepState.Missing, NoGpu());
        const int count = 65536, bytes = count * 4;
        var watch = Stopwatch.StartNew();
        using var device = await adapter.RequestDevice();
        try
        {
            using var module = device.CreateShaderModule(new GPUShaderModuleDescriptor
            {
                Code = """
                    @group(0) @binding(0) var<storage, read_write> data: array<u32>;
                    @compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id: vec3u) { data[id.x] = id.x * id.x + 7u; }
                    """,
            });
            using var pipeline = await device.CreateComputePipelineAsync(new GPUComputePipelineDescriptor
            {
                Layout = "auto",
                Compute = new GPUProgrammableStage { Module = module, EntryPoint = "main" },
            });
            using var data = device.CreateBuffer(new GPUBufferDescriptor { Size = bytes, Usage = GPUBufferUsage.Storage | GPUBufferUsage.CopySrc });
            using var read = device.CreateBuffer(new GPUBufferDescriptor { Size = bytes, Usage = GPUBufferUsage.MapRead | GPUBufferUsage.CopyDst });
            using var layout = pipeline.GetBindGroupLayout(0);
            using var group = device.CreateBindGroup(new GPUBindGroupDescriptor
            {
                Layout = layout,
                Entries = [new GPUBindGroupEntry { Binding = 0, Resource = new GPUBufferBinding { Buffer = data } }],
            });
            using var encoder = device.CreateCommandEncoder();
            using (var pass = encoder.BeginComputePass())
            {
                pass.SetPipeline(pipeline);
                pass.SetBindGroup(0, group);
                pass.DispatchWorkgroups(count / 64);
                pass.End();
            }
            encoder.CopyBufferToBuffer(data, read, bytes);
            using var commands = encoder.Finish();
            using var queue = device.Queue;
            queue.Submit([commands]);
            await read.MapAsync(GPUMapMode.Read);
            using var range = read.GetMappedRange();
            using var numbers = new Uint32Array(range);
            var values = numbers.ToArray();
            read.Unmap();
            for (uint i = 0; i < count; i++)
                if (values[i] != unchecked(i * i + 7)) return (StepState.Failed, $"Wrong answer: number {i} came back as {values[i]}, not {unchecked(i * i + 7)}.");
            return (StepState.Passed, $"{count:N0} numbers computed and checked in {Ms(watch)}");
        }
        finally { device.Destroy(); }
    }

    (StepState, string) WebGl()
    {
        if (!OffscreenCanvas.Supported) return (StepState.Missing, "This browser doesn't support background canvases.");
        using var canvas = new OffscreenCanvas(16, 16);
        using var context = canvas.JSRef!.Call<string, SpawnJSObject?>("getContext", "webgl2");
        return context is null
            ? (StepState.Missing, "This browser doesn't support WebGL 2.")
            : (StepState.Passed, "Available as a fallback");
    }

    /// <summary>The browser's own figure is of no use: Chrome says 10 GB everywhere, on purpose. What can be reserved is there.</summary>
    static async Task<string> RoomAsync()
    {
        foreach (var gigabytes in new[] { 100, 50, 20, 10, 5, 2, 1 })
            if (await Brain.Room.FitsAsync(gigabytes * 1_000_000_000L)) return $"Room for {gigabytes} GB or more";
        return "Room for less than 1 GB";
    }

    /// <summary>Writes and reads back a file where models will be kept. The bytes stay in the browser, never in .NET memory.</summary>
    async Task<(StepState, string)> StorageAsync()
    {
        const int megabytes = 32;
        const string name = "brainspawn-device-check.bin";
        using var navigator = new Navigator();
        using var storage = navigator.Storage;
        var space = $"{await RoomAsync()}, protected from clean-up: {YesNo(await storage.Persisted())}";
        using var folder = await Chat.SiteFiles.RootAsync();
        try
        {
            using var file = await folder.GetFileHandle(name, true);
            using var block = new Uint8Array(1 << 20);
            using (block.Fill(0x5A)) { }
            var write = Stopwatch.StartNew();
            using (var stream = await file.CreateWritable())
            {
                for (var i = 0; i < megabytes; i++) await stream.Write(block);
                await stream.Close();
            }
            write.Stop();
            var read = Stopwatch.StartNew();
            using var saved = await file.GetFile();
            using var buffer = await saved.ArrayBuffer();
            read.Stop();
            using var view = new Uint8Array(buffer);
            if (view.Length != megabytes << 20 || view.JSRef!.Get<int>(view.Length - 1) != 0x5A) return (StepState.Failed, Join(space, "The file wasn't the same when it was read back."));
            return (StepState.Passed, Join(space, $"Wrote {megabytes} MB in {Ms(write)}, read it in {Ms(read)}"));
        }
        finally
        {
            try { await folder.RemoveEntry(name); } catch (Exception) { } // it may not have been created
        }
    }

    /// <summary>
    /// Connects two peers inside this page and sends a message, the way hive devices will talk. Browsers hide local addresses behind .local names, and
    /// some systems do not resolve those. Measured on BrowserStack's Macs, 2026-12-23: two peers there do not meet, also not with a STUN server (ours or
    /// Google's, over IPv4), because their router does not lead back inside. Only a relay (TURN) joins them, which the hive has and this page does not.
    /// So no connection here proves nothing about a hive.
    /// </summary>
    async Task<(StepState, string)> WebRtcAsync()
    {
        if (_js.Get<SpawnJSObject?>("RTCPeerConnection") is null) return (StepState.Missing, "This browser doesn't support WebRTC.");
        var watch = Stopwatch.StartNew();
        using var a = new RTCPeerConnection();
        using var b = new RTCPeerConnection();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        RTCDataChannel? incoming = null;
        void FromA(RTCPeerConnectionEvent e) => Relay(e, b);
        void FromB(RTCPeerConnectionEvent e) => Relay(e, a);
        void OnMessage(MessageEvent e) => received.TrySetResult(e.GetData<string>());
        void OnChannel(RTCDataChannelEvent e) { incoming = e.Channel; incoming.OnMessage += OnMessage; }
        using var channel = a.CreateDataChannel("check");
        void OnOpen(RTCDataChannelEvent e) => channel.Send("hello");
        a.OnIceCandidate += FromA;
        b.OnIceCandidate += FromB;
        b.OnDataChannel += OnChannel;
        channel.OnOpen += OnOpen;
        try
        {
            var offer = await a.CreateOffer();
            await a.SetLocalDescription(offer);
            await b.SetRemoteDescription(offer);
            var answer = await b.CreateAnswer();
            await b.SetLocalDescription(answer);
            await a.SetRemoteDescription(answer);
            var text = await received.Task.WaitAsync(TimeSpan.FromSeconds(12));
            return text == "hello" ? (StepState.Passed, $"Two peers connected and exchanged a message in {Ms(watch)}") : (StepState.Failed, $"The message arrived as '{text}'.");
        }
        catch (TimeoutException)
        {
            return (StepState.Unclear, "Two test connections on this page couldn't find each other. That can happen if the system hides local addresses. A hive can use a server instead, which this check doesn't test.");
        }
        finally
        {
            a.OnIceCandidate -= FromA;
            b.OnIceCandidate -= FromB;
            b.OnDataChannel -= OnChannel;
            channel.OnOpen -= OnOpen;
            if (incoming is not null) { incoming.OnMessage -= OnMessage; incoming.Dispose(); }
            a.Close();
            b.Close();
        }

        static void Relay(RTCPeerConnectionEvent e, RTCPeerConnection to)
        {
            using var candidate = e.Candidate;
            if (candidate is not null) _ = to.AddIceCandidate(candidate);
        }
    }

    /// <summary>
    /// Takes graphics memory in blocks and writes to each, up to 4 GB (or the megabytes in localStorage "brainspawn.gpumemory.limit", for a
    /// machine that should not be filled: the tests set it). The amount held is saved after every block: if the system closes the
    /// page, the next visit shows how far it got.
    /// </summary>
    async Task<(StepState, string)> GpuMemoryAsync(CheckStep step)
    {
        var limit = int.TryParse(_store.Get("brainspawn.gpumemory.limit"), out var megabytes) ? (long)megabytes << 20 : 4L << 30;
        using var adapter = await AdapterAsync();
        if (adapter is null) return (StepState.Missing, NoGpu());
        using var device = await adapter.RequestDevice();
        using var queue = device.Queue;
        var blocks = new List<GPUBuffer>();
        const long block = 128L << 20;
        long held = 0;
        try
        {
            while (held < limit)
            {
                step.Detail = $"Holding {Size(held)}, asking for {Size(block)} more";
                Save();
                await Task.Delay(30);
                device.PushErrorScope(GPUErrorFilter.OutOfMemory);
                var buffer = device.CreateBuffer(new GPUBufferDescriptor { Size = (ulong)block, Usage = GPUBufferUsage.Storage | GPUBufferUsage.CopyDst });
                blocks.Add(buffer);
                using (var encoder = device.CreateCommandEncoder())
                {
                    encoder.ClearBuffer(buffer);
                    using var commands = encoder.Finish();
                    queue.Submit([commands]);
                }
                using var error = await device.PopErrorScope();
                if (error is not null) return (StepState.Passed, $"{Size(held)}, then the browser refused more");
                var done = queue.OnSubmittedWorkDone();
                if (await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(10))) != done) return (StepState.Passed, $"{Size(held)}, then it became very slow");
                held += block;
            }
            return (StepState.Passed, $"{Size(limit)} or more (the check stops there)");
        }
        finally
        {
            foreach (var buffer in blocks) { buffer.Destroy(); buffer.Dispose(); }
            device.Destroy();
        }
    }

    static string YesNo(bool value) => value ? "yes" : "no";
}
