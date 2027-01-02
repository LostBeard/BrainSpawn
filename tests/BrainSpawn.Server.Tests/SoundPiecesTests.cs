using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Where a recording is cut, so that a model can hear it piece by piece.</summary>
public sealed class SoundPiecesTests
{
    const int Rate = 16_000;

    /// <summary>Somebody speaks (words of a third of a second with short gaps) or is silent, for so many seconds each.</summary>
    static float[] Sound(float silence, params (bool Speaks, double Seconds)[] parts)
    {
        var (sound, noise) = (new List<float>(), new Random(1));
        foreach (var (speaks, seconds) in parts)
            for (var i = 0; i < (int)(seconds * Rate); i++)
            {
                var word = speaks && i % (Rate * 4 / 10) < Rate * 34 / 100;
                sound.Add((word ? 0.3f * MathF.Sin(i * 0.1f) : 0) + (silence * (noise.NextSingle() - 0.5f)));
            }
        return [.. sound];
    }

    static List<SoundPiece> Cut(float[] sound) => SoundPieces.Cut(SoundPieces.Levels(sound, Rate));

    [Fact]
    public void Silence_is_left_out()
    {
        Assert.Empty(Cut([]));
        Assert.Empty(Cut(Sound(0.0005f, (false, 90))));
        var one = Assert.Single(Cut(Sound(0.0005f, (false, 40), (true, 6), (false, 40))));
        Assert.InRange(one.From, 39.7, 40);
        Assert.InRange(one.To, 45.9, 46.3);
    }

    [Theory]
    [InlineData(0.0005f)] // a quiet room
    [InlineData(0.02f)] // a fan is running
    public void Long_pauses_come_first(float noise)
    {
        var pieces = Cut(Sound(noise, (true, 8), (false, 3), (true, 10), (false, 4), (true, 7)));
        Assert.Equal(3, pieces.Count);
        Assert.InRange(pieces[1].From, 8, 11);
        Assert.InRange(pieces[2].From, 21, 25);
        Assert.InRange(pieces[2].To, 31.8, 32.01);
    }

    [Fact]
    public void Whoever_never_stops_is_cut_between_two_words()
    {
        var sound = Sound(0.0005f, (true, 3600));
        var pieces = Cut(sound);
        Assert.Equal(0, pieces[0].From);
        Assert.InRange(pieces[^1].To, 3599.5, 3600);
        Assert.All(pieces, p => Assert.InRange(p.To - p.From, 0.1, SoundPieces.Longest + 0.5));
        Assert.All(pieces.Zip(pieces.Skip(1)), p => Assert.InRange(p.Second.From - p.First.To, 0, 0.5)); // nothing between is lost, and nothing is heard twice
        var levels = SoundPieces.Levels(sound, Rate);
        Assert.All(pieces.Skip(1), p => Assert.True(levels[(int)((p.From * SoundPieces.PerSecond) + 1)] < 0.01 || levels[(int)(p.From * SoundPieces.PerSecond)] < 0.01, $"A word is cut at {p.From}"));
    }

    [Fact]
    public void Sentences_are_placed_in_the_whole_recording()
    {
        var piece = new SoundPiece(100, 110);
        Assert.Equal([new(100.5, 102, "One."), new(102, 104, "Two."), new(109, 110, "Three.")], SoundPieces.Placed(piece, "One. Two. Three.", [new(0.5, 2, " One."), new(1.9, 4, "Two."), new(4, 5, " ... "), new(9, 30, "Three.")]));
        Assert.Equal([new SaidPart(100, 110, "All of it.")], SoundPieces.Placed(piece, " All of it.", []));
        Assert.Empty(SoundPieces.Placed(piece, " . ", []));
    }

    [Fact]
    public void It_becomes_subtitles()
    {
        List<SaidPart> parts = [new(0.4, 0.6, "Yes."), new(1, 11, "We bake the bread in the night, so that it is still warm when the first people come in the morning."), new(3727.9, 3730, "Salt & <b>butter</b>")];
        var srt = SoundPieces.Subtitles(parts, web: false);
        Assert.StartsWith("1\n00:00:00,400 --> 00:00:01,000\nYes.\n\n2\n00:00:01,000 --> 00:00:0", srt); // short words stay for a moment, but not into the next ones
        Assert.EndsWith("4\n01:02:07,900 --> 01:02:10,000\nSalt & <b>butter</b>\n\n", srt);
        Assert.All(srt.Split('\n'), line => Assert.InRange(line.Length, 0, 42));
        Assert.Contains(" --> 00:00:11,000\n", srt);
        var web = SoundPieces.Subtitles(parts, web: true);
        Assert.StartsWith("WEBVTT\n\n00:00:00.400 --> 00:00:01.000\nYes.\n\n", web);
        Assert.EndsWith("Salt &amp; &lt;b&gt;butter&lt;/b&gt;\n\n", web);
        Assert.Contains(new string('本', 21) + "\n", SoundPieces.Subtitles([new(0, 9, new string('本', 50))], web: false));
    }

    [Fact]
    public void It_becomes_a_text()
    {
        List<SaidPart> parts = [new(0.4, 20, "Good morning."), new(20, 31, "The bread is ready."), new(3727.9, 3730, "Good night.")];
        Assert.Equal("[0:00] Good morning.\n[0:20] The bread is ready.\n[1:02:07] Good night.", SoundPieces.Text(parts, times: true));
        Assert.Equal("Good morning. The bread is ready.\n\nGood night.", SoundPieces.Text(parts, times: false));
    }

    [Theory]
    [InlineData("ann", "Anna", 2, "Anna, this is Joe. I announce it, Anna's here.")]
    [InlineData("Joe", "José (Joe) $1", 1, "Ann, this is José (Joe) $1. I announce it, Ann's here.")] // no part of a pattern
    [InlineData("here.", "here!", 1, "Ann, this is Joe. I announce it, Ann's here!")]
    [InlineData("nounce", "x", 0, "Ann, this is Joe. I announce it, Ann's here.")]
    [InlineData("  ", "x", 0, "Ann, this is Joe. I announce it, Ann's here.")]
    public void A_name_is_replaced_everywhere(string find, string with, int count, string expected)
    {
        List<SaidPart> parts = [new(1, 2, "Ann, this is Joe. I announce it, Ann's here."), new(3, 4, "Yes.")];
        Assert.Equal(count, SoundPieces.Replace(parts, find, with));
        Assert.Equal([new(1, 2, expected), new(3, 4, "Yes.")], parts);
    }

    [Fact]
    public void A_line_without_words_goes_and_Japanese_needs_no_spaces()
    {
        List<SaidPart> parts = [new(1, 2, "Um"), new(3, 4, "田中さんです")];
        Assert.Equal(1, SoundPieces.Replace(parts, "um", ""));
        Assert.Equal(1, SoundPieces.Replace(parts, "田中", "中田"));
        Assert.Equal([new(3, 4, "中田さんです")], parts);
    }
}
