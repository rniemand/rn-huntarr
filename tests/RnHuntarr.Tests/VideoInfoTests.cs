using RnHuntarr.Transcode;

namespace RnHuntarr.Tests;

/// <summary>LIB-35: ffprobe's streams, read for the encoded copy's row on the movie page.</summary>
public sealed class VideoInfoTests
{
    [Fact]
    public void ParseVideoInfo_takes_the_first_video_and_audio_stream()
    {
        const string json = """
            {"streams":[{"codec_name":"hevc","codec_type":"video","width":1920,"height":800},
              {"codec_name":"aac","codec_type":"audio"},{"codec_name":"ac3","codec_type":"audio"}]}
            """;
        Assert.Equal(("1920x800", "hevc", "aac"), Ffmpeg.ParseVideoInfo(json));
    }

    [Fact]
    public void ParseVideoInfo_without_streams_gives_nulls() =>
        Assert.Equal((null, null, null), Ffmpeg.ParseVideoInfo("""{"streams":[]}"""));
}

/// <summary>ENC-13: the encoding ETA.</summary>
public sealed class EncodeEtaTests
{
    [Fact]
    public void Eta_scales_the_time_so_far_by_the_progress_left() =>
        Assert.Equal(90, Encoder.Eta(TimeSpan.FromSeconds(30), 0.0, 0.25)); // 25 % in 30 s: 75 % takes 90 s

    [Fact]
    public void Eta_counts_from_the_first_progress_reported() =>
        Assert.Equal(60, Encoder.Eta(TimeSpan.FromSeconds(20), 0.2, 0.4)); // 20 % in 20 s: 60 % takes 60 s

    [Theory]
    [InlineData(2, 0.0, 0.5)] // too soon
    [InlineData(10, 0.3, 0.305)] // too little progress
    [InlineData(10, 0.0, 1.0)] // done
    public void Eta_is_null_until_it_can_tell(int seconds, double from, double now) =>
        Assert.Null(Encoder.Eta(TimeSpan.FromSeconds(seconds), from, now));
}
