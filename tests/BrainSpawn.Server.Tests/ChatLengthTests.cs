using System.Net.Http.Headers;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using SpawnDev.ILGPU.ML.GGUF;

namespace BrainSpawn.Server.Tests;

/// <summary>An estimate of the memory chooses the length of a chat only when the user has not. It never takes away what was chosen.</summary>
public class ChatLengthTests
{
    /// <summary>Qwen4 35B-A3B in UD-Q4_K_XL: 36 GB of file, of which 4.6 have to be on the chip.</summary>
    static readonly ModelInfo Qwen4 = new("qwen4", "Qwen4", "", 36_620_000_000, "a/b", "c.gguf", 22_784, LongestChat: 1_048_576) { Least = 4_631_171_584, Outside = 20_722_483_200, LookedInto = true };

    static ModelInfo Named(string name) => name == "qwen4" ? Qwen4 : ModelCatalogue.Find(name)!;

    [Theory]
    [InlineData("qwen4", 12, 262_144, 262_144)] // runs so in another program, on an RTX 2060
    [InlineData("qwen4", 6, 262_144, 262_144)]  // whether that works, only trying it shows
    [InlineData("qwen4", 12, 2_000_000, 1_048_576)]
    [InlineData("qwen3:4b-q4_k_m", 2, 32_768, 32_768)]
    [InlineData("qwen3:4b-q4_k_m", 24, 262_144, 40_960)] // it was made for no more
    [InlineData("qwen3:4b-q4_k_m", 24, 4096, 4096)]
    public void What_is_chosen_counts_whatever_the_estimate_says(string model, int gigabytes, int chosen, int expected)
    {
        Assert.Equal(expected, Named(model).ChatOn(chosen, (long)gigabytes << 30, processor: false));
        Assert.Equal(expected, Named(model).ChatOn(chosen, (long)gigabytes << 30, processor: true));
        Assert.Equal(expected, (Named(model) with { CachePerToken = 0, Least = 0 }).ChatOn(chosen, (long)gigabytes << 30, processor: false)); // nothing is known about its memory
    }

    [Theory]
    [InlineData("qwen4", 6, 4096)]
    [InlineData("qwen4", 8, 32_768)]
    [InlineData("qwen4", 12, 32_768)]
    [InlineData("qwen4", 24, 65_536)]
    [InlineData("qwen4", 48, 262_144)] // all of it is on the chip, and there is room to spare
    [InlineData("dory2:4b-q4_k_m", 6, 8192)]
    [InlineData("dory2:4b-q4_k_m", 8, 32_768)]
    [InlineData("dory2:4b-q4_k_m", 12, 65_536)]
    [InlineData("qwen3:4b-q4_k_m", 6, 8192)]
    [InlineData("qwen3:4b-q4_k_m", 12, 40_960)]
    [InlineData("qwen3:0.6b-q8_0", 2, 4096)]
    public void By_itself_the_length_follows_the_memory(string model, int gigabytes, int expected) => Assert.Equal(expected, Named(model).ChatOn(0, (long)gigabytes << 30, processor: false));

    [Fact]
    public void Without_a_graphics_chip_it_stays_short_by_itself() => Assert.Equal(8192, ModelCatalogue.Default.ChatOn(0, 64L << 30, processor: true));

    /// <summary>From the header on Hugging Face, of which a few megabytes are read. The model is in two files.</summary>
    [Fact]
    public async Task A_mixture_of_experts_needs_a_part_of_its_file_on_the_chip()
    {
        using var web = new HttpClient();
        var file = (await new HuggingFaceModels(web).FilesAsync("unsloth/Qwen4-35B-A3B-GGUF")).Single(f => f.File.Contains("UD-Q4_K_XL"));
        var model = ModelInfo.From(file, null).With(await FarFile.HeaderAsync(web, file.Repo, file.File));
        Assert.True(model is { LookedInto: true, LongestChat: 1_048_576 });
        Assert.InRange(model.CachePerToken, 20_000, 26_000);
        Assert.InRange(model.MemoryWith(ModelCatalogue.ShortestChat), 4_000_000_000, 5_500_000_000);
        Assert.InRange(model.MemoryWith(262_144), 9_500_000_000, 11_500_000_000);
        Assert.InRange(model.Outside, 18_000_000_000, 23_000_000_000);
    }
}

/// <summary>A file on Hugging Face, of which only the parts are read that are asked for.</summary>
sealed class FarFile(HttpClient web, string address, long length) : Stream
{
    const int Block = 4 << 20;
    readonly Dictionary<long, byte[]> _had = [];

    public static async Task<GGUFModel> HeaderAsync(HttpClient web, string repo, string file)
    {
        await using var all = await GGUFSplitStream.OpenAsync(file, async name =>
        {
            var address = $"https://huggingface.co/{repo}/resolve/main/{name}";
            using var ask = new HttpRequestMessage(HttpMethod.Get, address) { Headers = { Range = new RangeHeaderValue(0, 0) } };
            using var answer = (await web.SendAsync(ask)).EnsureSuccessStatusCode();
            return new FarFile(web, address, answer.Content.Headers.ContentRange!.Length!.Value);
        });
        return await GGUFParser.ParseHeaderAsync(all);
    }

    async ValueTask<int> TakeAsync(Memory<byte> to, CancellationToken stop)
    {
        if (Position >= length || to.Length == 0) return 0;
        var at = Position / Block;
        if (!_had.TryGetValue(at, out var block))
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, address) { Headers = { Range = new RangeHeaderValue(at * Block, Math.Min(length, (at + 1) * Block) - 1) } };
            using var answer = (await web.SendAsync(ask, stop)).EnsureSuccessStatusCode();
            _had[at] = block = await answer.Content.ReadAsByteArrayAsync(stop);
        }
        var from = (int)(Position % Block);
        var count = Math.Min(to.Length, block.Length - from);
        block.AsMemory(from, count).CopyTo(to);
        Position += count;
        return count;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => TakeAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => TakeAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => Task.Run(() => TakeAsync(buffer.AsMemory(offset, count), default).AsTask()).GetAwaiter().GetResult();
    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => length + offset };
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get; set; }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
